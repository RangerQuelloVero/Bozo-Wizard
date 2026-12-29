using System.Globalization;
using Microsoft.Extensions.Logging;
using WheelWizard.ModPacks.Friends;
using WheelWizard.Shared.Polling;
using WheelWizard.Shared.Services;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks.Online;

/// <summary>Who is playing on WiiLink, on the server of HNS Plus and on that of Retro Rewind. It is only started once a mod that plays there is shown.</summary>
public sealed class OnlineStatusService(
    IApiCaller<IWiiLinkApi> api,
    IApiCaller<IBozoWfcApi> ownApi,
    IApiCaller<IRetroWfcApi> retroApi,
    IFriendList friends,
    IPollingScheduler scheduler,
    TimeProvider timeProvider,
    ILogger<OnlineStatusService> logger
) : ObservablePollingService(60, scheduler, timeProvider, logger)
{
    /// <summary>Null when the server did not answer.</summary>
    public OnlineStatus? Status { get; private set; }

    /// <summary>False until the first answer or failure.</summary>
    public bool IsLoaded { get; private set; }

    protected override async Task ExecuteTaskAsync(CancellationToken cancellationToken)
    {
        var groupsTask = api.CallApiAsync(wiiLink => wiiLink.GetGroupsAsync(IWiiLinkApi.MarioKartWii));
        var statsTask = api.CallApiAsync(wiiLink => wiiLink.GetStatsAsync(IWiiLinkApi.MarioKartWii));
        var ownGroupsTask = ownApi.CallApiAsync(server => server.GetGroupsAsync(IWiiLinkApi.MarioKartWii));
        var ownStatsTask = ownApi.CallApiAsync(server => server.GetStatsAsync(IWiiLinkApi.MarioKartWii));
        var retroTask = retroApi.CallApiAsync(server => server.GetStatusAsync());
        var friendsTask = Task.Run(friends.GetFriends, cancellationToken);
        await Task.WhenAll(groupsTask, statsTask, ownGroupsTask, ownStatsTask, retroTask, friendsTask).WaitAsync(cancellationToken);
        // Stop may run after the request completes but before this continuation.
        cancellationToken.ThrowIfCancellationRequested();

        var groups = await groupsTask;
        var stats = await statsTask;
        var ownGroups = await ownGroupsTask;
        var ownStats = await ownStatsTask;
        var retro = await retroTask;
        var list = await friendsTask;
        HashSet<uint> Ids(WfcServer server) => list.SelectMany(friend => friend.ProfileIds.Where(id => friend.Is(id, server))).ToHashSet();
        var friendIds = Ids(WfcServer.WiiLink);
        var ownFriendIds = Ids(WfcServer.Bozo);
        var retroFriendIds = Ids(WfcServer.RetroWfc);
        // The server leaves a game out of the statistics when nobody plays it.
        int? online = stats.IsSuccess ? stats.Value.GetValueOrDefault(IWiiLinkApi.MarioKartWii)?.Online ?? 0 : null;
        int? ownOnline = ownStats.IsSuccess ? ownStats.Value.GetValueOrDefault(IWiiLinkApi.MarioKartWii)?.Online ?? 0 : null;
        OnlineRoom[] rooms =
        [
            .. groups.IsSuccess ? groups.Value.Select(group => MapRoom(group, friendIds)) : [],
            .. ownGroups.IsSuccess ? ownGroups.Value.Select(group => MapRoom(group, ownFriendIds) with { Server = WfcServer.Bozo }) : [],
            .. retro.IsSuccess ? (retro.Value.Rooms ?? []).Select(room => MapRoom(room, retroFriendIds)) : [],
        ];
        Status =
            groups.IsSuccess || ownGroups.IsSuccess || retro.IsSuccess
                ? new(online, rooms, ownOnline, groups.IsSuccess, ownGroups.IsSuccess, retro.IsSuccess)
                : null;
        IsLoaded = true;
    }

    private static OnlineRoom MapRoom(WiiLinkGroup group, IReadOnlySet<uint> friendIds) =>
        new(
            group.Id,
            group.Type == "anybody",
            !group.Suspend,
            group.Rk,
            (group.Players ?? [])
                .OrderBy(player => ParseInt(player.Key) ?? int.MaxValue)
                .Select(player => MapPlayer(player.Value, friendIds))
                .ToArray(),
            group.Race is { Num: > 0 } race ? new(race.Num, race.Course, race.Cc) : null,
            ParseId(group.Players?.GetValueOrDefault(group.Host ?? "")?.ProfileId)
        );

    private static OnlinePlayer MapPlayer(WiiLinkPlayer player, IReadOnlySet<uint> friendIds)
    {
        var name = player.Mii?.FirstOrDefault()?.Name;
        var id = ParseId(player.ProfileId) ?? 0;
        var isFriend = friendIds.Contains(id);
        return new(
            string.IsNullOrWhiteSpace(name) ? player.Name ?? "" : name,
            player.FriendCode ?? "",
            ParseInt(player.VersusRating),
            isFriend,
            Math.Max(1, ParseInt(player.Count) ?? 1),
            id,
            player.Mii?.FirstOrDefault()?.Data
        );
    }

    private static OnlineRoom MapRoom(RetroWfcRoom room, IReadOnlySet<uint> friendIds)
    {
        var players = room.Players ?? [];
        return new(
            room.Id,
            room.IsPublic,
            room.IsJoinable && !room.IsSuspended,
            room.Rk,
            players
                .Select(player =>
                {
                    var id = ParseId(player.ProfileId) ?? 0;
                    return new OnlinePlayer(
                        player.Name ?? player.Mii?.Name ?? "",
                        player.FriendCode ?? "",
                        player.Vr,
                        friendIds.Contains(id),
                        1,
                        id,
                        player.Mii?.Data,
                        player.IsOpenHost
                    );
                })
                .ToArray(),
            HostId: ParseId(players.FirstOrDefault(player => player.SlotId == room.Host)?.ProfileId),
            Server: WfcServer.RetroWfc
        );
    }

    private static uint? ParseId(string? text) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id != 0 ? id : null;

    private static int? ParseInt(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
}
