using System.Text.Json;
using System.Text.RegularExpressions;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.Shared.IO;

namespace WheelWizard.ModPacks;

/// <summary>
/// The programs a mod's author makes: their own package of WiiCompiled, which plays online on the mod's server. Their
/// feed says which package that is now, and its script compiles it from the player's game.
/// </summary>
public sealed partial class WiiCompiledBuilder
{
    // Their package and the mod itself, which its script downloads.
    private const long AuthorFirstDownload = 490_000_000;

    // Their package alone, for a mod that borrows it.
    private const long BorrowedFirstDownload = 340_000_000;
    private const string BorrowedScript = "build_ugp.ps1";

    /// <summary>Their script only accepts a short path without spaces, so this cannot be in the launcher's folder.</summary>
    private string AuthorFolder(string key) =>
        files.Path.Combine(files.Path.GetPathRoot(files.Path.GetFullPath(applicationData.DirectoryPath))!, $"BozoWizard-{key}");

    private long AuthorDownloadSize(string modId) =>
        files.File.Exists(files.Path.Combine(SourceFolder(modId), "bozo-source.txt")) ? 0
        : WiiCompiledGame.For(modId).Author!.BuildPackageOf != null ? BorrowedFirstDownload
        : AuthorFirstDownload;

    private IReadOnlyList<string> GetAuthorBuilds() =>
        NativeMod
            .All.Where(mod => WiiCompiledGame.For(mod.Id).Author != null && files.Directory.Exists(AuthorFolder(mod.Id)))
            .Select(mod => mod.Id)
            .ToArray();

    // Goes up when the script for a borrowed package makes another program from the same files, so it is built again.
    private const string BorrowedRecipe = " r3";

    // Releases that differ after the dot play with each other, as the author's own launcher assumes.
    private bool IsAuthorBuildOutdated(ModPack pack)
    {
        var release = files.Path.Combine(pack.RootFolderPath, NativeModService.ReleaseFileName);
        if (FindGame(pack.Id) == null || !files.File.Exists(release))
            return false;
        var installed = NativeModRelease.VersionOf(files.File.ReadAllText(release).Trim());
        // What was compiled is the mod itself, so any other version of it needs another program.
        if (WiiCompiledGame.For(pack.Id).Author!.BuildPackageOf != null)
            return installed + BorrowedRecipe != files.File.ReadAllText(BuiltFile(pack.Id)).Trim();
        // A mod for Dolphin that is behind needs its own update, not another program.
        return Major(installed) > Major(files.File.ReadAllText(BuiltFile(pack.Id)).Trim());

        static int Major(string version) => int.TryParse(version.Split('.')[0], out var major) ? major : 0;
    }

    // Their config leaves it out, and the launcher reads it from there to share the save and the Miis with Dolphin.
    private void NameNand(string modId)
    {
        var userData = UserDataFolder(modId);
        var config = files.Path.Combine(userData, "Config.toml");
        if (!files.File.Exists(config))
            return;
        var nand = files.Path.Combine(userData, "NAND");
        files.Directory.CreateDirectory(nand);
        var text = files.File.ReadAllText(config);
        if (!Regex.IsMatch(text, "(?m)^nand_root *="))
            files.File.WriteAllText(
                config,
                new Regex(@"(?m)^\[paths\]").Replace(text, _ => $"[paths]\nnand_root = \"{nand.Replace('\\', '/')}\"", 1)
            );
    }

    private bool IsPulsar(ModPack pack, NativeMod mod) =>
        mod.XmlName != null
        && mod.XmlName.Equals(files.Path.GetFileNameWithoutExtension(pack.XmlFilePath), StringComparison.OrdinalIgnoreCase);

    // Settings carried over from the version before Pulsar still name its folder.
    private void PointToOwnFiles(string modId)
    {
        var program = files.Path.GetDirectoryName(files.Path.Combine(SourceFolder(modId), WiiCompiledGame.For(modId).Program))!;
        var config = files.Path.Combine(UserDataFolder(modId), "Config.toml");
        if (!files.File.Exists(files.Path.Combine(program, HnsPulsar.ProgramXml)) || !files.File.Exists(config))
            return;
        const string line = $"retro_rewind_root = \"../{HnsPulsar.Folder}\"";
        var text = files.File.ReadAllText(config);
        var changed = Regex.IsMatch(text, @"(?m)^retro_rewind_root *=")
            ? Regex.Replace(text, @"(?m)^retro_rewind_root *=[^\r\n]*", line)
            : new Regex(@"(?m)^\[paths\]").Replace(text, _ => $"[paths]\n{line}", 1);
        if (changed != text)
            files.File.WriteAllText(config, changed);
    }

    private sealed record AuthorPackage(string Url, string Sha256, string ModVersion);

