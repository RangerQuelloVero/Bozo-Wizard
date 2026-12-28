using System.IO.Abstractions;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using WheelWizard.DiscImages;
using WheelWizard.Dolphin.Discovery;
using WheelWizard.Dolphin.Paths;
using WheelWizard.DolphinInstaller;
using WheelWizard.Models.Enums;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared.IO;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;
using WheelWizard.WiiManagement.MiiManagement;

namespace WheelWizard.Onboarding;

/// <summary>A Dolphin found on this machine, ready to be used as-is.</summary>
public sealed record DetectedDolphin(string Location, string DisplayPath, string? Version);

/// <summary>Another Dolphin's data that a managed Dolphin can import.</summary>
public sealed record DetectedDolphinData(string UserFolderPath, string WiiFolderPath, string ConfigFolderPath);

public sealed record GameFileCheck(bool IsValid, string Message, bool IsEuropean = false);

/// <summary>The memory of a Wii as a folder, from a console or another Dolphin, and what is in it for Mario Kart Wii.</summary>
public sealed record WiiNand(string FolderPath, bool HasMiis, bool HasGameSave);

/// <summary>The settings picking a Dolphin writes, as they were before the pick.</summary>
public sealed record DolphinSettingsSnapshot(string DolphinLocation, string UserFolderPath, bool DolphinManaged)
{
    /// <summary>A Dolphin location that was configured but not usable when captured (an unplugged drive).</summary>
    public string? UnavailableDolphinLocation { get; init; }

    /// <summary>A user folder that was configured but not usable when captured (an unplugged drive).</summary>
    public string? UnavailableUserFolderPath { get; init; }
}

public interface IOnboardingService
{
    /// <summary>Nothing was ever set up and the onboarding was never finished.</summary>
    bool IsRequired { get; }

    /// <summary>
    /// Marks a setup that works, or that was set up before, as onboarded, so a later breakage never brings the
    /// onboarding back; the settings cover that instead.
    /// </summary>
    void MarkCompletedIfAlreadySetUp();

    /// <summary>
    /// Records that the onboarding is under way, so the paths it saves before it finishes are not taken for an
    /// earlier setup when the app is closed halfway; the onboarding then comes back on the next start.
    /// </summary>
    void MarkStarted();

    ManagedDolphinKind ManagedDolphinKind { get; }

    /// <summary>A usable Dolphin that needs no choice at all (the Flatpak's bundled extension).</summary>
    bool HasBundledDolphin { get; }

    /// <summary>The Bozo Wizard Flatpak was installed without its Dolphin extension.</summary>
    bool IsMissingBundledDolphin { get; }

    DetectedDolphin? DetectDolphin();
    DetectedDolphinData? DetectDolphinData();

    /// <summary>Uses a detected or picked Dolphin as the user's own (not managed).</summary>
    OperationResult UseOwnDolphin(string location);

    /// <summary>The Flatpak's own Dolphin: existing Dolphin data when there is some, otherwise a managed user folder.</summary>
    OperationResult UseBundledDolphin();

    GameFileCheck CheckGameFile(string path);
    OperationResult SetGameFile(string path);

    /// <summary>The NAND in a picked folder, which may also be the user folder of a Dolphin. Null when there is none.</summary>
    WiiNand? FindNand(string folder);

    /// <summary>
    /// Whether <see cref="UseNand"/> copies the NAND. The user's own Dolphin already has one, so there the picked
    /// folder is used in its place instead of copying over it.
    /// </summary>
    bool CopiesNand { get; }

    OperationResult UseNand(WiiNand nand);

    /// <summary>
    /// Copies the Miis and saves out of a NAND backup made with BootMii (nand.bin), which stays as it is. Only for when
    /// <see cref="CopiesNand"/>: what is taken out would be too little to replace the NAND of the user's own Dolphin.
    /// </summary>
    OperationResult<WiiNand> UseNandBackup(string backupPath);

    /// <summary>Copies another Dolphin's Miis, saves and controller profiles into the one Bozo Wizard manages.</summary>
    OperationResult ImportDolphinData(DetectedDolphinData data);

    /// <summary>Remembers the settings picking a Dolphin writes, so backing out of it can undo them.</summary>
    DolphinSettingsSnapshot CaptureDolphinSettings();

    void RestoreDolphinSettings(DolphinSettingsSnapshot snapshot);

    OperationResult Finish();
}

