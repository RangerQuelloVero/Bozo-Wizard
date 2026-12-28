using WheelWizard.Models.Enums;

namespace WheelWizard.WiiManagement.GameLicense;

/// <summary>Where the licenses are. Every mod has a save of its own.</summary>
public interface IGameSaves
{
    /// <summary>The mod whose save is in use, or null while that is the save of Mario Kart Wii itself.</summary>
    string? ActiveModTitle { get; }

    /// <summary>The save of the mod in front, or of Mario Kart Wii itself while that mod is not installed.</summary>
    string GetActiveSaveFilePath(MarioKartWiiEnums.Regions region);

    /// <summary>The saves of the mods whose friends can be found on WiiLink, in every region.</summary>
    IReadOnlyList<string> GetWiiLinkSaveFilePaths();

    /// <summary>The same for the mods with a server of their own, whose friends are other numbers.</summary>
    IReadOnlyList<string> GetOwnServerSaveFilePaths();
}
