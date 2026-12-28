using WheelWizard.ModPacks.Domain;

namespace WheelWizard.ModPacks.Online;

/// <summary>
/// How a mod plays online. Its region is the number its players search for each other with. Without one, its rooms look
/// the same as everyone else's. A mod the launcher knows nothing about has no info, rather than the wrong numbers.
/// <paramref name="HasOriginalTracks"/> tells whether a track number means the same track as in the game itself.
/// <paramref name="RoomFilePath"/> is where versions that can enter a chosen room read it from, see <see cref="RoomChoice"/>.
/// </summary>
public sealed record ModPackOnlineInfo(string? Region, bool HasOriginalTracks = false, string? RoomFilePath = null)
{
    private static readonly Dictionary<string, ModPackOnlineInfo> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fkw"] = new("20045", HasOriginalTracks: true, RoomFilePath: "fkw/fkw/join.bin"),
        ["hns"] = new((string?)null),
    };

    public static ModPackOnlineInfo? For(ModPack pack) => Known.GetValueOrDefault(pack.Id);
}
