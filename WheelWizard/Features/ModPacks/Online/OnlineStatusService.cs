using System.Globalization;
using Microsoft.Extensions.Logging;
using WheelWizard.ModPacks.Friends;
using WheelWizard.Shared.Polling;
using WheelWizard.Shared.Services;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks.Online;

/// <summary>Who is playing on WiiLink, on the server of HNS Plus, on UGP Connection and on that of Retro Rewind. It is only started once a mod that plays there is shown.</summary>
public sealed class OnlineStatusService(
    IApiCaller<IWiiLinkApi> api,
    IApiCaller<IBozoWfcApi> ownApi,
    IApiCaller<IUgpWfcApi> ugpApi,
    IApiCaller<IRetroWfcApi> retroApi,
    IFriendList friends,
    IPollingScheduler scheduler,
    TimeProvider timeProvider,
    ILogger<OnlineStatusService> logger
) : ObservablePollingService(RefreshSeconds, scheduler, timeProvider, logger)
{
    // UGP Connection is asked this often, for friends to show up as they come. The others are not ours to load.
    private const int RefreshSeconds = 10;
    private static readonly TimeSpan OthersInterval = TimeSpan.FromSeconds(60);

    private readonly TimeProvider _clock = timeProvider;
    private DateTimeOffset _othersAt;
    private Task<OperationResult<List<WiiLinkGroup>>>? _groups;
    private Task<OperationResult<Dictionary<string, WiiLinkGameStats>>>? _stats;
    private Task<OperationResult<List<WiiLinkGroup>>>? _ownGroups;
    private Task<OperationResult<Dictionary<string, WiiLinkGameStats>>>? _ownStats;
    private Task<OperationResult<RetroWfcStatus>>? _retro;
    private Task<OperationResult<List<WiiLinkGroup>>>? _ugpGroups;

    /// <summary>Null when the server did not answer.</summary>
    public OnlineStatus? Status { get; private set; }

    /// <summary>False until the first answer or failure.</summary>
    public bool IsLoaded { get; private set; }

    protected override async Task ExecuteTaskAsync(CancellationToken cancellationToken)
    {
        var refreshOthers = _groups == null || _clock.GetUtcNow() - _othersAt >= OthersInterval;
        if (refreshOthers)
        {
            _othersAt = _clock.GetUtcNow();
            _groups = api.CallApiAsync(wiiLink => wiiLink.GetGroupsAsync(IWiiLinkApi.MarioKartWii));
            _stats = api.CallApiAsync(wiiLink => wiiLink.GetStatsAsync(IWiiLinkApi.MarioKartWii));
            _retro = retroApi.CallApiAsync(server => server.GetStatusAsync());
            _ownGroups = ownApi.CallApiAsync(server => server.GetGroupsAsync(IWiiLinkApi.MarioKartWii));
            _ownStats = ownApi.CallApiAsync(server => server.GetStatsAsync(IWiiLinkApi.MarioKartWii));
        }
        // One that does not answer is not asked more often than the others.
        if (refreshOthers || _ugpGroups is { IsCompletedSuccessfully: true, Result.IsSuccess: true })
            _ugpGroups = ugpApi.CallApiAsync(server => server.GetGroupsAsync(IWiiLinkApi.MarioKartWii));
        var groupsTask = _groups!;
        var statsTask = _stats!;
        var ownGroupsTask = _ownGroups!;
        var ownStatsTask = _ownStats!;
        var retroTask = _retro!;
        var ugpGroupsTask = _ugpGroups!;
        var friendsTask = Task.Run(friends.GetFriends, cancellationToken);
        await Task.WhenAll(groupsTask, statsTask, ownGroupsTask, ownStatsTask, retroTask, ugpGroupsTask, friendsTask)
            .WaitAsync(cancellationToken);
        // Stop may run after the request completes but before this continuation.
        cancellationToken.ThrowIfCancellationRequested();

        var groups = await groupsTask;
        var stats = await statsTask;
        var ownGroups = await ownGroupsTask;
        var ownStats = await ownStatsTask;
        var retro = await retroTask;
        var ugpGroups = await ugpGroupsTask;
        var list = await friendsTask;
        HashSet<uint> Ids(WfcServer server) => list.SelectMany(friend => friend.ProfileIds.Where(id => friend.Is(id, server))).ToHashSet();
        var friendIds = Ids(WfcServer.WiiLink);
        var ownFriendIds = Ids(WfcServer.Bozo);
        var retroFriendIds = Ids(WfcServer.RetroWfc);
        var ugpFriendIds = Ids(WfcServer.Ugp);
        // The server leaves a game out of the statistics when nobody plays it.
        int? online = stats.IsSuccess ? stats.Value.GetValueOrDefault(IWiiLinkApi.MarioKartWii)?.Online ?? 0 : null;
        int? ownOnline = ownStats.IsSuccess ? ownStats.Value.GetValueOrDefault(IWiiLinkApi.MarioKartWii)?.Online ?? 0 : null;
        var presence = await GetPresenceAsync(ugpFriendIds, ugpGroups.IsSuccess, cancellationToken);
        OnlineRoom[] rooms =
        [
            .. groups.IsSuccess ? groups.Value.Select(group => MapRoom(group, friendIds)) : [],
            .. ownGroups.IsSuccess ? ownGroups.Value.Select(group => MapRoom(group, ownFriendIds) with { Server = WfcServer.Bozo }) : [],
            .. retro.IsSuccess ? (retro.Value.Rooms ?? []).Select(room => MapRoom(room, retroFriendIds)) : [],
            .. ugpGroups.IsSuccess ? ugpGroups.Value.Select(group => MapRoom(group, ugpFriendIds) with { Server = WfcServer.Ugp }) : [],
        ];
        // A friend waiting alone in their room is in no list of rooms: add it, so that it can be entered.
        var inRooms = rooms
            .Where(room => room.Server == WfcServer.Ugp)
            .SelectMany(room => room.Players)
            .Select(player => player.ProfileId)
            .ToHashSet();
        rooms =
        [
            .. rooms,
            .. presence
                .Where(friend => friend.Online && friend.Hosting && !inRooms.Contains(friend.Pid))
                .Select(friend => MapWaitingRoom(friend, list.FirstOrDefault(known => known.Is(friend.Pid, WfcServer.Ugp))?.Name)),
        ];
        var ugpFriendsOnline = presence.Where(friend => friend.Online).Select(friend => friend.Pid).ToHashSet();
        Status =
            groups.IsSuccess || ownGroups.IsSuccess || retro.IsSuccess || ugpGroups.IsSuccess
                ? new(
                    online,
                    rooms,
                    ownOnline,
                    groups.IsSuccess,
                    ownGroups.IsSuccess,
                    retro.IsSuccess,
                    ugpGroups.IsSuccess,
                    ugpFriendsOnline
                )
                : null;
        IsLoaded = true;
    }

    private async Task<IReadOnlyList<OwnServerPresence>> GetPresenceAsync(
        IReadOnlySet<uint> friendIds,
        bool serverAnswers,
        CancellationToken cancellationToken
    )
    {
        // The server takes at most 64 at a time.
        if (!serverAnswers || friendIds.Count == 0)
            return [];
        List<OwnServerPresence> found = [];
        foreach (var part in friendIds.Chunk(64))
        {
            var result = await ugpApi.CallApiAsync(server => server.GetPresenceAsync(string.Join(',', part))).WaitAsync(cancellationToken);
            if (result.IsFailure)
                return [];
            found.AddRange(result.Value);
        }
        return found;
    }

    private static OnlineRoom MapWaitingRoom(OwnServerPresence friend, string? knownName) =>
        new(
            $"waiting-{friend.Pid}",
            false,
            true,
            null,
            [
                new(
                    string.IsNullOrWhiteSpace(friend.Name) ? knownName ?? "" : friend.Name,
                    "",
                    null,
                    true,
                    1,
                    friend.Pid,
                    IsOpenHost: friend.IsOpenHost
                ),
            ],
            HostId: friend.Pid,
            Server: WfcServer.Ugp
        );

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
            player.Mii?.FirstOrDefault()?.Data,
            player.IsOpenHost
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
