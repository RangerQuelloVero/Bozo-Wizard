using System.Diagnostics;
using System.IO.Abstractions;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using WheelWizard.ApplicationData;
using WheelWizard.DiscImages;
using WheelWizard.GitHub;
using WheelWizard.Models.Enums;
using WheelWizard.ModPacks.Domain;
using WheelWizard.Settings;
using WheelWizard.Shared.Downloads;
using WheelWizard.Shared.IO;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks;

public enum WiiCompiledPhase
{
    Downloading,

    /// <summary>Getting the game's files out of its disc image and WiiCompiled ready. Only the first time.</summary>
    Preparing,
    Compiling,
}

public sealed record WiiCompiledBuild(string ModId, WiiCompiledPhase Phase, int Percentage);

/// <summary>
/// Makes the WiiCompiled version of a mod on this PC, from the player's own game. It gets everything it needs by itself and
/// keeps it in one folder. What is done stays done: after cancelling or a failure it goes on from there.
/// </summary>
public interface IWiiCompiledBuilder
{
    /// <summary>One at a time. It goes on when its page is left.</summary>
    WiiCompiledBuild? Running { get; }

    /// <summary>How much still has to be downloaded for this mod, in bytes.</summary>
    long GetDownloadSize(string modId);

    /// <summary>The program that was made here, or null.</summary>
    string? FindGame(string modId);

    /// <summary>The mods something was made for here, also when they are no longer installed.</summary>
    IReadOnlyList<string> GetBuiltMods();

    /// <summary>
    /// Whether the program was made here from another version of the mod, or with other options. Reads the whole mod.
    /// </summary>
    bool IsOutdated(ModPack pack);

    /// <summary>Cancelling it gives an <see cref="OperationCanceledException"/>.</summary>
    Task<OperationResult> BuildAsync(ModPack pack);

    void Cancel();

    /// <summary>Deletes everything it made and downloaded. The saves that are kept are used again by the next build.</summary>
    OperationResult RemoveAll(bool keepSaves);

    /// <summary>Deletes the program of one mod. Its save and options stay for the next time it is made.</summary>
    OperationResult Remove(string modId);
}

