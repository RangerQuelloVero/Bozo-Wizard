using WheelWizard.ModPacks.Domain;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks.Online;

/// <summary>
/// How a mod plays online. Its region is the number its players search for each other with. Without one, its rooms look
/// the same as everyone else's. A mod the launcher knows nothing about has no info, rather than the wrong numbers.
/// <paramref name="HasOriginalTracks"/> tells whether a track number means the same track as in the game itself.
/// <paramref name="Server"/> is where it plays. On one other than WiiLink, every room is one of its own.
/// <paramref name="RoomFilePath"/> is where versions that can enter a chosen room read it from, see <see cref="RoomChoice"/>.
/// </summary>
public sealed record ModPackOnlineInfo(
    string? Region,
    bool HasOriginalTracks = false,
    string? RoomFilePath = null,
    WfcServer Server = WfcServer.WiiLink
)
{
    private static readonly Dictionary<string, ModPackOnlineInfo> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fkw"] = new("20045", HasOriginalTracks: true, RoomFilePath: "fkw/fkw/join.bin"),
        ["hns"] = new((string?)null),
        ["hns-plus"] = new((string?)null, Server: WfcServer.Bozo),
        ["retrorewind6"] = new((string?)null, Server: WfcServer.RetroWfc),
        // PAL only, on the server of HNS Plus with a region of its own.
        ["unhingedgp"] = new("5721", Server: WfcServer.Bozo),
    };

    public static ModPackOnlineInfo? For(ModPack pack) => Known.GetValueOrDefault(pack.Id);

    /// <summary>A region such as "vs_5721" ends with the number of the mod it is played with.</summary>
    public bool HasRegionOf(OnlineRoom room) => Region != null && room.Region?.EndsWith($"_{Region}", StringComparison.Ordinal) == true;

    /// <summary>Whether a room is that of a mod with its own region there, and so of no mod without one.</summary>
    public static bool IsClaimed(OnlineRoom room) => Known.Values.Any(mod => mod.Server == room.Server && mod.HasRegionOf(room));
}
