using WheelWizard.Models.Enums;

namespace WheelWizard.WiiManagement.GameLicense;

/// <summary>Where the licenses are. Every mod has a save of its own.</summary>
/// <summary>The online services the mods play on. Each gives its players other friend codes.</summary>
public enum WfcServer
{
    WiiLink,

    /// <summary>That of HNS Plus.</summary>
    Bozo,

    /// <summary>That of Retro Rewind.</summary>
    RetroWfc,

    /// <summary>UGP Connection, that of Unhinged GP.</summary>
    Ugp,
}

public interface IGameSaves
{
    /// <summary>The mod whose save is in use, or null while that is the save of Mario Kart Wii itself.</summary>
    string? ActiveModTitle { get; }

    /// <summary>The save of the mod in front, or of Mario Kart Wii itself while that mod is not installed.</summary>
    string GetActiveSaveFilePath(MarioKartWiiEnums.Regions region);

    /// <summary>The saves of the mods that play on that server, in every region.</summary>
    IReadOnlyList<string> GetSaveFilePaths(WfcServer server);
}
