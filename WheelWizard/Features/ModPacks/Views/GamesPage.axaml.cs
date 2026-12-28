using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using WheelWizard.DolphinInstaller;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Online;
using WheelWizard.Shared.Polling;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Navigation;

namespace WheelWizard.ModPacks.Views;

/// <summary>The games that are being played online with the installed mods.</summary>
public partial class GamesPage : UserControl, IFullBleedPage, IPollingListener
{
    private readonly IModPackLaunchService _launch;
    private readonly IDolphinOnDemand _dolphin;
    private readonly OnlineStatusService _status;
    private readonly IReadOnlyList<ModPack> _packs;
    private readonly HashSet<string> _expanded = [];
    private readonly DispatcherTimer _runningTimer;
    private ModPack? _selected;
    private bool _isStarting;

    public ObservableCollection<GameFilterItem> Filters { get; } = [];
    public ObservableCollection<GameItem> Games { get; } = [];
    public ObservableCollection<GameItem> FriendGames { get; } = [];

    public GamesPage(
        IModPackLibrary library,
        IModPackLaunchService launch,
        OnlineStatusService status,
        IDolphinOnDemand dolphin,
        ModPack? pack = null
    )
    {
        _dolphin = dolphin;
        _launch = launch;
        _status = status;
        // Only mods the launcher knows the server of.
        _packs = library.GetPacks().Where(installed => ModPackOnlineInfo.For(installed) != null).ToArray();
        _selected = pack;
        // Dolphin does not tell when it closes.
        _runningTimer = new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => UpdateCanStart());
        _runningTimer.Stop();
        InitializeComponent();
        DataContext = this;
        ShowFilter();
    }

    private bool CanStart => !_isStarting && _launch.GetRunningPackId() == null;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _runningTimer.Start();
        _status.Subscribe(this);
        if (_packs.Count > 0)
            _status.Start();
        ShowGames();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _runningTimer.Stop();
        _status.Unsubscribe(this);
        base.OnDetachedFromVisualTree(e);
    }

    public void OnUpdate(ObservablePollingService sender) => ShowGames();

    private void ShowFilter()
    {
        var all = new ModPackLook(t("mod_packs.games.all"), ViewUtils.Colors.Neutral50);
        var look = _selected == null ? all : ModPackLook.For(_selected);
        Stage.Background = look.Brush;
        ShortNameText.Text = _selected == null ? "" : look.ShortName;
        Filters.Clear();
        Filters.Add(new(null, all, _selected == null));
        foreach (var pack in _packs)
            Filters.Add(new(pack, ModPackLook.For(pack), pack.Id == _selected?.Id));
        ShowGames();
    }

    private void ShowGames()
    {
        var status = _status.Status;
        var hasRegion = _selected == null || ModPackOnlineInfo.For(_selected)?.Region != null;
        var onlyJoinable = JoinableSwitch.IsChecked == true;
        Fill(Games, status == null ? [] : GameFinder.Find(status, _packs, _selected, onlyJoinable));
        Fill(FriendGames, status == null ? [] : GameFinder.FindOtherFriends(status, _packs));

        NoteText.Text = Games.Any(game => game.HostId != null) ? t("mod_packs.games.join_note") : t("mod_packs.games.note");
        NoteText.IsVisible = Games.Count > 0;
        FriendsView.IsVisible = FriendGames.Count > 0;
        EmptyView.IsVisible = Games.Count == 0;
        (EmptyTitle.Text, EmptyText.Text) =
            _packs.Count == 0 ? (t("mod_packs.games.none"), t("mod_packs.games.no_mods"))
            : !_status.IsLoaded ? (t("mod_packs.online.loading"), "")
            : status == null ? (t("mod_packs.online.unavailable"), t("mod_packs.games.retry"))
            : !hasRegion ? (t("mod_packs.games.unknown"), t("mod_packs.online.no_region"))
            : onlyJoinable && GameFinder.Find(status, _packs, _selected, false).Count > 0
                ? (t("mod_packs.games.none_open"), t("mod_packs.games.none_open_text"))
            : (t("mod_packs.games.none"), t("mod_packs.games.none_text"));
        EmptyStartButton.IsVisible = StartablePack != null && _status.IsLoaded;
        if (StartablePack is { } pack)
            EmptyStartButton.Text = t("mod_packs.games.start", new { name = ModPackLook.For(pack).ShortName });
        UpdateCanStart();
    }

    /// <summary>The mod to start when there is no game to pick one from.</summary>
    private ModPack? StartablePack => _selected ?? (_packs.Count == 1 ? _packs[0] : null);

    private void Fill(ObservableCollection<GameItem> items, IReadOnlyList<FoundGame> games)
    {
        items.Clear();
        foreach (var game in games)
            items.Add(new(game, _expanded.Contains(game.Room.Id), CanStart, game.Pack != null && _launch.CanChooseRoom(game.Pack)));
    }

    private void UpdateCanStart()
    {
        var canStart = CanStart;
        EmptyStartButton.IsEnabled = canStart;
        foreach (var game in Games)
            game.CanStart = canStart;
        // Starting a game may have to get Dolphin first.
        InstallText.Text = _dolphin.Running is { } running ? $"{running.Message} {running.Percent}%" : null;
        InstallText.IsVisible = _dolphin.Running != null;
    }

    private void Filter_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: GameFilterItem { IsSelected: false } item })
            return;
        _selected = item.Pack;
        ShowFilter();
    }

    private void Joinable_Changed(object? sender, RoutedEventArgs e) => ShowGames();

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

    private async void EmptyStart_Click(object? sender, RoutedEventArgs e)
    {
        if (StartablePack is { } pack)
            await StartAsync(pack);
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
            ModPackMessages.ShowIfFailed(await _launch.LaunchAsync(pack, roomHostId));
        }
        finally
        {
            _isStarting = false;
            UpdateCanStart();
        }
    }
}