    private async Task<OperationResult> BuildByAuthorAsync(ModPack pack, NativeMod mod, string game, CancellationToken token)
    {
        if (mod.PcCodePath != null && !files.File.Exists(files.Path.Combine(pack.RootFolderPath, mod.PcCodePath)))
            return Fail(t("mod_packs.wiicompiled.dolphin_only"));

        var publisher = mod.BuildPackageOf is { } other ? NativeMod.Find(other)! : mod;
        // The package has to be of the same engine as the mod that is installed. A borrowed one is the older.
        var isOwn = mod.BuildPackageOf == null;
        var section = isOwn && IsPulsar(pack, publisher) ? publisher.FeedSection : null;
        var feed = await ReadFeedAsync(publisher, section, token);
        if (feed.IsFailure)
            return feed.Error;
        var package = feed.Value;

        var folder = SourceFolder(pack.Id);
        var unpacked = files.Path.Combine(folder, "bozo-source.txt");
        // The same package again goes on from what it compiled before.
        if (!files.File.Exists(unpacked) || files.File.ReadAllText(unpacked) != package.Sha256)
        {
            var archive = await Tools.DownloadAsync(
                new(mod.Id, package.Url, 0, package.Sha256),
                percentage => Report(pack, WiiCompiledPhase.Downloading, percentage * PreparingStart / 100),
                token
            );
            if (archive.IsFailure)
                return archive.Error;
            Report(pack, WiiCompiledPhase.Preparing, PreparingStart);
            ResetSource(pack.Id);
            await Tools.ExtractAsync(archive.Value, folder, token);
            // Last, so a folder that was only half unpacked is never used.
            files.File.WriteAllText(unpacked, package.Sha256);
            files.File.Delete(archive.Value);
        }

        // Their script makes a new one in an empty place only, so what was played with goes there first.
        RestoreUserData(pack.Id);

        if (mod.BuildPackageOf == null)
            return await CompileByAuthorAsync(pack, game, package.ModVersion, null, token);

        var script = files.Path.Combine(RootFolder, BorrowedScript);
        files.File.WriteAllText(script, ReadScript(BorrowedScript));
        var release = files.File.ReadAllText(files.Path.Combine(pack.RootFolderPath, NativeModService.ReleaseFileName));
        return await CompileByAuthorAsync(pack, game, NativeModRelease.VersionOf(release.Trim()) + BorrowedRecipe, script, token);
    }

    private async Task<OperationResult<AuthorPackage>> ReadFeedAsync(NativeMod mod, string? section, CancellationToken token)
    {
        var path = files.Path.Combine(RootFolder, "downloads", $"{mod.Id}-feed.json");
        var downloaded = await downloads.DownloadAsync(mod.BuildFeedUrl!, path, true, null, token);
        if (downloaded.IsFailure)
            return downloaded.Error;

        using var feed = JsonDocument.Parse(files.File.ReadAllText(path));
        var root = feed.RootElement;
        string? Read(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        if (section != null)
            root = root.ValueKind == JsonValueKind.Object && root.TryGetProperty(section, out var part) ? part : default;
        var setup = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Setup", out var found) ? found : default;
        var url = Read(setup, "Url");
        var sha = Read(setup, "Sha256");
        var version = Read(root, "ModVersion");
        // What is downloaded gets run, so it only comes from the releases of the mod's author.
        var releases = $"https://github.com/{mod.Owner}/{mod.Repository}/releases/download/";
        if (
            url == null
            || !url.StartsWith(releases, StringComparison.Ordinal)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !uri.AbsoluteUri.StartsWith(releases, StringComparison.Ordinal)
            || sha == null
            || !Regex.IsMatch(sha, "^[0-9A-Fa-f]{64}$")
            || version == null
        )
            return new OperationError { Message = t("mod_packs.native.damaged") };
        return new AuthorPackage(url, sha.ToUpperInvariant(), version);
    }

    /// <param name="borrowedScript">Compiles the pack with a package made for another mod; without one, the package installs its own.</param>
    private async Task<OperationResult> CompileByAuthorAsync(
        ModPack pack,
        string game,
        string version,
        string? borrowedScript,
        CancellationToken token
    )
    {
        var folder = files.Path.Combine(SourceFolder(pack.Id), "HNS-Plus");
        files.File.Delete(BuiltFile(pack.Id));
        Report(pack, WiiCompiledPhase.Compiling, CompilingStart);

        var compiling = RunToolAsync(
            files.Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            [
                "-NoProfile",
                "-ExecutionPolicy",
                "Bypass",
                "-File",
                borrowedScript ?? files.Path.Combine(folder, "Install.ps1"),
                "-Disc",
                files.Path.GetFullPath(game),
                .. borrowedScript == null
                    ? new[] { "-NoShortcut" }
                    : ["-Package", folder, "-Mod", files.Path.GetFullPath(pack.RootFolderPath)],
            ],
            token
        );
        // Its compiler only writes to a file.
        var output = files.Path.Combine(folder, "compile.log");
        var started = DateTime.UtcNow;
        while (await Task.WhenAny(compiling, Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None)) != compiling)
        {
            // One that is left from last time says nothing about this one.
            if (
                files.File.Exists(output)
                && files.File.GetLastWriteTimeUtc(output) >= started
                && WiiCompiledOutput.ReadNinja(ReadEnd(output)) is { } percentage
            )
                Report(pack, WiiCompiledPhase.Compiling, NativeStart + percentage * (99 - NativeStart) / 100);
        }
        if (await compiling != 0)
            return Failed(borrowedScript == null ? "Install.ps1" : BorrowedScript);

        RestoreUserData(pack.Id);
        PointToOwnFiles(pack.Id);
        NameNand(pack.Id);
        if (!files.File.Exists(files.Path.Combine(SourceFolder(pack.Id), WiiCompiledGame.For(pack.Id).Program)))
            return Failed(WiiCompiledGame.For(pack.Id).Program);
        files.File.WriteAllText(BuiltFile(pack.Id), version);
        return Ok();
    }
}
