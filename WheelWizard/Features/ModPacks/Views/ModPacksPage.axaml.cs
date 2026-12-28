using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using WheelWizard.DolphinInstaller;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Online;
using WheelWizard.Settings;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.Polling;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Navigation;

namespace WheelWizard.ModPacks.Views;

/// <summary>The first page: one mod at a time, ready to play.</summary>
public partial class ModPacksPage : UserControl, IFullBleedPage, IPollingListener
{
    private readonly IModPackLibrary _library;
    private readonly IModPackLaunchService _launch;
    private readonly IFilePickerService _filePicker;
    private readonly INavigationService _navigation;
    private readonly ISettingsManager _settings;
    private readonly OnlineStatusService _online;
    private readonly INativeModService _native;
    private readonly IWiiCompiledService _wiiCompiled;
    private readonly IWiiCompiledBuilder _builder;
    private readonly IDolphinOnDemand _dolphin;
    private readonly DispatcherTimer _runningTimer;
    private bool _isBusy;
    private bool _isShowingPlayer;
    private string? _startingId;
    private bool _wasInstalling;
    private NativeModRelease? _latest;

    // Looking at every file of the mod is too much to do every second.
    private bool _isBuildOutdated;
    private bool _wasBuilding;

    public ObservableCollection<ModPackItem> Packs { get; } = [];
    private ModPackItem? SelectedItem => Packs.FirstOrDefault(pack => pack.IsSelected);
    private ModPack? Selected => SelectedItem?.Pack;

