using System.IO.Abstractions;
using System.Text.Json;
using System.Text.Json.Serialization;
using WheelWizard.Dolphin.Paths;
using WheelWizard.DolphinInstaller;
using WheelWizard.Launching;
using WheelWizard.Models.RRLaunchModels;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Online;
using WheelWizard.Settings;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement.Controllers;

namespace WheelWizard.ModPacks;

public interface IModPackLaunchService
{
    /// <param name="roomHostId">Whose room to enter, for a pack that can do that. Otherwise the game picks one.</param>
    Task<OperationResult> LaunchAsync(ModPack pack, uint? roomHostId = null);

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
    IWiiCompiledService wiiCompiled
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
            return RoomChoice.IsSupported(fileSystem, pack);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public async Task<OperationResult> LaunchAsync(ModPack pack, uint? roomHostId = null)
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

            // Also without a room, as the file still holds the one from last time.
            if (RoomChoice.IsSupported(fileSystem, pack))
                RoomChoice.Write(fileSystem, pack, roomHostId);
            // What was played without Dolphin comes along.
            wiiCompiled.SyncSave(pack.Id);
            WriteDescriptor(pack, saves.Prepare(pack));
            var batch = settings.Get<bool>(settings.LAUNCH_WITH_DOLPHIN) ? "" : "-b ";
            var descriptor = ShellQuoting.QuoteArgument(fileSystem.Path.GetFullPath(paths.LaunchJsonFilePath), environment.IsWindows);
            var launched = await dolphin.LaunchDolphin(
                $"{batch}-e {descriptor} --config=Dolphin.Core.EnableCheats=False --config=Achievements.Achievements.Enabled=False",
                versionPreflightResult: preflight
            );
            _startedPackId = launched.IsSuccess ? pack.Id : null;
            return launched;
        }
        catch (Exception ex)
        {
            return new OperationError
            {
                Message = t("mod_packs.launch_failed", new { name = pack.Title, error = ex.Message }),
                Exception = ex,
            };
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
                                Choice = choice.Value,
                            })
                            .ToArray(),
                    },
                ],
            },
        };
        fileSystem.File.WriteAllText(paths.LaunchJsonFilePath, JsonSerializer.Serialize(config, JsonOptions));
    }
}
