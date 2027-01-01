using System.Globalization;
using System.IO.Abstractions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Online;
using WheelWizard.ModPacks.Views;
using WheelWizard.Settings;
using WheelWizard.Shared.Services;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.Discord;

/// <summary>The Discord application the presence is shown under. Its name is what Discord says is being played.</summary>
public static class DiscordApp
{
    /// <summary>
    /// The "Application ID" of Bozo Wizard at discord.com/developers/applications. It is not a secret. While empty,
    /// the launcher leaves Discord alone.
    /// </summary>
    public const string ApplicationId = "1587959538093662260";

    /// <summary>
    /// Whether the launcher is the one to tell Discord about the game. Then Dolphin and WiiCompiled are told not to, also
    /// when the player turned the presence off.
    /// </summary>
    public static bool IsInCharge => ApplicationId.Length > 0;
}

public interface IDiscordPresence
{
    /// <summary>Keeps Discord up to date until the launcher closes.</summary>
    void Start();
}

public sealed class DiscordPresence(
    ISettingsManager settings,
    IModPackLibrary library,
    IModPackLaunchService launch,
    IWiiCompiledService wiiCompiled,
    INativeModService native,
    IGameSaves saves,
    IApiCaller<IUgpWfcApi> server,
    IFileSystem files,
    ILogger<DiscordPresence> logger
) : IDiscordPresence, IDisposable
{
    private const string DownloadUrl = "https://github.com/RangerQuelloVero/Bozo-Wizard/releases/latest";

    // The medallion of the launcher, as it is in the repository.
    private const string LogoUrl =
        "https://raw.githubusercontent.com/RangerQuelloVero/Bozo-Wizard/main/WheelWizard/Resources/Images/DiscordLogo.png";

    // The mod that says more about its games, and that friends can be invited to.
    private const string Ugp = "unhingedgp";

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    // Said again now and then, so it comes back after Discord was restarted.
    private static readonly TimeSpan Repeat = TimeSpan.FromSeconds(30);

    private readonly CancellationTokenSource _stop = new();
    private readonly DiscordIpc _discord = new();
    private bool _started;

    /// <param name="Program">Dolphin or WiiCompiled while a game runs, else null.</param>
    /// <param name="Note">What is known about the game online.</param>
    /// <param name="Party">The room, when in one.</param>
    private sealed record Shown(string Details, string? Program, string? Note = null, Party? Party = null);

    /// <param name="Secret">Given to those who accept an invite. Null when nobody can be invited.</param>
    private sealed record Party(string Id, int Size, string? Secret);

    public void Start()
    {
        if (_started || !DiscordApp.IsInCharge || !OperatingSystem.IsWindows())
            return;
        _started = true;
        _discord.Joined += secret => Dispatcher.UIThread.Post(() => _ = JoinAsync(secret));
        // On every PC: Discord needs it for who accepts an invite, also with the launcher closed.
        Register();
        var token = _stop.Token;
        _ = Task.Run(() => RunAsync(token), token);
    }

    private async Task RunAsync(CancellationToken token)
    {
        Shown? sent = null;
        var sentAt = DateTime.MinValue;
        var since = DateTimeOffset.UtcNow;
        using var timer = new PeriodicTimer(Interval);
        try
        {
            do
            {
                try
                {
                    if (!settings.DISCORD_PRESENCE.Get())
                    {
                        // Closing the connection takes the presence away.
                        _discord.Dispose();
                        sent = null;
                        continue;
                    }

                    var now = await GetCurrentAsync(token);
                    if (_discord.IsConnected && now == sent && DateTime.UtcNow - sentAt < Repeat)
                        continue;
                    // The time counts from the start of a game, not from the last change in its room.
                    if (now.Details != sent?.Details || now.Program != sent.Program)
                        since = DateTimeOffset.UtcNow;
                    if (!_discord.IsConnected)
                    {
                        if (!await _discord.ConnectAsync(DiscordApp.ApplicationId, token))
                            continue;
                        logger.LogInformation("Connected to Discord, invites: {Invites}", _discord.TakesInvites ? "yes" : "refused");
                    }

                    await _discord.SetActivityAsync(ToActivity(now, since), token);
                    sent = now;
                    sentAt = DateTime.UtcNow;
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    // Discord was closed or is busy. It is only for show, so try again later.
                    logger.LogDebug(ex, "Could not tell Discord what is being played");
                    _discord.Dispose();
                }
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) { }
    }

    private async Task<Shown> GetCurrentAsync(CancellationToken token)
    {
        var running = launch.GetRunningPackId();
        if (running == ModPackItem.OriginalId)
            return new(t("mod_packs.original.title"), "Dolphin");

        var packs = library.GetPacks();
        if (packs.FirstOrDefault(pack => pack.Id == running) is { } inDolphin)
            return await PlayingAsync(inDolphin, "Dolphin", token);
        if (packs.FirstOrDefault(pack => wiiCompiled.IsRunning(pack.Id)) is { } compiled)
            return await PlayingAsync(compiled, "WiiCompiled", token);
        return new(t("discord.in_launcher"), null);
    }

    private async Task<Shown> PlayingAsync(ModPack pack, string program, CancellationToken token)
    {
        if (pack.Id != Ugp)
            return new Shown(pack.Title, program);
        // The file of the mod writes it as one word.
        var shown = new Shown("Unhinged GP", program);
        var own = DiscordRoom.OwnProfiles(files, saves.GetSaveFilePaths(WfcServer.Ugp));
        if (own.Count == 0)
            return shown;

        // The server of the mod is asked about the player too: a room with one player alone is in no list of rooms.
        var presence = await server.CallApiAsync(api => api.GetPresenceAsync(string.Join(',', own.Take(64)))).WaitAsync(token);
        var groups = await server.CallApiAsync(api => api.GetGroupsAsync(IWiiLinkApi.MarioKartWii)).WaitAsync(token);
        if (presence.IsFailure || groups.IsFailure)
            return shown;
        var me = presence.Value.FirstOrDefault(player => player.Online);

        var group = groups.Value.FirstOrDefault(found => found.Players?.Values.Any(player => Owns(own, player.ProfileId)) == true);
        string id;
        bool isPublic;
        int size;
        uint? host;
        if (group?.Players is { } players)
        {
            id = group.Id;
            isPublic = group.Type == "anybody";
            size = SizeOf(group);
            host = uint.TryParse(players.GetValueOrDefault(group.Host ?? "")?.ProfileId, out var hostId) ? hostId : null;
        }
        else if (me is { Hosting: true })
            (id, isPublic, size, host) = ($"waiting-{me.Pid}", false, 1, me.Pid);
        else
            return shown with { Note = t(me == null ? "discord.offline" : "discord.online") };

        // Only a friend room can be entered from outside, and only while there is space in it.
        var secret = !isPublic && host is { } owner && size < OnlineRoom.MaxPlayers ? DiscordRoom.Secret(owner) : null;
        return shown with { Note = t(isPublic ? "discord.public_room" : "discord.private_room"), Party = new($"room-{id}", size, secret) };
    }

    // A console can bring two players.
    private static int SizeOf(WiiLinkGroup group) =>
        group.Players?.Values.Sum(player => int.TryParse(player.Count, out var count) && count > 0 ? count : 1) ?? 0;

    /// <summary>Why an invite can no longer be taken, or null. It stays in the chat after its room is gone.</summary>
    private async Task<string?> WhyNotAsync(uint host)
    {
        var asked = host.ToString(CultureInfo.InvariantCulture);
        var presence = await server.CallApiAsync(api => api.GetPresenceAsync(asked)).WaitAsync(_stop.Token);
        var groups = await server.CallApiAsync(api => api.GetGroupsAsync(IWiiLinkApi.MarioKartWii)).WaitAsync(_stop.Token);
        // Nothing is known, so let the game find out.
        if (presence.IsFailure || groups.IsFailure)
            return null;
        var room = groups.Value.FirstOrDefault(group => group.Players?.GetValueOrDefault(group.Host ?? "")?.ProfileId == asked);
        if (room != null)
            return room.Type == "anybody" ? t("discord.join_room_gone")
                : SizeOf(room) >= OnlineRoom.MaxPlayers ? t("discord.join_room_full")
                : null;
        // A host who is still alone is in no list of rooms.
        return presence.Value.Any(player => player.Pid == host && player.Online && player.Hosting) ? null : t("discord.join_room_gone");
    }

    private static bool Owns(IReadOnlySet<uint> own, string? profileId) => uint.TryParse(profileId, out var id) && own.Contains(id);

    private void Register()
    {
        try
        {
            DiscordInviteProtocol.Register(DiscordApp.ApplicationId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Invites then only work while the launcher is open.
            logger.LogWarning(ex, "Could not register the launcher for Discord invites");
        }
    }

    private static void ShowWindow()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
            return;
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private async Task JoinAsync(string secret)
    {
        try
        {
            logger.LogInformation("A Discord invite was accepted");
            if (DiscordRoom.HostOf(secret) is not { } host)
            {
                logger.LogWarning("The invite is not one of Unhinged GP");
                return;
            }
            // The player is in Discord, and whatever comes next has to be seen.
            ShowWindow();
            if (library.GetPacks().FirstOrDefault(pack => pack.Id == Ugp) is not { } pack)
            {
                ModPackMessages.ShowIfFailed(Fail(t("discord.join_needs_mod")));
                return;
            }
            if (await WhyNotAsync(host) is { } refusal)
            {
                logger.LogInformation("The invite cannot be taken: {Reason}", refusal);
                ModPackMessages.ShowIfFailed(Fail(refusal));
                return;
            }
            // Joining with an older version than the others have would not work.
            var updated = await native.UpdateAsync(pack);
            ModPackMessages.ShowIfFailed(updated);
            if (updated.IsFailure)
                return;
            var canEnter = launch.CanChooseRoom(updated.Value);
            logger.LogInformation("Starting Unhinged GP for the invite, entering the room: {Enter}", canEnter);
            var launched = await launch.LaunchAsync(updated.Value, canEnter ? host : null);
            ModPackMessages.ShowIfFailed(launched);
            // Until the mod can enter a room on its own, the game starts and the player goes there by hand.
            if (launched.IsSuccess && !canEnter)
                ModPackMessages.ShowIfFailed(Fail(t("discord.join_by_hand")));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not join from a Discord invite");
        }
    }

    private static Dictionary<string, object> ToActivity(Shown shown, DateTimeOffset since)
    {
        var playing = shown.Program != null;
        var activity = new Dictionary<string, object>
        {
            ["details"] = !playing ? shown.Details : shown.Note ?? t("discord.via_launcher"),
            ["state"] = shown.Program ?? t("discord.idle"),
            ["timestamps"] = new { start = since.ToUnixTimeSeconds() },
            ["assets"] = new { large_image = LogoUrl, large_text = "Bozo Wizard" },
        };
        // The title, in place of the name of the Discord application.
        if (playing)
            activity["name"] = shown.Details;
        if (shown.Party is { } party)
            activity["party"] = new { id = party.Id, size = new[] { party.Size, OnlineRoom.MaxPlayers } };
        // Discord takes invites or buttons, not both.
        if (shown.Party?.Secret is { } secret)
        {
            activity["secrets"] = new { join = secret };
            activity["instance"] = true;
        }
        else
            // Others see the button, not the player themselves.
            activity["buttons"] = new[] { new { label = t("discord.download"), url = DownloadUrl } };
        return activity;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _discord.Dispose();
    }
}
