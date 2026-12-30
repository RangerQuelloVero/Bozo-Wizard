namespace WheelWizard.ModPacks.Native;

/// <summary>
/// HNS Plus from 215 on runs on the Pulsar engine, in a folder and an XML file of another name. The launcher goes on
/// knowing it as the mod it already had, so saves, friends and rooms stay.
/// </summary>
public static class HnsPulsar
{
    public const string Folder = "HNSPulsar";

    /// <summary>Where it reads what the player adds, from the root of the pack or of the WiiCompiled program.</summary>
    public const string MyStuffFolder = "HNSPulsar/hns/My Stuff";

    private const string OldMyStuffFolder = "hns/My Stuff";
    private const string OldPatchesFolder = "hns/Patches";

    /// <summary>Where a file of the player's in an older version belongs in this one. Paths are with forward slashes.</summary>
    public static string Moved(string path) =>
        new[] { OldMyStuffFolder, OldPatchesFolder }.Any(old =>
            path.Equals(old, StringComparison.OrdinalIgnoreCase) || path.StartsWith(old + "/", StringComparison.OrdinalIgnoreCase)
        )
            ? $"{Folder}/{path}"
            : path;

    /// <summary>A folder written down before the update, as the pack calls it now.</summary>
    public static string Moved(Domain.ModPack pack, string folder) =>
        pack.Document.MyStuff.Any(own => own.Folder.Equals(MyStuffFolder, StringComparison.OrdinalIgnoreCase)) ? Moved(folder) : folder;

    /// <summary>What a WiiCompiled program of this version has next to it.</summary>
    public const string ProgramXml = "HNSPulsar/xml/HNSPulsar.xml";
}
