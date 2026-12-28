using System.IO.Abstractions;
using WheelWizard.DiscImages;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.Settings;

namespace WheelWizard.WiiManagement.GameLicense;

public interface ISaveRegionService
{
    /// <summary>The regions Dolphin has a Mario Kart Wii save for.</summary>
    IReadOnlyList<MarioKartWiiEnums.Regions> GetAvailableRegions();

    /// <summary>The region of the Mario Kart Wii game file in the settings, or <c>None</c> when it can't be read.</summary>
    MarioKartWiiEnums.Regions GetGameFileRegion();

    /// <summary>
    /// The region whose save Dolphin will use: the game file's region when it can be read,
    /// otherwise the last used region, otherwise the first region that has a save.
    /// </summary>
    MarioKartWiiEnums.Regions ResolveActiveRegion();
}

public sealed class SaveRegionService(
    IFileSystem fileSystem,
    ISettingsManager settings,
    IDiscImageService discImages,
    IDolphinPaths dolphinPaths
) : ISaveRegionService
{
    public IReadOnlyList<MarioKartWiiEnums.Regions> GetAvailableRegions() =>
        Enum.GetValues<MarioKartWiiEnums.Regions>()
            .Where(region =>
                region != MarioKartWiiEnums.Regions.None
                && fileSystem.File.Exists(fileSystem.Path.GetSaveFilePath(dolphinPaths.WiiFolderPath, region))
            )
            .ToList();

    public MarioKartWiiEnums.Regions GetGameFileRegion()
    {
        var info = discImages.ReadInfo(settings.Get<string>(settings.GAME_LOCATION));
        return info.IsSuccess ? GameRegion.FromGameId(info.Value.GameId) : MarioKartWiiEnums.Regions.None;
    }

    public MarioKartWiiEnums.Regions ResolveActiveRegion()
    {
        var gameRegion = GetGameFileRegion();
        if (gameRegion != MarioKartWiiEnums.Regions.None)
            return gameRegion;

        var lastRegion = settings.Get<MarioKartWiiEnums.Regions>(settings.GAME_REGION);
        return lastRegion != MarioKartWiiEnums.Regions.None
            ? lastRegion
            : GetAvailableRegions().FirstOrDefault(MarioKartWiiEnums.Regions.None);
    }
}
