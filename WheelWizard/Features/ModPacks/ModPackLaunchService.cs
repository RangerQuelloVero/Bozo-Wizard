using System.IO.Abstractions;
using System.Text.Json;
using System.Text.Json.Serialization;
using WheelWizard.Discord;
using WheelWizard.Dolphin.Paths;
using WheelWizard.DolphinInstaller;
using WheelWizard.Launching;
using WheelWizard.Models.RRLaunchModels;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Online;
using WheelWizard.ModPacks.Views;
using WheelWizard.Settings;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement.Controllers;

namespace WheelWizard.ModPacks;

public interface IModPackLaunchService
{
    /// <param name="roomHostId">Whose room to enter, for a pack that can do that. Otherwise the game picks one.</param>
    Task<OperationResult> LaunchAsync(ModPack pack, uint? roomHostId = null);

    /// <summary>The game without any mod, with its own save. Its running id is <see cref="ModPackItem.OriginalId"/>.</summary>
    Task<OperationResult> LaunchOriginalAsync();

    /// <summary>Whether the installed version of the pack can enter a chosen room.</summary>
    bool CanChooseRoom(ModPack pack);

    /// <summary>The pack that was started from here, for as long as Dolphin stays open.</summary>
    string? GetRunningPackId();
}

public sealed class ModPackLaunchService(
    ISettingsManager settings,
    IFileSystem fileSystem,
    IRuntimeEnvironment environment,
    IModPackLibrary library,
    IModPackPaths paths,
    IModPackSaves saves,
    IDolphinPaths dolphinPaths,
    IDolphinLaunchService dolphin,
    IDolphinOnDemand dolphinOnDemand,
    IWiiRemoteConfigurationService remotes,
    IProcessLauncher processes,
    IWiiCompiledService wiiCompiled,
    ILicenseSync licenses,
    IQuickOnline quickOnline,
    IFriendJoin friendJoin,
    MyStuff.IMyStuffService myStuff
) : IModPackLaunchService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private string? _startedPackId;

    public string? GetRunningPackId()
    {
        if (
            _startedPackId != null
            && processes.GetProcessIds(fileSystem.Path.GetFileNameWithoutExtension(dolphinPaths.ExecutablePath)).Count == 0
        )
            _startedPackId = null;
        return _startedPackId;
    }

    public bool CanChooseRoom(ModPack pack)
    {
        try
        {
            return RoomChoice.IsSupported(fileSystem, pack) || friendJoin.IsSupported(pack);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public Task<OperationResult> LaunchAsync(ModPack pack, uint? roomHostId = null) =>
        LaunchInDolphinAsync(
            pack.Id,
            pack.Title,
            () =>
            {
                // Also without a room, as the file still holds the one from last time.
                if (RoomChoice.IsSupported(fileSystem, pack))
                    RoomChoice.Write(fileSystem, pack, roomHostId);
                // What was played without Dolphin comes along, and the licenses as the other mods have them.
                wiiCompiled.SyncSave(pack.Id);
                licenses.Sync();
                quickOnline.Prepare(pack, false);
                if (myStuff.Refresh(pack) is { IsFailure: true } stuff)
                    throw new InvalidOperationException(stuff.Error.Message);
                if (friendJoin.Prepare(pack, roomHostId) is { IsFailure: true } join)
                    throw new InvalidOperationException(join.Error.Message);
                WriteDescriptor(pack, saves.Prepare(pack));
                return paths.LaunchJsonFilePath;
            }
        );

    public Task<OperationResult> LaunchOriginalAsync() =>
        LaunchInDolphinAsync(
            ModPackItem.OriginalId,
            t("mod_packs.original.title"),
            () =>
            {
                licenses.Sync();
                return settings.Get<string>(settings.GAME_LOCATION);
            }
        );

    /// <param name="prepare">Gives what Dolphin is to open, once nothing stands in the way.</param>
    private async Task<OperationResult> LaunchInDolphinAsync(string id, string title, Func<string> prepare)
    {
        try
        {
            // Someone who only played with WiiCompiled so far.
            if (dolphinOnDemand.IsMissing)
            {
                try
                {
                    var installed = await dolphinOnDemand.InstallAsync();
                    if (installed.IsFailure)
                        return installed;
                }
                catch (OperationCanceledException)
                {
                    // The player changed their mind.
                    return Ok();
                }
            }
            if (!settings.PathsSetupCorrectly())
                return Fail(t("mod_packs.setup_needed"));

            // Check first so a blocked launch does not close a running Dolphin.
            var preflight = await dolphin.PreflightDolphinVersionAsync();
            if (preflight.IsFailure)
                return preflight;
            var closed = dolphin.KillDolphin();
            if (closed.IsFailure)
                return closed;

            if (settings.Get<bool>(settings.FORCE_WIIMOTE))
                remotes.SetVirtualRemoteEnabled(dolphinPaths.ConfigFolderPath, false);

            var opened = fileSystem.Path.GetFullPath(prepare());
            var batch = settings.Get<bool>(settings.LAUNCH_WITH_DOLPHIN) ? "" : "-b ";
            var descriptor = ShellQuoting.QuoteArgument(opened, environment.IsWindows);
            // Two programs telling Discord about one game would show it twice.
            var presence = DiscordApp.IsInCharge ? " --config=Dolphin.General.UseDiscordPresence=False" : "";
            // Writes what the game says to dolphin.log, for a problem report. Only for this start, not the user's settings.
            var log =
                " --config=Logger.Options.WriteToFile=True --config=Logger.Logs.OSREPORT=True"
                + " --config=Logger.Logs.OSREPORT_HLE=True --config=Logger.Logs.BOOT=True"
                + " --config=Logger.Logs.CORE=True --config=Logger.Logs.MASTER=True";
            var launched = await dolphin.LaunchDolphin(
                $"{batch}-e {descriptor} --config=Dolphin.Core.EnableCheats=False --config=Achievements.Achievements.Enabled=False{presence}{log}",
                versionPreflightResult: preflight
            );
            _startedPackId = launched.IsSuccess ? id : null;
            return launched;
        }
        catch (Exception ex)
        {
            return new OperationError { Message = t("mod_packs.launch_failed", new { name = title, error = ex.Message }), Exception = ex };
        }
    }

    private void WriteDescriptor(ModPack pack, ModPackSavePatch save)
    {
        var config = new LaunchConfig
        {
            Type = "dolphin-game-mod-descriptor",
            Version = 1,
            DisplayName = pack.Title,
            BaseFile = fileSystem.Path.GetFullPath(settings.Get<string>(settings.GAME_LOCATION)),
            Riivolution = new()
            {
                Patches =
                [
                    // Dolphin takes the first save it finds, so this one wins from a save the pack picks itself.
                    new()
                    {
                        Root = save.RootFolderPath,
                        Xml = save.XmlFilePath,
                        Options =
                        [
                            new()
                            {
                                SectionName = ModPackSavePatch.Section,
                                OptionName = ModPackSavePatch.Option,
                                Choice = 1,
                            },
                        ],
                    },
                    new()
                    {
                        Root = fileSystem.Path.GetFullPath(pack.RootFolderPath),
                        Xml = fileSystem.Path.GetFullPath(pack.XmlFilePath),
                        // Every option is written out, as Dolphin otherwise applies the XML's own default.
                        Options = library
                            .GetChoices(pack)
                            .Select(choice => new OptionConfig
                            {
                                SectionName = choice.Key.Section,
                                OptionName = choice.Key.Name,
                                // Without it the game starts as if there were no mod.
                                Choice =
                                    choice.Key.Name == NativeMod.Find(pack.Id)?.AlwaysOnOption ? Math.Max(1, choice.Value) : choice.Value,
                            })
                            .ToArray(),
                    },
                ],
            },
        };
        fileSystem.File.WriteAllText(paths.LaunchJsonFilePath, JsonSerializer.Serialize(config, JsonOptions));
    }
}
