using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks.Online;

public sealed record OnlinePlayer(
    string Name,
    string FriendCode,
    int? Rating,
    bool IsFriend,
    int LocalPlayers,
    uint ProfileId = 0,
    string? MiiData = null,
    // Retro WFC and UGP Connection say it.
    bool IsOpenHost = false
);

/// <summary>The race a room plays, or played last.</summary>
public sealed record OnlineRace(int Number, int Course, int EngineClass);

/// <summary>A room is open during a race, and closed while its players pick the next one or when it is full.</summary>
public sealed record OnlineRoom(
    string Id,
    bool IsPublic,
    bool IsOpen,
    string? Region,
    IReadOnlyList<OnlinePlayer> Players,
    OnlineRace? Race = null,
    uint? HostId = null,
    WfcServer Server = WfcServer.WiiLink
)
{
    public const int MaxPlayers = 12;

    public bool CanJoin => IsOpen && PlayerCount < MaxPlayers;
    public int? AverageRating => Players.Any(player => player.Rating != null) ? (int)Players.Average(player => player.Rating)! : null;
    public int PlayerCount => Players.Sum(player => player.LocalPlayers);
    public bool HasFriend => Players.Any(player => player.IsFriend);
}

/// <summary>The players are those of WiiLink, then of the other servers. A server that did not answer adds no rooms.</summary>
public sealed record OnlineStatus(
    int? OnlinePlayers,
    IReadOnlyList<OnlineRoom> Rooms,
    int? OwnServerPlayers = null,
    bool HasMainServer = true,
    bool HasOwnServer = true,
    bool HasRetroServer = true,
    bool HasUgpServer = true,
    // Profile numbers of friends online on UGP Connection, in a room or not.
    IReadOnlySet<uint>? UgpFriendsOnline = null
)
{
    public bool Knows(ModPackOnlineInfo mod) =>
        mod.Server switch
        {
            WfcServer.Bozo => HasOwnServer,
            WfcServer.Ugp => HasUgpServer,
            WfcServer.RetroWfc => HasRetroServer,
            _ => HasMainServer,
        };

    /// <summary>Friends in a room, whichever mod they play, and those UGP Connection says are online outside one.</summary>
    public int OnlineFriends
    {
        get
        {
            var inRooms = Rooms.Sum(room => room.Players.Count(player => player.IsFriend));
            var shown = Rooms
                .Where(room => room.Server == WfcServer.Ugp)
                .SelectMany(room => room.Players)
                .Select(player => player.ProfileId);
            return inRooms + (UgpFriendsOnline?.Except(shown).Count() ?? 0);
        }
    }

    public IReadOnlyList<OnlineRoom> RoomsOf(ModPackOnlineInfo mod) =>
        // Friend rooms are how HNS Plus is played, and Retro Rewind has its server to itself: there every room counts
        // that no other mod can tell apart by its region.
        mod.Region == null
            ? mod.Server == WfcServer.WiiLink
                ? []
                : Rooms.Where(room => room.Server == mod.Server && !ModPackOnlineInfo.IsClaimed(room)).ToArray()
            : mod.Server == WfcServer.WiiLink
                ? Rooms.Where(room => room.Server == mod.Server && room.IsPublic && mod.HasRegionOf(room)).ToArray()
                // A friend room of a shared server has no region: it may be of this mod as well as of another there.
                : Rooms
                    .Where(room =>
                        room.Server == mod.Server && (mod.HasRegionOf(room) || (!room.IsPublic && !ModPackOnlineInfo.IsClaimed(room)))
                    )
                    .ToArray();
}
