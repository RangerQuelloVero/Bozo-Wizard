using System.Globalization;
using Microsoft.Extensions.Logging;
using WheelWizard.Shared.Polling;
using WheelWizard.Shared.Services;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks.Online;

/// <summary>Who is playing on WiiLink. It is only started once a mod that plays there is shown.</summary>
public sealed class OnlineStatusService(
    IApiCaller<IWiiLinkApi> api,
    ISaveFriendReader friends,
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
        var friendsTask = Task.Run(friends.ReadProfileIds, cancellationToken);
        await Task.WhenAll(groupsTask, statsTask, friendsTask).WaitAsync(cancellationToken);
        // Stop may run after the request completes but before this continuation.
        cancellationToken.ThrowIfCancellationRequested();

        var groups = await groupsTask;
        var stats = await statsTask;
        var friendIds = await friendsTask;
        // The server leaves a game out of the statistics when nobody plays it.
        int? online = stats.IsSuccess ? stats.Value.GetValueOrDefault(IWiiLinkApi.MarioKartWii)?.Online ?? 0 : null;
        Status = groups.IsSuccess ? new(online, groups.Value.Select(group => MapRoom(group, friendIds)).ToArray()) : null;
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
        var isFriend = ParseId(player.ProfileId) is { } id && friendIds.Contains(id);
        return new(
            string.IsNullOrWhiteSpace(name) ? player.Name ?? "" : name,
            player.FriendCode ?? "",
            ParseInt(player.VersusRating),
            isFriend,
            Math.Max(1, ParseInt(player.Count) ?? 1)
        );
    }

    private static uint? ParseId(string? text) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id != 0 ? id : null;

    private static int? ParseInt(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
}
