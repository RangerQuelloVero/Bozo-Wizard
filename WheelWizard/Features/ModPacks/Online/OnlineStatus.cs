namespace WheelWizard.ModPacks.Online;

public sealed record OnlinePlayer(string Name, string FriendCode, int? Rating, bool IsFriend, int LocalPlayers);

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
    uint? HostId = null
)
{
    public const int MaxPlayers = 12;

    public bool CanJoin => IsOpen && PlayerCount < MaxPlayers;
    public int? AverageRating => Players.Any(player => player.Rating != null) ? (int)Players.Average(player => player.Rating)! : null;
    public int PlayerCount => Players.Sum(player => player.LocalPlayers);
    public bool HasFriend => Players.Any(player => player.IsFriend);
}

public sealed record OnlineStatus(int? OnlinePlayers, IReadOnlyList<OnlineRoom> Rooms)
{
    /// <summary>Friends are only visible while they are in a room, whichever mod they play.</summary>
    public int OnlineFriends => Rooms.Sum(room => room.Players.Count(player => player.IsFriend));

    public IReadOnlyList<OnlineRoom> RoomsOf(ModPackOnlineInfo mod) =>
        mod.Region == null
            ? []
            : Rooms.Where(room => room.IsPublic && room.Region?.EndsWith($"_{mod.Region}", StringComparison.Ordinal) == true).ToArray();
}
