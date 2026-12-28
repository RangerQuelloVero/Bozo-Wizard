namespace WheelWizard.ModPacks.Native;

/// <summary>
/// A mod the launcher offers by itself, installed from its author's GitHub releases. <paramref name="Id"/> is the name
/// of its XML file in lower case, as for any other mod. A mod with <paramref name="HasOwnServer"/> does not play on
/// WiiLink, and refuses licenses that did. One that <paramref name="NeedsRoom"/> only races against people in an online
/// room: without one it never gets past loading the race, so its WiiCompiled version has working menus and no more.
/// </summary>
public sealed record NativeMod(
    string Id,
    string Title,
    string Owner,
    string Repository,
    string AssetName,
    bool HasOwnServer = false,
    bool NeedsRoom = false
)
{
    /// <summary>In the order the launcher shows them.</summary>
    public static readonly IReadOnlyList<NativeMod> All =
    [
        new("hns-plus", "HNS Plus", "NITROBOZO", "HNS-Plus", "HNS-Plus-Riivolution.zip", HasOwnServer: true, NeedsRoom: true),
    ];

    public static NativeMod? Find(string id) => All.FirstOrDefault(mod => mod.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}

/// <param name="Tag">The release's tag on GitHub, such as "hns-209.1".</param>
public sealed record NativeModRelease(string Tag, string Url, long Size, string Sha256)
{
    public string Version => VersionOf(Tag);

    public static string VersionOf(string tag) => tag[(tag.LastIndexOf('-') + 1)..];
}