    public ModPacksPage(
        IModPackLibrary library,
        IModPackLaunchService launch,
        IFilePickerService filePicker,
        INavigationService navigation,
        ISettingsManager settings,
        OnlineStatusService online,
        INativeModService native,
        IWiiCompiledService wiiCompiled,
        IWiiCompiledBuilder builder,
        IDolphinOnDemand dolphin
    )
    {
        _library = library;
        _launch = launch;
        _filePicker = filePicker;
        _navigation = navigation;
        _settings = settings;
        _online = online;
        _native = native;
        _wiiCompiled = wiiCompiled;
        _builder = builder;
        _dolphin = dolphin;
        // Dolphin does not tell when it closes.
        _runningTimer = new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick());
        _runningTimer.Stop();
        InitializeComponent();
        DataContext = this;
        AddHandler(DragDrop.DropEvent, OnDrop);
        Reload(settings.SELECTED_MOD_PACK.Get());
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _runningTimer.Start();
        _online.Subscribe(this);
        UpdateOnline();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _runningTimer.Stop();
        _online.Unsubscribe(this);
        base.OnDetachedFromVisualTree(e);
    }

    private void Reload(string? selectedId)
    {
        Packs.Clear();
        foreach (var item in ModPackItem.List(_library.GetPacks()))
            Packs.Add(item);
        Select(Packs.FirstOrDefault(item => item.Id == selectedId) ?? Packs[0]);
    }

    private void Select(ModPackItem selected)
    {
        foreach (var item in Packs)
            item.IsSelected = item == selected;
        Stage.Background = selected.Look.Brush;
        ShortNameText.Text = selected.Look.ShortName;
        DrawingImage.Source = selected.Look.Drawing;
        TitleText.Text = selected.Title;
        _latest = null;
        UpdatePlayer();
        if (selected.Native is { } native)
            _ = ShowLatestAsync(selected, native);
    }

    private bool IsWiiCompiled => SelectedItem?.Pack != null && _wiiCompiled.IsChosen;

    private void UpdatePlayer()
    {
        if (SelectedItem is not { } item)
            return;
        WiiCompiledChoice.IsEnabled = item.Pack != null && _wiiCompiled.IsAvailable;
        ToolTip.SetTip(WiiCompiledArea, _wiiCompiled.IsAvailable ? null : t("mod_packs.wiicompiled.unavailable"));
        _isShowingPlayer = true;
        WiiCompiledChoice.IsChecked = IsWiiCompiled;
        DolphinChoice.IsChecked = !IsWiiCompiled;
        _isShowingPlayer = false;

        // What MKW100 makes by itself has its options in the game. The button keeps its place, so the page does not move.
        var hasOptions = item.Pack != null && !(IsWiiCompiled && _wiiCompiled.IsMadeElsewhere(item.Id));
        OptionsButton.IsEnabled = hasOptions;
        OptionsButton.Opacity = hasOptions ? 1 : 0;
        _isBuildOutdated = false;
        if (IsWiiCompiled)
            _ = CheckBuildAsync(item.Pack!);
        UpdatePlayState();
        UpdateOnline();
    }

    private async Task CheckBuildAsync(ModPack pack)
    {
        // Mods can be large, and all of it is read.
        var isOutdated = await Task.Run(() => _builder.IsOutdated(pack));
        if (Selected != pack || !IsWiiCompiled)
            return;
        _isBuildOutdated = isOutdated;
        UpdatePlayState();
    }

    private void Player_Changed(object? sender, RoutedEventArgs e)
    {
        // Also changes when another mod is shown.
        var wiiCompiled = WiiCompiledChoice.IsChecked == true;
        if (_isShowingPlayer || wiiCompiled == IsWiiCompiled)
            return;
        _wiiCompiled.Choose(wiiCompiled);
        UpdatePlayer();
        // Choosing it is reason enough to get it ready.
        if (!wiiCompiled && _dolphin.IsMissing)
            _ = InstallDolphinAsync();
    }

    private async Task InstallDolphinAsync()
    {
        if (_dolphin.Running != null)
            return;
        try
        {
            var installing = _dolphin.InstallAsync();
            UpdatePlayState();
            var installed = await installing;
            ModPackMessages.ShowIfFailed(installed);
            if (installed.IsSuccess)
                ViewUtils.GetLayout().UpdateCurrentProfile();
        }
        catch (OperationCanceledException)
        {
            // Cancelled here, so there is nothing to explain.
        }
        finally
        {
            UpdatePlayState();
        }
    }

    private async Task BuildAsync(ModPack pack)
    {
        try
        {
            var building = _builder.BuildAsync(pack);
            UpdatePlayState();
            ModPackMessages.ShowIfFailed(await building);
        }
        catch (OperationCanceledException)
        {
            // Cancelled here, so there is nothing to explain.
        }
        UpdatePlayer();
    }

    /// <summary>For who made the program before, without the launcher.</summary>
    private async void PickGame_Click(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } pack)
            return;
        var name = _wiiCompiled.GetFileName(pack.Id);
        var file = await _filePicker.OpenSingleFileAsync(
            t("mod_packs.wiicompiled.pick", new { file = name }),
            [new FilePickerFileType(name) { Patterns = [name] }]
        );
        if (file != null)
            ModPackMessages.ShowIfFailed(_wiiCompiled.SetGame(pack.Id, file));
        UpdatePlayer();
    }

    private async Task ShowLatestAsync(ModPackItem item, NativeMod native)
    {
        // Without an answer the mod can still be played, and installing it tells what is wrong.
        var latest = await _native.GetLatestAsync(native);
        if (latest.IsFailure || SelectedItem != item)
            return;
        _latest = latest.Value;
        UpdatePlayState();
    }

    private void Tick()
    {
        // An install may have been started by an earlier visit to this page.
        var isInstalling = _native.Running != null;
        if (_wasInstalling && !isInstalling && !_isBusy)
            Reload(SelectedItem?.Id);
        _wasInstalling = isInstalling;
        var isBuilding = _builder.Running != null;
        if (_wasBuilding && !isBuilding)
            UpdatePlayer();
        _wasBuilding = isBuilding;
        UpdatePlayState();
    }

    public void OnUpdate(ObservablePollingService sender) => UpdateOnline();

    private void UpdateOnline()
    {
        var info = Selected is { } pack ? ModPackOnlineInfo.For(pack) : null;
        if (info != null)
            _online.Start();
        OnlineButton.IsVisible = info != null && _online.IsLoaded && !IsWiiCompiled;
        if (info != null)
            // The space keeps the slanted last letter inside the text bounds, which cut it off otherwise.
            OnlineButton.Text = ModPackOnlineText.Summarize(_online.Status, info) + "\u00A0";
    }

    private void Online_Click(object? sender, RoutedEventArgs e)
    {
        if (Selected is { } pack)
            _navigation.NavigateTo<GamesPage>(pack);
    }

    private void UpdatePlayState()
    {
        if (SelectedItem is not { } item)
            return;
        var install = _native.Running;
        var build = _builder.Running is { } running && running.ModId == item.Id && IsWiiCompiled ? running : null;
        var dolphin = item.Pack != null && !IsWiiCompiled ? _dolphin.Running : null;
        var state =
            item.Id == install?.ModId || build != null || dolphin != null ? PlayState.Installing
            : item.Pack == null ? PlayState.Installable
            : item.Id == _startingId ? PlayState.Starting
            : item.Id == _launch.GetRunningPackId() || _wiiCompiled.IsRunning(item.Id) ? PlayState.Running
            : IsWiiCompiled && _wiiCompiled.FindGame(item.Id) == null ? PlayState.Compilable
            : PlayState.Ready;
        PlayButton.Percentage = build?.Percentage ?? dolphin?.Percent ?? install?.Percentage;
        PlayButton.State = state;
        PlayerText.Text =
            build != null ? DescribeBuild(build.Phase)
            : dolphin != null ? dolphin.Message
            : state == PlayState.Compilable ? DescribeCompilable(item)
            : IsWiiCompiled ? t(item.Native?.NeedsRoom == true ? "mod_packs.wiicompiled.note_needs_room" : "mod_packs.wiicompiled.note")
            : item.Pack != null && _dolphin.IsMissing ? t("mod_packs.dolphin_first")
            : null;
        PlayerText.IsVisible = PlayerText.Text != null;
        PickGameButton.IsVisible = state == PlayState.Compilable && _wiiCompiled.IsMadeElsewhere(item.Id);
        RebuildButton.IsVisible = state == PlayState.Ready && IsWiiCompiled && _isBuildOutdated && _builder.Running == null;

        CancelButton.IsVisible = state == PlayState.Installing && PlayButton.Percentage != null;
        SizeText.IsVisible = state == PlayState.Installable && _latest != null;
        // Only one mod is installed at a time, and not the one in use.
        UpdateButton.IsVisible =
            state == PlayState.Ready
            && install == null
            && !IsWiiCompiled
            && _latest != null
            && item.Pack != null
            && _native.IsOutdated(item.Pack, _latest);
        if (_latest != null)
        {
            SizeText.Text = t("mod_packs.native.size", new { size = Math.Max(1, _latest.Size / 1_000_000) });
            UpdateButton.Text = t("mod_packs.native.update", new { version = _latest.Version }) + "\u00A0";
        }
    }

    private static string DescribeBuild(WiiCompiledPhase phase) =>
        phase switch
        {
            WiiCompiledPhase.Downloading => t("mod_packs.wiicompiled.downloading"),
            WiiCompiledPhase.Preparing => t("mod_packs.wiicompiled.preparing"),
            _ => t("mod_packs.wiicompiled.compiling"),
        };

    private string DescribeCompilable(ModPackItem item)
    {
        var download = _builder.GetDownloadSize();
        if (item.Native?.NeedsRoom == true)
            return t("mod_packs.wiicompiled.note_needs_room");
        return download == 0
            ? t("mod_packs.wiicompiled.build_again_note")
            : t(
                "mod_packs.wiicompiled.build_note",
                new { download = download / 1_000_000, space = WiiCompiledBuilder.NeededSpace / 1_000_000_000 }
            );
    }

    private void Pack_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: ModPackItem { IsSelected: false } item })
            return;
        Select(item);
        _settings.SELECTED_MOD_PACK.Set(item.Id);
        // Its licenses are other ones.
        ViewUtils.GetLayout().UpdateCurrentProfile();
    }

    private void Options_Click(object? sender, RoutedEventArgs e)
    {
        if (Selected is { } pack)
            _navigation.NavigateTo<ModPackOptionsPage>(pack);
    }

    private async void Play_Click(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } pack)
        {
            await InstallAsync();
            return;
        }
        if (IsWiiCompiled)
        {
            // Not while it is being made: that takes long, and the page can be used meanwhile.
            if (PlayButton.State == PlayState.Compilable)
                await BuildAsync(pack);
            else
                ModPackMessages.ShowIfFailed(_wiiCompiled.Launch(pack.Id));
            UpdatePlayState();
            return;
        }
        await RunAsync(async () =>
        {
            _startingId = pack.Id;
            UpdatePlayState();
            try
            {
                ModPackMessages.ShowIfFailed(await _launch.LaunchAsync(pack));
            }
            finally
            {
                _startingId = null;
                UpdatePlayState();
            }
        });
    }

    private async void Update_Click(object? sender, RoutedEventArgs e) => await InstallAsync();

    private async void Rebuild_Click(object? sender, RoutedEventArgs e)
    {
        if (Selected is { } pack)
            await BuildAsync(pack);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        // Cancels what the button shows.
        if (SelectedItem?.Id == _native.Running?.ModId)
            _native.Cancel();
        else if (IsWiiCompiled)
            _builder.Cancel();
        else
            _dolphin.Cancel();
    }

    private async Task InstallAsync()
    {
        if (SelectedItem is not { Native: { } native })
            return;
        try
        {
            var installing = _native.InstallAsync(native);
            UpdatePlayState();
            ModPackMessages.ShowIfFailed(await installing);
        }
        catch (OperationCanceledException)
        {
            // Cancelled here, so there is nothing to explain.
        }
        // Another mod may be in front by now; it stays there.
        Reload(SelectedItem?.Id);
    }

    private async void AddArchive_Click(object? sender, RoutedEventArgs e)
    {
        var filter = new FilePickerFileType(t("mod_packs.title")) { Patterns = ["*.zip", "*.7z", "*.rar"] };
        if (await _filePicker.OpenSingleFileAsync(t("mod_packs.from_archive"), [filter]) is { } file)
            await ImportAsync([file]);
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await _filePicker.SelectFolderAsync(t("mod_packs.from_folder"));
        await ImportAsync(folders.Select(folder => folder?.TryGetLocalPath()).OfType<string>());
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray() ?? [];
        await ImportAsync(files);
    }

    private Task ImportAsync(IEnumerable<string> sources) =>
        RunAsync(async () =>
        {
            IsEnabled = false;
            InstallingText.IsVisible = true;
            try
            {
                foreach (var source in sources)
                {
                    var result = await _library.ImportAsync(source);
                    if (result.IsSuccess)
                    {
                        Reload(result.Value.Id);
                        _settings.SELECTED_MOD_PACK.Set(result.Value.Id);
                    }
                    else
                        ModPackMessages.ShowIfFailed(result);
                }
            }
            finally
            {
                InstallingText.IsVisible = false;
                IsEnabled = true;
            }
        });

    private async Task RunAsync(Func<Task> action)
    {
        if (_isBusy)
            return;
        _isBusy = true;
        try
        {
            await action();
        }
        finally
        {
            _isBusy = false;
        }
    }
}

internal static class ModPackMessages
{
    public static void ShowIfFailed(OperationResult result)
    {
        if (result.IsFailure)
            new MessageBoxWindow()
                .SetMessageType(MessageBoxWindow.MessageType.Error)
                .SetTitleText(t("mod_packs.failed"))
                .SetInfoText(result.Error.Message)
                .Show();
    }
}
