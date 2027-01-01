namespace WheelWizard.ModPacks.Native;

/// <summary>
/// A mod the launcher offers by itself, installed from its author's GitHub releases or, with an
/// <paramref name="UpdateServer"/>, from the server its team updates it through. <paramref name="Id"/> is the name
/// of its XML file in lower case, as for any other mod. A mod with <paramref name="HasOwnServer"/> does not play on
/// WiiLink, and refuses licenses that did. One with a <paramref name="BuildFeedUrl"/> has a WiiCompiled version made by
/// its author, which plays online with those on Dolphin: the feed says which package compiles it. One with
/// <paramref name="BuildPackageOf"/> another mod is compiled with that mod's package, from the
/// <paramref name="PcCodePath"/> in its own files; a release without that file only runs on Dolphin. An <paramref name="AssetName"/> may have one
/// <c>*</c>, where its author writes the version. <paramref name="FeedSection"/> is the part of the feed for a mod
/// that is not the one at its top, and <paramref name="XmlName"/> the name of its XML file when that is not its id.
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
    string? AlwaysOnOption = null,
    string? BuildPackageOf = null,
    string? PcCodePath = null,
    string? FeedSection = null,
    string? XmlName = null,
    bool CanChooseVersion = false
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
            "HNS-Plus-Pulsar.zip",
            HasOwnServer: true,
            BuildFeedUrl: "https://github.com/NITROBOZO/HNS-Plus-Launcher/releases/latest/download/release.json",
            // The top of the feed is the version before Pulsar, which Unhinged GP is still compiled with.
            FeedSection: "Pulsar",
            XmlName: "hnspulsar"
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
        // Plays on the server of HNS Plus, in rooms of its own. WiiCompiled stops at its code for Dolphin.
        new(
            "unhingedgp",
            "Unhinged GP",
            "RangerQuelloVero",
            "unhinged-gp",
            "UnhingedGP-*.zip",
            HasOwnServer: true,
            AlwaysOnOption: "Pack",
            BuildPackageOf: "hns-plus",
            PcCodePath: "UnhingedGP/Binaries-PC/Code.pul",
            CanChooseVersion: true
        ),
    ];

    /// <summary>What the download is saved as.</summary>
    public string FileName => AssetName.Replace("*", "latest");

    public bool IsAsset(string name) =>
        AssetName.Split('*') is [var start, var end]
            ? name.Length >= start.Length + end.Length
                && name.StartsWith(start, StringComparison.Ordinal)
                && name.EndsWith(end, StringComparison.Ordinal)
            : name == AssetName;

    /// <summary>The id of the pack whose XML file has this name.</summary>
    public static string IdOf(string xmlName) => All.FirstOrDefault(mod => mod.XmlName == xmlName)?.Id ?? xmlName;

    public static NativeMod? Find(string id) => All.FirstOrDefault(mod => mod.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}

/// <param name="Tag">The release's tag on GitHub, such as "hns-209.1" or "ugp-v0.1.0".</param>
/// <param name="IsPreview">A pre-release, which is only installed when asked for.</param>
public sealed record NativeModRelease(string Tag, string Url, long Size, string Sha256, bool IsPreview = false)
{
    public string Version => VersionOf(Tag);

    public static string VersionOf(string tag) => tag[(tag.LastIndexOf('-') + 1)..].TrimStart('v');
}
