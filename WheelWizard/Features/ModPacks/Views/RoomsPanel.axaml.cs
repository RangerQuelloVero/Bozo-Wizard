using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using WheelWizard.DolphinInstaller;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Friends;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Online;
using WheelWizard.Shared.Polling;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks.Views;

/// <summary>A friend whose room can be entered by name.</summary>
public sealed record JoinFriendItem(string Name, uint ProfileId);

/// <summary>The rooms of the mod in front, with who is in them. It sits on the first page.</summary>
public partial class RoomsPanel : UserControl, IPollingListener
{
    private readonly IModPackLibrary _library;
    private readonly IModPackLaunchService _launch;
    private readonly INativeModService _native;
    private readonly IDolphinOnDemand _dolphin;
    private readonly OnlineStatusService _status;
    private IReadOnlyList<ModPack> _packs = [];
    private readonly HashSet<string> _expanded = [];
    private readonly DispatcherTimer _runningTimer;
    private ModPack? _selected;
    private bool _isShown;
    private bool _isOffline;
    private bool _isStarting;

    public ObservableCollection<GameItem> Games { get; } = [];
    public ObservableCollection<GameItem> FriendGames { get; } = [];

    private readonly IFriendList _friends;
    private readonly IFriendJoin _friendJoin;

    public static readonly DirectProperty<RoomsPanel, bool> CanJoinNowProperty = AvaloniaProperty.RegisterDirect<RoomsPanel, bool>(
        nameof(CanJoinNow),
        panel => panel.CanJoinNow
    );

    private bool _canJoinNow;

    public bool CanJoinNow
    {
        get => _canJoinNow;
        private set => SetAndRaise(CanJoinNowProperty, ref _canJoinNow, value);
    }

    public ObservableCollection<JoinFriendItem> JoinableFriends { get; } = [];

