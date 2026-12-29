namespace WheelWizard.ModPacks.Native;

/// <summary>
/// A mod the launcher offers by itself, installed from its author's GitHub releases or, with an
/// <paramref name="UpdateServer"/>, from the server its team updates it through. <paramref name="Id"/> is the name
/// of its XML file in lower case, as for any other mod. A mod with <paramref name="HasOwnServer"/> does not play on
/// WiiLink, and refuses licenses that did. One with a <paramref name="BuildFeedUrl"/> has a WiiCompiled version made by
/// its author, which plays online with those on Dolphin: the feed says which package compiles it.
/// </summary>
public sealed record NativeMod(
    string Id,
    string Title,
    string Owner,
    string Repository,
    string AssetName,
    bool HasOwnServer = false,
    string? BuildFeedUrl = null,
    string? UpdateServer = null,
    string? AlwaysOnOption = null
)
{
    /// <summary>In the order the launcher shows them.</summary>
    public static readonly IReadOnlyList<NativeMod> All =
    [
        new(
            "hns-plus",
            "HNS Plus",
            "NITROBOZO",
            "HNS-Plus",
            "HNS-Plus-Riivolution.zip",
            HasOwnServer: true,
            BuildFeedUrl: "https://github.com/NITROBOZO/HNS-Plus-Launcher/releases/latest/download/release.json"
        ),
        // The name of its XML file is what it is known by.
        new(
            "retrorewind6",
            "Retro Rewind",
            "",
            "",
            "",
            HasOwnServer: true,
            UpdateServer: "https://update.rwfc.net/RetroRewind/",
            AlwaysOnOption: "Pack"
        ),
    ];

    public static NativeMod? Find(string id) => All.FirstOrDefault(mod => mod.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}

/// <param name="Tag">The release's tag on GitHub, such as "hns-209.1".</param>
public sealed record NativeModRelease(string Tag, string Url, long Size, string Sha256)
{
    public string Version => VersionOf(Tag);

    public static string VersionOf(string tag) => tag[(tag.LastIndexOf('-') + 1)..];
}
