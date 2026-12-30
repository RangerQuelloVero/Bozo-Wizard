using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Friends;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Online;
using WheelWizard.Shared.Polling;
using WheelWizard.Views.Dialogs;
using WheelWizard.WiiManagement.FriendCodes;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks.Views;

/// <summary>One list of friends for every mod, with where they are now.</summary>
public partial class FriendsPage : UserControl, IPollingListener
{
    private readonly IFriendList _friends;
    private readonly ISaveFriendWriter _saves;
    private readonly IModPackLaunchService _launch;
    private readonly INativeModService _native;
    private readonly OnlineStatusService _status;
    private readonly IReadOnlyList<ModPack> _packs;
    private readonly IReadOnlyDictionary<string, string> _titles;
    private readonly DispatcherTimer _runningTimer;
    private bool _isStarting;

    public ObservableCollection<FriendItem> Friends { get; } = [];

    public FriendsPage(
        IFriendList friends,
        ISaveFriendWriter saves,
        IModPackLibrary library,
        IModPackLaunchService launch,
        INativeModService native,
        OnlineStatusService status
    )
    {
        _friends = friends;
        _saves = saves;
        _launch = launch;
        _native = native;
        _status = status;
        _titles = library
            .GetPacks()
            .ToDictionary(installed => installed.Id, installed => installed.Title, StringComparer.OrdinalIgnoreCase);
        _packs = library.GetPacks().Where(installed => ModPackOnlineInfo.For(installed) != null).ToArray();
        // Dolphin does not tell when it closes.
        _runningTimer = new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => UpdateCanStart());
        _runningTimer.Stop();
        InitializeComponent();
        ServerDropdown.Items.Add("WiiLink");
        ServerDropdown.Items.Add("HNS+");
        ServerDropdown.Items.Add("Retro Rewind");
        ServerDropdown.Items.Add("UGP Connection");
        ServerDropdown.SelectedIndex = 0;
        DataContext = this;
    }

    private bool CanStart => !_isStarting && _launch.GetRunningPackId() == null;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _runningTimer.Start();
        _status.Subscribe(this);
        _status.Start();
        ShowFriends();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _runningTimer.Stop();
        _status.Unsubscribe(this);
        base.OnDetachedFromVisualTree(e);
    }

    public void OnUpdate(ObservablePollingService sender) => ShowFriends();

    private void ShowFriends()
    {
        var status = _status.Status;
        var games = status == null ? [] : GameFinder.Find(status, _packs, null, false);
        var items = _friends
            .GetFriends()
            .Select(friend =>
            {
                var room = status?.Rooms.FirstOrDefault(room => room.Players.Any(player => friend.Is(player.ProfileId, room.Server)));
                // A friend room can be listed under several mods. Then it is of the one that can enter it, if only one can:
                // entering with the wrong mod is worse than no button.
                var listed = games.Where(found => found.Room.Id == room?.Id).ToArray();
                var enterable = listed.Where(found => found.Pack is { } pack && _launch.CanChooseRoom(pack)).ToArray();
                var placed =
                    listed.Length == 1 ? listed[0]
                    : enterable.Length == 1 ? enterable[0]
                    : null;
                var game =
                    room == null
                        ? null
                        : new GameItem(
                            placed ?? new FoundGame(null, room),
                            false,
                            CanStart,
                            placed?.Pack is { } pack && _launch.CanChooseRoom(pack)
                        );
                var unknown =
                    !_status.IsLoaded ? t("mod_packs.online.loading")
                    : status == null ? t("mod_packs.online.unavailable")
                    : null;
                var mods = (friend.Mods ?? []).Select(id => ModBadge.For(id, _titles.GetValueOrDefault(id, id))).ToArray();
                // As they are in their room now, or else as a game saw them last.
                var player = room?.Players.FirstOrDefault(player => friend.Is(player.ProfileId, room.Server));
                var mii = GamePlayerItem.ReadMii(player?.MiiData) ?? GamePlayerItem.ReadMii(friend.MiiData);
                var server = room?.Server switch
                {
                    WfcServer.Bozo => "HNS Plus",
                    WfcServer.Ugp => "UGP Connection",
                    WfcServer.RetroWfc => "Retro Rewind",
                    WfcServer.WiiLink => "WiiLink",
                    _ => null,
                };
                var isOnline = status?.UgpFriendsOnline?.Any(id => friend.Is(id, WfcServer.Ugp)) == true;
                return new FriendItem(friend, game, unknown, CanStart, mods, mii, server, isOnline);
            })
            // Whoever is playing comes first.
            .OrderByDescending(item => item.IsPlaying)
            .ThenByDescending(item => item.IsOnline)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        Friends.Clear();
        foreach (var item in items)
            Friends.Add(item);
        EmptyText.IsVisible = items.Length == 0;
    }

    private void UpdateCanStart()
    {
        var canStart = CanStart;
        foreach (var item in Friends)
            item.CanStart = canStart;
    }

    private void Add_Click(object? sender, RoutedEventArgs e)
    {
        var result = _friends.Add(NameField.Text ?? "", CodeField.Text ?? "");
        DoneText.IsVisible = false;
        ShowError(result.IsFailure ? result.Error.Message : null);
        if (result.IsFailure)
            return;

        // In the game too, so the code need not be typed there. The launcher keeps the friend if that does not work.
        // The list is in the order of the servers.
        var server = (WfcServer)ServerDropdown.SelectedIndex;
        // Retro Rewind keeps its friends in a file of its own, which the launcher does not write.
        if (server == WfcServer.RetroWfc)
        {
            DoneText.Text = t("friends.added_launcher_only");
            DoneText.IsVisible = true;
            NameField.Text = "";
            CodeField.Text = "";
            ShowFriends();
            return;
        }
        var added = _saves.Add(CodeField.Text ?? "", server);
        if (added.IsFailure)
        {
            ShowError(t("friends.game_failed", new { error = added.Error.Message }));
            ShowFriends();
            return;
        }
        DoneText.Text = t("friends.game_added");
        DoneText.IsVisible = true;
        NameField.Text = "";
        CodeField.Text = "";
        ShowFriends();
    }

    private async void Remove_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: FriendItem item })
            return;
        var confirmed = await new YesNoWindow()
            .SetMainText(t("friends.remove"))
            .SetExtraText(t("friends.remove_question", new { name = item.Name }))
            .AwaitAnswer();
        if (!confirmed)
            return;
        var removed = _saves.Remove(item.Friend.ProfileIds);
        ModPackMessages.ShowIfFailed(removed);
        // While the game is open it stays in both places, to be removed later.
        if (removed.IsSuccess)
            ModPackMessages.ShowIfFailed(_friends.Remove(item.Friend));
        ShowFriends();
    }

    private void ShowError(string? message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = message != null;
    }

    private async void Start_Click(object? sender, RoutedEventArgs e)
    {
        // Launching closes a Dolphin that is already open, which may be in a race.
        if (sender is not Control { DataContext: FriendItem { Game.Pack: { } pack } item } || !CanStart)
            return;
        _isStarting = true;
        UpdateCanStart();
        try
        {
            // Joining with an older version than the others have would not work.
            var updated = await _native.UpdateAsync(pack);
            ModPackMessages.ShowIfFailed(updated);
            if (updated.IsSuccess)
                ModPackMessages.ShowIfFailed(await _launch.LaunchAsync(updated.Value, item.Game.HostId));
        }
        catch (OperationCanceledException)
        {
            // Cancelled on the page of the mod, so there is nothing to explain.
        }
        finally
        {
            _isStarting = false;
            UpdateCanStart();
        }
    }
}