public sealed class OnboardingService(
    ISettingsManager settings,
    IFileSystem fileSystem,
    IRuntimeEnvironment environment,
    IDiscImageService discImages,
    IDolphinDiscoveryService discovery,
    IDolphinPathResolver dolphinPaths,
    ILinuxDolphinInstaller linuxDolphin,
    IManagedDolphinService managedDolphin,
    IMiiRepositoryService miiRepository,
    IGameLicenseSingletonService licenses,
    IServiceProvider services,
    ILogger<OnboardingService> logger
) : IOnboardingService
{
    // A settings file that could not be read says nothing about the user, and nothing could be saved over it anyway.
    public bool IsRequired =>
        !settings.SettingsFileUnreadable
        && !settings.Get(settings.ONBOARDING_COMPLETED)
        && (IsUnfinished || !WasSetUpBefore() && !IsSetupUsable());

    public void MarkCompletedIfAlreadySetUp()
    {
        if (settings.SettingsFileUnreadable || IsUnfinished)
            return;
        if (!settings.Get(settings.ONBOARDING_COMPLETED) && (WasSetUpBefore() || IsSetupUsable()))
            settings.Set(settings.ONBOARDING_COMPLETED, true);
    }

    public void MarkStarted()
    {
        if (!settings.Get(settings.ONBOARDING_COMPLETED))
            settings.Set(settings.ONBOARDING_STARTED, true);
    }

    // The onboarding only ever starts when nothing was set up, so whatever is set now is what it set itself.
    private bool IsUnfinished => settings.Get(settings.ONBOARDING_STARTED) && !settings.Get(settings.ONBOARDING_COMPLETED);

    /// <summary>
    /// Someone picked paths before, possibly before the onboarding existed. A path that does not resolve today
    /// (an unplugged drive, a moved Dolphin) needs repairing, not a first-run flow that would replace it.
    /// </summary>
    private bool WasSetUpBefore() => IsSet(settings.DOLPHIN_LOCATION) || IsSet(settings.USER_FOLDER_PATH) || IsSet(settings.GAME_LOCATION);

    // The Flatpak defaults the Dolphin location to its bundled wrapper, which nobody picked. A path that was
    // picked but is not there today (a drive that is not plugged in) is not loaded as a value, yet it counts.
    private bool IsSet(Setting<string> setting) =>
        (settings.Get(setting) is { } value && !string.IsNullOrWhiteSpace(value) && value != setting.DefaultValue)
        || setting.HasUnavailableValue;

    private bool IsSetupUsable() => settings.PathsSetupCorrectly();

    public ManagedDolphinKind ManagedDolphinKind => managedDolphin.Kind;
    public bool HasBundledDolphin => managedDolphin.Kind == ManagedDolphinKind.Bundled && !IsMissingBundledDolphin;
    public bool IsMissingBundledDolphin => environment.IsMissingDolphinFlatpakExtension(fileSystem);

    public DetectedDolphin? DetectDolphin()
    {
        try
        {
            if (environment.IsMacOS)
            {
                var app = discovery.FindApplication();
                return app is null ? null : Detected(ShellQuoting.QuoteUnixArgument(app), app);
            }

            if (environment.IsLinux && !environment.IsFlatpakSandboxed(fileSystem))
            {
                if (linuxDolphin.IsDolphinInstalledInFlatpak())
                    return Detected(ManagedDolphinService.FlatpakCommand, ManagedDolphinService.FlatpakCommand);
                if (linuxDolphin.IsDolphinInstalledNative())
                    return Detected("dolphin-emu", "dolphin-emu");
            }

            // Windows Dolphin builds are plain archives without an install location to look in.
            return null;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Looking for an installed Dolphin failed");
            return null;
        }
    }

    private DetectedDolphin Detected(string location, string displayPath)
    {
        var layout = dolphinPaths.Resolve(location, string.Empty);
        string? version = null;
        try
        {
            // Set through env, not inside the sh -c script: there the ';' would end the command.
            List<string> arguments = [];
            if (environment.IsLinux && !layout.IsFlatpakDolphinFilePath(location))
                arguments.Add("QT_QPA_PLATFORM=wayland;xcb");
            arguments.AddRange(["sh", "-c", "--", $"{location} --version"]);
            var result = services.GetRequiredService<IUnixProcessService>().Run("/usr/bin/env", arguments, out var stdOut, out var stdErr);
            if (result.IsSuccess && result.Value == 0)
                DolphinVersion.GetStatus(string.IsNullOrWhiteSpace(stdOut) ? stdErr : stdOut, out version);
        }
        catch
        {
            // The version is only shown, never required.
        }

        return new(location, displayPath, version);
    }

    public DetectedDolphinData? DetectDolphinData()
    {
        try
        {
            var location = settings.Get(settings.DOLPHIN_LOCATION);
            var userFolder = discovery.FindUserDirectory(location, settings.Get(settings.USER_FOLDER_PATH));
            if (
                string.IsNullOrWhiteSpace(userFolder)
                || fileSystem.Path.PathsEqual(userFolder, managedDolphin.UserFolderPath)
                || settings.DOLPHIN_MANAGED.Get() && fileSystem.Path.PathsEqual(userFolder, settings.Get(settings.USER_FOLDER_PATH))
            )
                return null;

            var wii = fileSystem.Path.Combine(userFolder, "Wii");
            if (!fileSystem.Directory.Exists(wii))
                return null;
            return new(userFolder, wii, dolphinPaths.Resolve(location, userFolder).ConfigFolderPath);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Looking for existing Dolphin data failed");
            return null;
        }
    }

    public OperationResult UseOwnDolphin(string location)
    {
        if (!settings.Set(settings.DOLPHIN_LOCATION, location))
            return Fail(t("onboarding.dolphin_invalid"));

        var userFolder = discovery.FindUserDirectory(location, settings.Get(settings.USER_FOLDER_PATH));
        if (string.IsNullOrWhiteSpace(userFolder) || !settings.Set(settings.USER_FOLDER_PATH, userFolder))
        {
            // A Dolphin that never ran has no user folder yet; give it the one Bozo Wizard would manage.
            fileSystem.Directory.CreateDirectory(managedDolphin.UserFolderPath);
            if (!settings.Set(settings.USER_FOLDER_PATH, managedDolphin.UserFolderPath))
                return Fail(t("onboarding.dolphin_user_folder_invalid"));
        }

        settings.Set(settings.DOLPHIN_MANAGED, false);
        return Ok();
    }

    public OperationResult UseBundledDolphin()
    {
        var data = DetectDolphinData();
        if (data is null)
            return managedDolphin.Activate();

        if (!settings.Set(settings.USER_FOLDER_PATH, data.UserFolderPath))
            return Fail(t("onboarding.dolphin_user_folder_invalid"));
        settings.Set(settings.DOLPHIN_MANAGED, false);
        return Ok();
    }

    public GameFileCheck CheckGameFile(string path)
    {
        var info = discImages.ReadInfo(path);
        if (info.IsFailure)
            return new(false, t("message_error.invalid_game_file.unreadable"));

        var region = GameRegion.FromGameId(info.Value.GameId);
        if (region == MarioKartWiiEnums.Regions.None)
            return new(
                false,
                t("message_error.invalid_game_file.wrong_game", new { name = info.Value.InternalName, id = info.Value.GameId })
            );

        return new(
            true,
            $"Mario Kart Wii · {GameRegion.GetDisplayName(region)} · {info.Value.Format.ToString().ToUpperInvariant()}",
            region == MarioKartWiiEnums.Regions.Europe
        );
    }

    public WiiNand? FindNand(string folder)
    {
        try
        {
            string[] candidates = [folder, fileSystem.Path.Combine(folder, "Wii"), fileSystem.Path.Combine(folder, "User", "Wii")];
            var nand = candidates.FirstOrDefault(path =>
                fileSystem.Directory.Exists(fileSystem.Path.Combine(path, "title"))
                && fileSystem.Directory.Exists(fileSystem.Path.Combine(path, "shared2"))
            );
            if (nand is null)
                return null;
            return new(
                nand,
                fileSystem.File.Exists(fileSystem.Path.Combine(nand, "shared2", "menu", "FaceLib", "RFL_DB.dat")),
                Enum.GetValues<MarioKartWiiEnums.Regions>()
                    .Where(region => region != MarioKartWiiEnums.Regions.None)
                    .Any(region => fileSystem.File.Exists(fileSystem.Path.GetSaveFilePath(nand, region)))
            );
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            logger.LogWarning(exception, "Could not look for a NAND in the picked folder");
            return null;
        }
    }

    public bool CopiesNand =>
        settings.Get(settings.DOLPHIN_MANAGED)
        || fileSystem.Path.PathsEqual(settings.Get(settings.USER_FOLDER_PATH), managedDolphin.UserFolderPath);

    public OperationResult UseNand(WiiNand nand)
    {
        if (CopiesNand)
            return Import(nand.FolderPath, null);
        return settings.Set(settings.NAND_ROOT_PATH, nand.FolderPath) ? Ok() : Fail(t("onboarding.import_failed"));
    }

    public OperationResult<WiiNand> UseNandBackup(string backupPath)
    {
        // Next to the managed Dolphin: private to this user, and on a disk that has room for the copy anyway.
        var folder = fileSystem.Path.Combine(managedDolphin.RootFolderPath, "NandBackup");
        try
        {
            DeleteFolder(folder);
            WiiNandBackup.Extract(fileSystem, backupPath, folder);
            if (FindNand(folder) is not { } nand)
                return Fail(t("onboarding.nand_file_invalid"));
            // Copying nothing would still move the memory this Dolphin already has out of the way.
            if (!nand.HasMiis && !nand.HasGameSave)
                return nand;
            var result = UseNand(nand);
            return result.IsFailure ? result.Error : nand;
        }
        catch (WiiNandKeysMissingException)
        {
            return Fail(t("onboarding.nand_file_no_keys"));
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or CryptographicException)
        {
            logger.LogWarning(exception, "The picked file is not a NAND backup that can be read");
            return Fail(t("onboarding.nand_file_invalid"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogError(exception, "Reading the NAND backup failed");
            return Fail(t("message_error.managed_dolphin.copy_failed", new { error = exception.Message }));
        }
        finally
        {
            try
            {
                DeleteFolder(folder);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "Could not remove {Folder}", folder);
            }
        }
    }

    private void DeleteFolder(string folder)
    {
        if (fileSystem.Directory.Exists(folder))
            fileSystem.Directory.Delete(folder, recursive: true);
    }

    public OperationResult ImportDolphinData(DetectedDolphinData data) => Import(data.WiiFolderPath, data.ConfigFolderPath);

    private OperationResult Import(string wiiFolder, string? configFolder)
    {
        var result = managedDolphin.ImportUserData(wiiFolder, configFolder);
        if (result.IsFailure || string.IsNullOrEmpty(settings.Get(settings.NAND_ROOT_PATH)))
            return result;
        // Someone pointed this Dolphin at another NAND, which would hide the copy.
        var copy = fileSystem.Path.Combine(settings.Get(settings.USER_FOLDER_PATH), "Wii");
        return settings.Set(settings.NAND_ROOT_PATH, copy) ? Ok() : Fail(t("onboarding.import_failed"));
    }

    public OperationResult SetGameFile(string path) =>
        CheckGameFile(path) is { IsValid: false } check ? Fail(check.Message)
        : settings.Set(settings.GAME_LOCATION, path) ? Ok()
        : Fail(t("message_error.invalid_game_file.unreadable"));

    public DolphinSettingsSnapshot CaptureDolphinSettings() =>
        new(settings.Get(settings.DOLPHIN_LOCATION), settings.Get(settings.USER_FOLDER_PATH), settings.Get(settings.DOLPHIN_MANAGED))
        {
            UnavailableDolphinLocation = settings.DOLPHIN_LOCATION.HasUnavailableValue ? settings.DOLPHIN_LOCATION.UnavailableValue : null,
            UnavailableUserFolderPath = settings.USER_FOLDER_PATH.HasUnavailableValue ? settings.USER_FOLDER_PATH.UnavailableValue : null,
        };

    public void RestoreDolphinSettings(DolphinSettingsSnapshot snapshot)
    {
        // The location goes first: whether a user folder is valid depends on the Dolphin it belongs to.
        Restore(settings.DOLPHIN_LOCATION, snapshot.DolphinLocation, snapshot.UnavailableDolphinLocation);
        Restore(settings.USER_FOLDER_PATH, snapshot.UserFolderPath, snapshot.UnavailableUserFolderPath);
        Restore(settings.DOLPHIN_MANAGED, snapshot.DolphinManaged);
    }

    private void Restore<T>(Setting<T> setting, T value, T? unavailable = default)
    {
        if (!EqualityComparer<T>.Default.Equals(value, setting.DefaultValue))
        {
            settings.Set(setting, value);
            return;
        }

        // A path on a drive that was unplugged at capture time is put back as remembered, so undoing never erases it.
        if (unavailable is not null && setting.RestoreUnavailable(unavailable))
            return;

        // Before the onboarding these are mostly unset, and the path validators reject an empty path.
        setting.Reset();
    }

    public OperationResult Finish()
    {
        CreateMiiDatabase();
        settings.Set(settings.ONBOARDING_COMPLETED, true);
        licenses.LoadLicense();
        return Ok();
    }

    /// <summary>The game only creates its Mii database on first boot; creating an empty one lets the Mii editor work right away.</summary>
    private void CreateMiiDatabase()
    {
        try
        {
            if (miiRepository.Exists())
                return;
            var result = miiRepository.ForceCreateDatabase();
            if (result.IsFailure)
                logger.LogWarning("Could not create an empty Mii database: {Message}", result.Error.Message);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not create an empty Mii database");
        }
    }
}
