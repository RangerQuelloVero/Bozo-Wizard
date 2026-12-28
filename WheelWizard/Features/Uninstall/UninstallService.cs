using System.ComponentModel;
using System.Diagnostics;
using System.IO.Abstractions;
using Microsoft.Extensions.Logging;
using WheelWizard.ApplicationData;
using WheelWizard.ApplicationLifecycle.Logging;
using WheelWizard.AutoUpdating;
using WheelWizard.AutoUpdating.Platforms;
using WheelWizard.DolphinInstaller;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Native;
using WheelWizard.ProgramInstallation;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;

namespace WheelWizard.Uninstall;

/// <summary>Every level also does what the one before it does.</summary>
public enum UninstallLevel
{
    /// <summary>The mods and the programs that were compiled from them.</summary>
    Mods,

    /// <summary>Also the settings and the Dolphin the launcher downloaded, so it starts again as if it was just installed.</summary>
    Settings,

    /// <summary>Also the launcher itself.</summary>
    Everything,
}

public interface IUninstallService
{
    /// <summary>Whether <see cref="UninstallLevel.Everything"/> can delete the program too, instead of only its data.</summary>
    bool CanRemoveProgram { get; }

    /// <summary>What would be freed, in bytes.</summary>
    long GetSize(UninstallLevel level, bool keepSaves);

    /// <summary>
    /// The player's own Dolphin and game are never touched, and neither is any file in the data folder that is not the
    /// launcher's. After any level but <see cref="UninstallLevel.Mods"/> the launcher closes.
    /// </summary>
    OperationResult Run(UninstallLevel level, bool keepSaves);
}

