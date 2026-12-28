using WheelWizard.ModPacks.Domain;

namespace WheelWizard.ModPacks.Online;

/// <summary>A game you could play. It has no mod when the server does not tell which one it is.</summary>
public sealed record FoundGame(ModPack? Pack, OnlineRoom Room);

/// <summary>Sorts out which rooms belong to the installed mods, best ones to join first.</summary>
public static class GameFinder
{
    /// <param name="only">The one mod to look for, or null for all of them.</param>
    public static IReadOnlyList<FoundGame> Find(OnlineStatus status, IEnumerable<ModPack> installed, ModPack? only, bool onlyJoinable) =>
        installed
            .Where(pack => only == null || pack.Id == only.Id)
            .SelectMany(pack =>
                ModPackOnlineInfo.For(pack) is { } info ? status.RoomsOf(info).Select(room => new FoundGame(pack, room)) : []
            )
            .Where(game => !onlyJoinable || game.Room.CanJoin)
            .OrderByDescending(game => game.Room.HasFriend)
            .ThenByDescending(game => game.Room.CanJoin)
            .ThenByDescending(game => game.Room.PlayerCount)
            .ToArray();

    /// <summary>Where the friends are that <see cref="Find"/> cannot place in a mod.</summary>
    public static IReadOnlyList<FoundGame> FindOtherFriends(OnlineStatus status, IEnumerable<ModPack> installed)
    {
        var placed = installed.Select(ModPackOnlineInfo.For).OfType<ModPackOnlineInfo>().SelectMany(status.RoomsOf);
        return status.Rooms.Where(room => room.HasFriend).Except(placed).Select(room => new FoundGame(null, room)).ToArray();
    }
}