public sealed partial class WiiCompiledBuilder(
    ISettingsManager settings,
    IFileSystem files,
    IRuntimeEnvironment environment,
    IApplicationDataLocation applicationData,
    ApplicationDataOperationGate operationGate,
    IModPackLibrary library,
    IDiscImageService discImages,
    IDownloadService downloads,
    IGitHubSingletonService gitHub,
    IProcessRunner runner,
    ILogger<WiiCompiledBuilder> logger
) : IWiiCompiledBuilder, IDisposable
{
    public const string SourceUrl = "https://github.com/vinichenzo279-wq/mkw100";
    private const string SourceCommit = "ba16ba9e503d6fb24b0f9c8fc075e5029153ee4c";
    private const string GraphicsUrl = "https://github.com/patchzyy/aurora-wiicompiled.git";
    private const string GraphicsCommit = "5ba1388584fa9dc78f16208c7a9ae10802e14b1c";

    /// <summary>What a first build takes up at its largest, with some room to spare.</summary>
    public const long NeededSpace = 9_000_000_000;

    // Where the bar stands when a phase begins, after how long each took.
    private const int PreparingStart = 15;
    private const int CompilingStart = 30;

    private CancellationTokenSource? _cancellation;

    public WiiCompiledBuild? Running { get; private set; }

    private string RootFolder => files.Path.Combine(applicationData.DirectoryPath, "WiiCompiled");
    private string KitFolder => files.Path.Combine(RootFolder, "kit");
    private string KitReadyFile => files.Path.Combine(KitFolder, "bozo-ready.txt");
    private string LogFile => files.Path.Combine(RootFolder, "build.log");

    // One folder per mod, as it holds what was compiled before.
    private string SourceFolder(string modId) =>
        WiiCompiledGame.For(modId) is { Author: not null } author
            ? AuthorFolder(author.Key)
            : files.Path.Combine(RootFolder, SourcePrefix + WiiCompiledGame.For(modId).Key);

    private const string SourcePrefix = "mkw100-";

    private string UserDataFolder(string modId) => files.Path.Combine(SourceFolder(modId), WiiCompiledGame.For(modId).UserData);

    private string KeptUserDataFolder(string modId) => files.Path.Combine(RootFolder, $"userdata-{WiiCompiledGame.For(modId).Key}");

    private string BuiltFile(string modId) => files.Path.Combine(SourceFolder(modId), "bozo-built.txt");

    private WiiCompiledToolStore Tools => new(files, downloads, RootFolder);

    private bool IsKitReady => files.File.Exists(KitReadyFile);

    public long GetDownloadSize(string modId) =>
        WiiCompiledGame.For(modId) switch
        {
            { Author: not null } => AuthorDownloadSize(modId),
            { IsOfficial: true } => FindGame(modId) == null ? WiiCompiledTool.Setup.Size : 0,
            _ => KitDownloadSize(),
        };

    private long KitDownloadSize() =>
        WiiCompiledTool.Archives.Where(tool => !Tools.IsReady(tool)).Sum(tool => tool.Size) + (IsKitReady ? 0 : WiiCompiledTool.Setup.Size);

    public string? FindGame(string modId)
    {
        if (!files.File.Exists(BuiltFile(modId)))
            return null;
        var game = files.Path.Combine(SourceFolder(modId), WiiCompiledGame.For(modId).Program);
        return files.File.Exists(game) ? game : null;
    }

    public IReadOnlyList<string> GetBuiltMods() =>
        (
            !files.Directory.Exists(RootFolder)
                ? []
                : files
                    .Directory.GetDirectories(RootFolder, SourcePrefix + "*")
                    .Select(folder => files.Path.GetFileName(folder)[SourcePrefix.Length..])
        )
            .Concat(GetAuthorBuilds())
            .Distinct()
            .ToArray();

    public bool IsOutdated(ModPack pack)
    {
        try
        {
            if (WiiCompiledGame.For(pack.Id).Author != null)
                return IsAuthorBuildOutdated(pack);
            if (WiiCompiledGame.For(pack.Id).IsOfficial)
                return IsOfficialBuildOutdated(pack);
            return FindGame(pack.Id) != null
                && files.File.ReadAllText(BuiltFile(pack.Id)).Trim() != Fingerprint(pack.RootFolderPath, DescribeChoices(pack));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public async Task<OperationResult> BuildAsync(ModPack pack)
    {
        if (Running != null)
            return Fail(t("mod_packs.wiicompiled.busy"));
        if (!environment.IsWindows)
            return Fail(t("mod_packs.wiicompiled.unavailable"));
        var game = settings.GAME_LOCATION.Get();
        var info = discImages.ReadInfo(game);
        if (info.IsFailure)
            return Fail(t("mod_packs.wiicompiled.game_needed"));
        if (GameRegion.FromGameId(info.Value.GameId) != MarioKartWiiEnums.Regions.Europe)
            return Fail(t("mod_packs.wiicompiled.not_europe"));

        // The launcher's folder must not be moved away meanwhile.
        using var lease = operationGate.TryEnter();
        if (lease == null)
            return Fail(t("mod_packs.wiicompiled.busy"));
        using var cancellation = _cancellation = new();
        var token = cancellation.Token;
        Report(pack, WiiCompiledPhase.Downloading, 0);
        try
        {
            // Copying and unpacking would hold up the window.
            var built = await Task.Run(() => BuildAsync(pack, game, token));
            if (built.IsSuccess && WiiCompiledGame.For(pack.Id).HasOwnRecipe)
                // One that was picked by hand before would go before the new one.
                settings.WIICOMPILED_GAME.Set("");
            return built;
        }
        finally
        {
            _cancellation = null;
            Running = null;
        }
    }

    private async Task<OperationResult> BuildAsync(ModPack pack, string game, CancellationToken token)
    {
        try
        {
            files.Directory.CreateDirectory(RootFolder);
            files.File.WriteAllText(LogFile, "");
            if (!IsKitReady && files.LacksSpace(RootFolder, NeededSpace))
                return Fail(t("mod_packs.wiicompiled.no_space", new { size = NeededSpace / 1_000_000_000 }));

            if (WiiCompiledGame.For(pack.Id).Author is { } author)
                return await BuildByAuthorAsync(pack, author, game, token);
            if (WiiCompiledGame.For(pack.Id).IsOfficial)
                return await BuildOfficialAsync(pack, game, token);

            var setup = await GetToolsAsync(pack, token);
            if (setup.IsFailure)
                return setup.Error;
            if (setup.Value is { } setupFile)
            {
                var prepared = await PrepareKitAsync(pack, setupFile, game, token);
                if (prepared.IsFailure)
                    return prepared;
            }

            Report(pack, WiiCompiledPhase.Compiling, CompilingStart);
            var source = await PrepareSourceAsync(pack, token);
            if (source.IsFailure)
                return source.Error;
            return await CompileAsync(pack, source.Value, token);
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidDataException
                        or JsonException
                        or System.ComponentModel.Win32Exception
            )
        {
            logger.LogError(ex, "Compiling {Mod} failed", pack.Id);
            return Failed(ex.Message);
        }
    }

    public void Cancel() => _cancellation?.Cancel();

    // The programs of a build would go on without the launcher.
    public void Dispose() => Cancel();

    /// <summary>Downloads what is missing. Gives the setup of WiiCompiled when that still has to run.</summary>
    private async Task<OperationResult<string?>> GetToolsAsync(ModPack pack, CancellationToken token)
    {
        var total = Math.Max(1, KitDownloadSize());
        long done = 0;
        foreach (var tool in WiiCompiledTool.Archives.Where(tool => !Tools.IsReady(tool)).ToArray())
        {
            var installed = await Tools.InstallAsync(tool, percentage => ReportDownload(tool, percentage), token);
            if (installed.IsFailure)
                return installed.Error;
            done += tool.Size;
        }
        if (IsKitReady)
            return Ok<string?>(null);
        var setup = await Tools.DownloadAsync(
            WiiCompiledTool.Setup,
            percentage => ReportDownload(WiiCompiledTool.Setup, percentage),
            token
        );
        return setup.IsFailure ? setup.Error : Ok<string?>(setup.Value);

        void ReportDownload(WiiCompiledTool tool, int percentage) =>
            Report(pack, WiiCompiledPhase.Downloading, (int)((done + tool.Size * percentage / 100) * PreparingStart / total));
    }

    private async Task<OperationResult> PrepareKitAsync(ModPack pack, string setupFile, string game, CancellationToken token)
    {
        Report(pack, WiiCompiledPhase.Preparing, PreparingStart);
        files.DeleteFolder(KitFolder);
        string? error = null;
        var start = new ProcessStartInfo(setupFile) { WorkingDirectory = RootFolder };
        foreach (
            var argument in new[]
            {
                "--silent",
                "--portable",
                "--install-dir",
                KitFolder,
                "--progress-json",
                "--game",
                files.Path.GetFullPath(game),
            }
        )
            start.ArgumentList.Add(argument);
        try
        {
            var exitCode = await RunAsync(
                start,
                line =>
                {
                    if (WiiCompiledOutput.ReadSetup(line) is not { } message)
                        return;
                    if (message.Percentage is { } percentage)
                        Report(pack, WiiCompiledPhase.Preparing, PreparingStart + percentage * (CompilingStart - PreparingStart) / 100);
                    error ??= message.Error;
                },
                token
            );
            if (exitCode != 0 || error != null)
                return Failed(error ?? $"WiiCompiled-Setup.exe: {exitCode}");
        }
        finally
        {
            // What the setup leaves behind when it is stopped halfway.
            foreach (var scratch in files.Directory.GetDirectories(RootFolder, ".mkwc-scratch-*"))
                TryDeleteFolder(scratch);
        }
        files.File.WriteAllText(KitReadyFile, WiiCompiledTool.Setup.Sha256);
        files.File.Delete(setupFile);
        return Ok();
    }

    /// <summary>
    /// Gets MKW100 as its author published it, then makes it ready for this version of the mod. Gives the fingerprint of
    /// that version.
    /// </summary>
    private async Task<OperationResult<string>> PrepareSourceAsync(ModPack pack, CancellationToken token)
    {
        var folder = SourceFolder(pack.Id);
        var ready = files.Path.Combine(folder, "bozo-source.txt");
        // Links and compiled parts hold full paths, so they do not survive moving the launcher's folder.
        var version = $"{SourceCommit} {folder}";
        if (!files.File.Exists(ready) || files.File.ReadAllText(ready) != version)
        {
            ResetSource(pack.Id);
            (string Folder, string Url, string Commit)[] sources =
            [
                (folder, SourceUrl, SourceCommit),
                (files.Path.Combine(folder, "aurora-main"), GraphicsUrl, GraphicsCommit),
            ];
            foreach (var source in sources)
            {
                string[][] commands =
                [
                    ["init", "--quiet", source.Folder],
                    ["-C", source.Folder, "config", "core.autocrlf", "false"],
                    ["-C", source.Folder, "config", "core.longpaths", "true"],
                    ["-C", source.Folder, "fetch", "--quiet", "--depth", "1", source.Url, source.Commit],
                    ["-C", source.Folder, "checkout", "--quiet", "--force", source.Commit],
                ];
                foreach (var command in commands)
                {
                    if (await RunToolAsync("git.exe", command, token) != 0)
                        return Fail(t("mod_packs.wiicompiled.source_failed"));
                }
            }
            files.File.WriteAllText(ready, version);
        }
        // Undoes what was changed for another version of the mod.
        else if (await RunToolAsync("git.exe", ["-C", folder, "reset", "--quiet", "--hard", SourceCommit], token) != 0)
            return Failed("git reset").Error!;

        // The game reads its files from this copy, so updating or deleting the mod does not break it.
        var copy = PackCopy(pack.Id);
        var recipe = WiiCompiledGame.For(pack.Id);
        var choices = DescribeChoices(pack);
        var content = recipe.HasOwnRecipe ? copy : files.Path.Combine(copy, "mod");
        files.DeleteFolder(copy);
        files.CopyFolder(pack.RootFolderPath, content);
        // Before the script adds something to it.
        var fingerprint = Fingerprint(content, choices);
        if (!recipe.HasOwnRecipe)
            files.File.WriteAllText(files.Path.Combine(copy, "choices.json"), choices);

        var script = files.Path.Combine(RootFolder, recipe.Script);
        files.File.WriteAllText(script, ReadScript(recipe.Script));
        string[] arguments = ["-I", script, "--mkw100", folder, "--pack", copy];
        if (!recipe.HasOwnRecipe)
            arguments = [.. arguments, $"--name={pack.Title}", "--program", files.Path.GetFileName(recipe.Program)];
        string? error = null;
        var prepared = await RunToolAsync(
            "python.exe",
            arguments,
            token,
            line => error = line.StartsWith("Error: ", StringComparison.Ordinal) ? line["Error: ".Length..] : error
        );
        return prepared == 0 ? Ok(fingerprint) : Failed(error ?? recipe.Script).Error!;
    }

    /// <summary>
    /// What was chosen of the mod's options, which becomes part of the program. Formula Kart Wii has its own options in the
    /// game instead.
    /// </summary>
    private string DescribeChoices(ModPack pack) =>
        WiiCompiledGame.For(pack.Id).HasOwnRecipe
            ? ""
            : JsonSerializer.Serialize(
                new
                {
                    xml = files.Path.GetRelativePath(pack.RootFolderPath, pack.XmlFilePath).Replace('\\', '/'),
                    options = library
                        .GetChoices(pack)
                        .Select(choice => new
                        {
                            section = choice.Key.Section,
                            option = choice.Key.Name,
                            // Not part of the program: it is given the folder when it starts.
                            choice = pack.Document.MyStuff.Any(folder => folder.OptionKey == choice.Key.Key) ? 0 : choice.Value,
                        }),
                }
            );

    private string PackCopy(string modId) => files.Path.Combine(RootFolder, $"pack-{WiiCompiledGame.For(modId).Key}");

    /// <summary>Starts over with MKW100, but keeps the player's save and options.</summary>
    private void ResetSource(string modId)
    {
        var folder = SourceFolder(modId);
        var played = UserDataFolder(modId);
        var kept = KeptUserDataFolder(modId);
        if (files.Directory.Exists(played))
        {
            // One that is still there is older than what was played with since; it is set aside, not lost.
            if (files.Directory.Exists(kept))
            {
                files.DeleteFolder($"{kept}-old");
                files.Directory.Move(kept, $"{kept}-old");
            }
            files.Directory.Move(played, kept);
        }
        files.DeleteFolder(folder);
        files.Directory.CreateDirectory(folder);
    }

    public OperationResult RemoveAll(bool keepSaves)
    {
        using var lease = operationGate.TryEnter();
        if (Running != null || lease == null)
            return Fail(t("mod_packs.wiicompiled.busy"));
        return TryCatch(() =>
        {
            if (!keepSaves)
            {
                foreach (var modId in GetAuthorBuilds())
                    files.DeleteFolder(SourceFolder(modId));
                files.DeleteFolder(RootFolder);
                return;
            }
            if (!files.Directory.Exists(RootFolder) && GetAuthorBuilds().Count == 0)
                return;
            foreach (var modId in GetBuiltMods())
            {
                ResetSource(modId);
                files.DeleteFolder(SourceFolder(modId));
            }
            if (!files.Directory.Exists(RootFolder))
                return;
            foreach (var folder in files.Directory.GetDirectories(RootFolder))
            {
                if (!files.Path.GetFileName(folder).StartsWith("userdata-", StringComparison.Ordinal))
                    files.DeleteFolder(folder);
            }
            foreach (var file in files.Directory.GetFiles(RootFolder))
                files.File.Delete(file);
            if (files.Directory.GetDirectories(RootFolder).Length == 0)
                files.Directory.Delete(RootFolder);
        });
    }

    public OperationResult Remove(string modId)
    {
        using var lease = operationGate.TryEnter();
        if (Running != null || lease == null)
            return Fail(t("mod_packs.wiicompiled.busy"));
        return TryCatch(() =>
        {
            files.DeleteFolder(PackCopy(modId));
            RemoveOldBuild(modId);
            if (!files.Directory.Exists(SourceFolder(modId)))
                return;
            ResetSource(modId);
            files.DeleteFolder(SourceFolder(modId));
        });
    }

    // Versions 0.1 compiled every mod with MKW100. The programs their authors make live elsewhere, so that build stays
    // behind. Its saves are left where they are, as they are listed apart from the program.
    private void RemoveOldBuild(string modId)
    {
        var game = WiiCompiledGame.For(modId);
        var folder = files.Path.Combine(RootFolder, SourcePrefix + game.Key);
        if (!game.IsMadeByOthers || !files.Directory.Exists(folder))
            return;
        var ownFiles = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var saves = 0;
        foreach (var file in files.DirectoryInfo.New(folder).GetFiles("*", ownFiles))
        {
            if (file.Name.Equals("rksys.dat", StringComparison.OrdinalIgnoreCase))
            {
                saves++;
                continue;
            }
            file.IsReadOnly = false;
            file.Delete();
        }
        if (saves == 0)
            files.DeleteFolder(folder);
    }

    private void RestoreUserData(string modId)
    {
        var kept = KeptUserDataFolder(modId);
        if (!files.Directory.Exists(kept))
            return;
        var played = UserDataFolder(modId);
        files.Directory.CreateDirectory(files.Path.GetDirectoryName(played)!);
        if (!files.Directory.Exists(played))
            files.Directory.Move(kept, played);
        var config = files.Path.Combine(played, "Config.toml");
        if (!files.File.Exists(config))
            return;
        var text = files.File.ReadAllText(config);
        // A program made by others keeps the game where its own folder says.
        if (!WiiCompiledGame.For(modId).IsMadeByOthers)
            text = SetPath(text, "dvd_root", files.Path.Combine(KitFolder, "GameAssets", "DATA"));
        text = SetPath(text, "nand_root", files.Path.Combine(played, "NAND"));
        files.File.WriteAllText(config, text);
    }

    private static string SetPath(string config, string key, string path) =>
        Regex.Replace(config, $"(?m)^({key} *= *)\".*\"", match => $"{match.Groups[1].Value}\"{path.Replace('\\', '/')}\"");

    private async Task<OperationResult> CompileAsync(ModPack pack, string fingerprint, CancellationToken token)
    {
        var folder = SourceFolder(pack.Id);
        RestoreUserData(pack.Id);
        string? error = null;
        // The most this script takes; the preparation lets the compiler itself use every core.
        var jobs = Math.Min(Environment.ProcessorCount, 16);
        var compiling = RunToolAsync(
            files.Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            [
                "-NoProfile",
                "-ExecutionPolicy",
                "Bypass",
                "-File",
                files.Path.Combine(folder, "Install-MKW100.ps1"),
                "-InstallRoot",
                KitFolder,
                // The general recipe takes the place of this mod's.
                "-FormulaKart",
                PackCopy(pack.Id),
                "-Jobs",
                jobs.ToString(),
            ],
            token,
            line =>
            {
                if (WiiCompiledOutput.ReadStep(line) is { } step)
                    ReportCompiling(pack, step);
                error = WiiCompiledOutput.ReadError(line) ?? error;
            }
        );
        // The longest step only writes to a file.
        var output = files.Path.Combine(folder, "build-logs", "07_compile.stdout.txt");
        while (await Task.WhenAny(compiling, Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None)) != compiling)
        {
            if (_isCompilingNative && WiiCompiledOutput.ReadNinja(ReadEnd(output)) is { } percentage)
                Report(pack, WiiCompiledPhase.Compiling, NativeStart + percentage * (99 - NativeStart) / 100);
        }
        if (await compiling != 0)
            return Failed(error ?? "Install-MKW100.ps1");

        files.File.WriteAllText(BuiltFile(pack.Id), fingerprint);
        if (FindGame(pack.Id) == null)
            return Failed(WiiCompiledGame.For(pack.Id).Program);
        return Ok();
    }

    private const int NativeStart = 58;
    private volatile bool _isCompilingNative;

    private void ReportCompiling(ModPack pack, int step)
    {
        _isCompilingNative = step == WiiCompiledOutput.LastStep;
        Report(
            pack,
            WiiCompiledPhase.Compiling,
            CompilingStart + (step - 1) * (NativeStart - CompilingStart) / (WiiCompiledOutput.LastStep - 1)
        );
    }

    /// <summary>The end of a file another program is still writing.</summary>
    private string ReadEnd(string path)
    {
        try
        {
            using var stream = files.FileStream.New(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Seek(-Math.Min(stream.Length, 8192), SeekOrigin.End);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private Task<int> RunToolAsync(string program, string[] arguments, CancellationToken token, Action<string>? onLine = null)
    {
        string[] folders =
        [
            files.Path.Combine(Tools.GetFolder(WiiCompiledTool.Git), "cmd"),
            Tools.GetFolder(WiiCompiledTool.Python),
            Tools.GetFolder(WiiCompiledTool.DotNet),
        ];
        var start = new ProcessStartInfo
        {
            FileName = folders.Select(folder => files.Path.Combine(folder, program)).FirstOrDefault(files.File.Exists) ?? program,
            WorkingDirectory = RootFolder,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        // Only these tools and Windows' own, so what else is on this PC makes no difference.
        var system = Environment.SystemDirectory;
        var variables = start.Environment;
        variables["PATH"] = string.Join(
            ';',
            folders.Concat(
                [
                    system,
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    files.Path.Combine(system, "WindowsPowerShell", "v1.0"),
                ]
            )
        );
        variables["DOTNET_ROOT"] = Tools.GetFolder(WiiCompiledTool.DotNet);
        variables["DOTNET_CLI_HOME"] = files.Path.Combine(RootFolder, "tools");
        variables["NUGET_PACKAGES"] = files.Path.Combine(RootFolder, "tools", "nuget");
        variables["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        variables["DOTNET_NOLOGO"] = "1";
        // Otherwise they stay open for a while and keep the tools in use.
        variables["MSBUILDDISABLENODEREUSE"] = "1";
        variables["UseSharedCompilation"] = "false";
        // Never waits for an answer nobody can give.
        variables["GIT_TERMINAL_PROMPT"] = "0";
        // A PowerShell that is started from a newer one would look for its parts in the wrong place.
        variables.Remove("PSModulePath");
        return RunAsync(start, onLine, token);
    }

    private async Task<int> RunAsync(ProcessStartInfo start, Action<string>? onLine, CancellationToken token)
    {
        await using var log = new StreamWriter(files.FileStream.New(LogFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite));
        log.AutoFlush = true;
        await log.WriteLineAsync($"> {start.FileName} {string.Join(' ', start.ArgumentList)}");
        return await runner.RunAsync(
            start,
            line =>
            {
                log.WriteLine(line);
                onLine?.Invoke(line);
            },
            token
        );
    }

    private OperationResult Failed(string error) => Fail(t("mod_packs.wiicompiled.build_failed", new { error, log = LogFile }));

    private void Report(ModPack pack, WiiCompiledPhase phase, int percentage) => Running = new(pack.Id, phase, percentage);

    // Of everything in the mod: its code is compiled, the rest is read by the game from the copy.
    private string Fingerprint(string packFolder, string choices)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(System.Text.Encoding.UTF8.GetBytes(choices));
        var buffer = new byte[1 << 20];
        foreach (
            var file in files
                .Directory.EnumerateFiles(packFolder, "*", SearchOption.AllDirectories)
                .Select(file => files.Path.GetRelativePath(packFolder, file).Replace('\\', '/'))
                // What is added there is read from the mod itself when the program starts.
                .Where(file =>
                    !file.Split('/')[..^1].Any(folder => folder.Replace(" ", "").Equals("MyStuff", StringComparison.OrdinalIgnoreCase))
                )
                .Order(StringComparer.Ordinal)
        )
        {
            sha.AppendData(System.Text.Encoding.UTF8.GetBytes(file));
            using var stream = files.File.OpenRead(files.Path.Combine(packFolder, file));
            while (stream.Read(buffer) is > 0 and var read)
                sha.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    private void TryDeleteFolder(string folder)
    {
        var deleted = TryCatch(() => files.DeleteFolder(folder));
        if (deleted.IsFailure)
            logger.LogWarning(deleted.Error.Exception, "Could not clean up {Folder}", folder);
    }

    private static string ReadScript(string name)
    {
        using var stream = typeof(WiiCompiledBuilder).Assembly.GetManifestResourceStream($"WiiCompiled/{name}")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>Understands what the programs of a build write.</summary>
public static partial class WiiCompiledOutput
{
    public const int LastStep = 7;

    /// <summary>One line of WiiCompiled's setup: how far it is, or why it failed.</summary>
    public static (int? Percentage, string? Error)? ReadSetup(string line)
    {
        if (!line.StartsWith('{'))
            return null;
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            if (root.TryGetProperty("percent", out var percent))
                return (percent.GetInt32(), null);
            if (root.TryGetProperty("success", out var success) && !success.GetBoolean())
                return (null, root.TryGetProperty("error", out var error) ? error.GetString() : line);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            // Something else that starts with a brace.
        }
        return null;
    }

    /// <summary>Which of MKW100's steps begins, from 1 to <see cref="LastStep"/>.</summary>
    public static int? ReadStep(string line) => StepLine().Match(line) is { Success: true } match ? int.Parse(match.Groups[1].Value) : null;

    public static string? ReadError(string line) => ErrorLine().Match(line) is { Success: true } match ? match.Groups[1].Value : null;

    /// <summary>How far the compiler is, by the last "[12/345]" it wrote.</summary>
    public static int? ReadNinja(string output)
    {
        if (NinjaLine().Matches(output).LastOrDefault() is not { } match)
            return null;
        return (int)(long.Parse(match.Groups[1].Value) * 100 / Math.Max(1, long.Parse(match.Groups[2].Value)));
    }

    [GeneratedRegex(@"^\[mkw100\] Starting 0([1-7])b?_")]
    private static partial Regex StepLine();

    [GeneratedRegex(@"BUILD/PREFLIGHT FAILED: (.+)$")]
    private static partial Regex ErrorLine();

    [GeneratedRegex(@"(?m)^\[(\d+)/(\d+)\]")]
    private static partial Regex NinjaLine();
}