public sealed class UninstallService(
    IApplicationDataLocation data,
    IFileSystem files,
    IRuntimeEnvironment environment,
    IApplicationProcess application,
    IProcessLauncher processes,
    IProgramInstallation installation,
    IBundleExtractionCleanupService extraction,
    IApplicationLogFiles logs,
    IModPackPaths modPaths,
    IModPackLaunchService launch,
    INativeModService nativeMods,
    IWiiCompiledBuilder builder,
    IWiiCompiledService wiiCompiled,
    IDolphinOnDemand dolphin,
    ILogger<UninstallService> logger
) : IUninstallService
{
    // What Windows answers when someone presses No on its administrator question.
    private const int ElevationDeclined = 1223;

    // Next to the portable program, see installer/build.ps1.
    private const string LicenseName = "BozoWizard-LICENSE.txt";

    public bool CanRemoveProgram => installation.Kind != ProgramKind.Unmanaged;

    private string DolphinFolder => InData("Dolphin");
    private string DolphinSave => InData("Dolphin", "User", "Wii");
    private string WiiCompiledFolder => InData("WiiCompiled");

    public long GetSize(UninstallLevel level, bool keepSaves)
    {
        var size = SizeOf(modPaths.RootFolderPath) + SizeOf(modPaths.StagingFolderPath) + SizeOf(WiiCompiledFolder);
        if (!keepSaves)
            size += SizeOf(modPaths.SavesFolderPath);
        if (level != UninstallLevel.Mods)
            size += SizeOf(DolphinFolder) - (keepSaves ? SizeOf(DolphinSave) : 0) + SizeOf(InData(LogFileFactory.LogsFolderName));
        return size;
    }

    public OperationResult Run(UninstallLevel level, bool keepSaves)
    {
        if (IsBusy())
            return Fail(t("uninstall.busy"));
        try
        {
            // First, since this is where someone can still say no.
            if (level == UninstallLevel.Everything && installation.UninstallerPath is { } uninstaller)
                StartUninstaller(uninstaller);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ElevationDeclined)
        {
            return Fail(t("uninstall.declined"));
        }
        catch (Exception ex)
        {
            return new OperationError { Message = ex.Message, Exception = ex };
        }

        logger.LogInformation("Uninstalling: {Level}, saves kept: {KeepSaves}", level, keepSaves);
        var removed = RemoveMods(keepSaves);
        if (level == UninstallLevel.Mods || removed.IsFailure)
            return removed;

        // Not opened again: the launcher closes in a moment.
        var pausedLogs = logs.Pause();
        var cleaned = TryCatch(() => RemoveSettings(keepSaves));
        if (cleaned.IsFailure)
        {
            pausedLogs.Dispose();
            return cleaned;
        }

        var closed = TryCatch(() => Close(level, keepSaves));
        if (closed.IsFailure)
        {
            pausedLogs.Dispose();
            return closed;
        }
        application.Exit(0);
        return Ok();
    }

    private bool IsBusy() =>
        launch.GetRunningPackId() != null
        || nativeMods.Running != null
        || builder.Running != null
        || dolphin.Running != null
        || builder.GetBuiltMods().Append("fkw").Any(wiiCompiled.IsRunning);

    private OperationResult RemoveMods(bool keepSaves)
    {
        // It knows where the saves of the compiled games are, and refuses when the data folder is in use.
        var compiled = builder.RemoveAll(keepSaves);
        if (compiled.IsFailure)
            return compiled;
        return TryCatch(() =>
        {
            files.DeleteFolder(modPaths.RootFolderPath);
            files.DeleteFolder(modPaths.StagingFolderPath);
            files.File.Delete(modPaths.LaunchJsonFilePath);
            if (!keepSaves)
                files.DeleteFolder(modPaths.SavesFolderPath);
        });
    }

    private void RemoveSettings(bool keepSaves)
    {
        if (keepSaves)
            DeleteAllBut(DolphinFolder, DolphinSave);
        else
            files.DeleteFolder(DolphinFolder);
        files.File.Delete(InData("config.json"));
        files.File.Delete(InData("config.json.bak"));
        files.DeleteFolder(InData(LogFileFactory.LogsFolderName));
    }

    /// <summary>Deletes a folder except for one inside it.</summary>
    private void DeleteAllBut(string folder, string kept)
    {
        if (!files.Directory.Exists(kept))
        {
            files.DeleteFolder(folder);
            return;
        }
        foreach (var file in files.Directory.GetFiles(folder))
        {
            files.File.SetAttributes(file, FileAttributes.Normal);
            files.File.Delete(file);
        }
        foreach (var child in files.Directory.GetDirectories(folder))
        {
            if (child == kept)
                continue;
            if (kept.StartsWith(child + files.Path.DirectorySeparatorChar, StringComparison.Ordinal))
                DeleteAllBut(child, kept);
            else
                files.DeleteFolder(child);
        }
    }

    /// <summary>Leaves the last steps to a script, since they need this program to be closed.</summary>
    private void Close(UninstallLevel level, bool keepSaves)
    {
        var program = application.ExecutablePath;
        if (level == UninstallLevel.Settings)
        {
            if (environment.IsWindows && program != null)
                processes.Start(AfterExit.Run(application.Id, $"Start-Process -FilePath {Quote(program)}"));
            return;
        }

        // Only when nothing else is in it, such as the saves.
        if (files.Directory.Exists(data.DirectoryPath) && !files.Directory.EnumerateFileSystemEntries(data.DirectoryPath).Any())
            files.Directory.Delete(data.DirectoryPath);
        if (!environment.IsWindows || !CanRemoveProgram || program == null)
            return;

        var updates = files.Path.Combine(files.Path.GetTempPath(), WindowsUpdatePlatform.FolderName);
        var script = new List<string> { $"Remove-Item -LiteralPath {Quote(updates)} -Recurse -Force -ErrorAction SilentlyContinue" };
        if (extraction.ResolveExtractionDirectory(program, application.NativeLibrarySearchDirectories) is { } unpacked)
            script.Add(
                $"Remove-Item -LiteralPath {Quote(files.Path.GetDirectoryName(unpacked)!)} -Recurse -Force -ErrorAction SilentlyContinue"
            );
        if (installation.Kind == ProgramKind.Portable)
        {
            string InFolder(string name) => files.Path.Combine(files.Path.GetDirectoryName(program)!, name);
            foreach (var file in new[] { program, InFolder(ApplicationDataDirectories.PortableMarker), InFolder(LicenseName) })
                script.Add($"Remove-Item -LiteralPath {Quote(file)} -Force -ErrorAction SilentlyContinue");
        }
        // Remembers where the data folder is, which only matters while there are saves in it.
        else if (!keepSaves)
            script.Add(
                $"Remove-Item -LiteralPath 'HKCU:\\{WindowsApplicationDataLocationStore.KeyPath}' -Recurse -ErrorAction SilentlyContinue"
            );
        processes.Start(AfterExit.Run(application.Id, string.Join('\n', script)));
    }

    // It waits for this program to close.
    private void StartUninstaller(string uninstaller) =>
        processes.Start(
            new ProcessStartInfo
            {
                FileName = uninstaller,
                Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
                UseShellExecute = true,
                Verb = "runas",
            }
        );

    private static string Quote(string value) => ShellQuoting.QuotePowerShellArgument(value);

    private string InData(params string[] names) => files.Path.Combine([data.DirectoryPath, .. names]);

    private long SizeOf(string folder)
    {
        if (!files.Directory.Exists(folder))
            return 0;
        var ownFiles = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
        };
        return files.DirectoryInfo.New(folder).EnumerateFiles("*", ownFiles).Sum(file => file.Length);
    }
}