    public RoomsPanel(
        IModPackLibrary library,
        IModPackLaunchService launch,
        INativeModService native,
        OnlineStatusService status,
        IDolphinOnDemand dolphin,
        IFriendList friends,
        IFriendJoin friendJoin
    )
    {
        _friends = friends;
        _friendJoin = friendJoin;
        _library = library;
        _dolphin = dolphin;
        _launch = launch;
        _native = native;
        _status = status;
        // Dolphin does not tell when it closes.
        _runningTimer = new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => UpdateCanStart());
        _runningTimer.Stop();
        InitializeComponent();
        DataContext = this;
        IsVisible = false;
    }

    /// <summary>How tall the list of rooms may be, before it scrolls.</summary>
    public double ListHeight
    {
        set => RoomsView.MaxHeight = value;
    }

    /// <summary>Whether there are rooms to make space for.</summary>
    public event Action<bool>? RoomsShown;

    /// <summary>Shows the rooms of that mod, or nothing for one that is not played online.</summary>
    /// <param name="isOffline">What it would be played with cannot reach them, so they are only to look at.</param>
    public void Show(ModPack? pack, bool isOffline)
    {
        _isOffline = isOffline;
        _selected = pack != null && ModPackOnlineInfo.For(pack) != null ? pack : null;
        _isShown = _selected != null;
        // Only mods the launcher knows the server of.
        _packs = _library.GetPacks().Where(installed => ModPackOnlineInfo.For(installed) != null).ToArray();
        if (_isShown)
            _status.Start();
        ShowGames();
    }

    private bool CanStart => !_isStarting && _launch.GetRunningPackId() == null;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _runningTimer.Start();
        _status.Subscribe(this);
        ShowGames();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _runningTimer.Stop();
        _status.Unsubscribe(this);
        base.OnDetachedFromVisualTree(e);
    }

    public void OnUpdate(ObservablePollingService sender) => ShowGames();

    private void ShowGames()
    {
        var status = _status.Status;
        IsVisible = _isShown && _status.IsLoaded;
        Fill(Games, status == null || _selected == null ? [] : GameFinder.Find(status, _packs, _selected, false));
        Fill(FriendGames, status == null || _selected == null ? [] : GameFinder.FindOtherFriends(status, _packs));

        SummaryText.Text =
            _selected != null && ModPackOnlineInfo.For(_selected) is { } info ? ModPackOnlineText.Summarize(status, info) : "";
        ShowJoinableFriends();
        var joinsFriends = _selected != null && _friendJoin.IsSupported(_selected);
        NoteText.Text =
            _isOffline && (Games.Count > 0 || FriendGames.Count > 0) ? t("mod_packs.games.wiicompiled_note")
            // Said once: under the friends' names, or here when they all have a button on their room.
            : joinsFriends ? (!JoinView.IsVisible && Games.Any(game => game.HostId != null) ? t("mod_packs.games.join_friend_note") : null)
            : Games.Any(game => game.HostId != null) ? t("mod_packs.games.join_note")
            : Games.Any(game => game.IsPrivate) ? t("mod_packs.games.private_note")
            : null;
        NoteText.IsVisible = NoteText.Text != null;
        FriendsView.IsVisible = FriendGames.Count > 0;
        RoomsView.IsVisible = Games.Count > 0 || FriendGames.Count > 0;
        UpdateCanStart();
        RoomsShown?.Invoke(IsVisible && (RoomsView.IsVisible || JoinView.IsVisible));
    }

    private void Fill(ObservableCollection<GameItem> items, IReadOnlyList<FoundGame> games)
    {
        items.Clear();
        foreach (var game in games)
            items.Add(
                new(game, _expanded.Contains(game.Room.Id), CanStart, !_isOffline && game.Pack != null && _launch.CanChooseRoom(game.Pack))
            );
    }

    private void ShowJoinableFriends()
    {
        JoinableFriends.Clear();
        if (_selected != null && !_isOffline && _friendJoin.IsSupported(_selected))
        {
            // Those with a button on their room already are left out.
            var listed = Games.Select(game => game.HostId).ToHashSet();
            foreach (var friend in _friends.GetFriends())
            {
                // One added in the game of another server has no room here.
                if (friend.Servers is { } servers && !servers.Contains(ModPackOnlineInfo.For(_selected)!.Server))
                    continue;
                // With more codes, the last added.
                if (friend.ProfileIds.Count > 0 && !friend.ProfileIds.Any(id => listed.Contains(id)))
                    JoinableFriends.Add(new(friend.Name, friend.ProfileIds[^1]));
            }
        }
        JoinView.IsVisible = JoinableFriends.Count > 0;
    }

    private async void Join_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: JoinFriendItem friend } && _selected is { } pack)
            await StartAsync(pack, friend.ProfileId);
    }

    private void UpdateCanStart()
    {
        var canStart = CanStart;
        CanJoinNow = canStart;
        foreach (var game in Games.Concat(FriendGames))
            game.CanStart = canStart;
        // Starting a game may have to get Dolphin first.
        InstallText.Text = _dolphin.Running is { } running ? $"{running.Message} {running.Percent}%" : null;
        InstallText.IsVisible = _dolphin.Running != null;
    }

    private void Players_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: GameItem game })
            return;
        game.IsExpanded = !game.IsExpanded;
        if (game.IsExpanded)
            _expanded.Add(game.Id);
        else
            _expanded.Remove(game.Id);
    }

    private async void Start_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: GameItem { Pack: { } pack } game })
            await StartAsync(pack, game.HostId);
    }

    private async Task StartAsync(ModPack pack, uint? roomHostId = null)
    {
        // Launching closes a Dolphin that is already open, which may be in a race.
        if (!CanStart)
            return;
        _isStarting = true;
        UpdateCanStart();
        try
        {
            // Joining with an older version than the others have would not work.
            var updated = await _native.UpdateAsync(pack);
            ModPackMessages.ShowIfFailed(updated);
            if (updated.IsSuccess)
                ModPackMessages.ShowIfFailed(await _launch.LaunchAsync(updated.Value, roomHostId));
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
