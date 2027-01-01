using System.Collections.ObjectModel;
using System.IO.Abstractions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using WheelWizard.DolphinInstaller;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.Settings;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Navigation;

namespace WheelWizard.ModPacks.Views;

/// <summary>The first page: one mod at a time, ready to play.</summary>
public partial class ModPacksPage : UserControl, IFullBleedPage
{
    private readonly IModPackLibrary _library;
    private readonly IModPackLaunchService _launch;
    private readonly IFilePickerService _filePicker;
    private readonly INavigationService _navigation;
    private readonly ISettingsManager _settings;
    private readonly RoomsPanel _rooms;
    private readonly INativeModService _native;
    private readonly IWiiCompiledService _wiiCompiled;
    private readonly IWiiCompiledBuilder _builder;
    private readonly IDolphinOnDemand _dolphin;
    private readonly IFileSystem _files;
    private readonly DispatcherTimer _runningTimer;
    private bool _isBusy;
    private bool _isShowingPlayer;
    private string? _startingId;
    private bool _wasInstalling;
    private NativeModRelease? _latest;
    private IReadOnlyList<NativeModRelease> _versions = [];

    // Looking at every file of the mod is too much to do every second.
    private bool _isBuildOutdated;
    private bool _wasBuilding;
    private bool _isUpdating;
    private readonly ILicenseSync _licenses;
    private readonly IQuickOnline _quickOnline;

    public ObservableCollection<ModPackItem> Packs { get; } = [];
    private ModPackItem? SelectedItem => Packs.FirstOrDefault(pack => pack.IsSelected);
    private ModPack? Selected => SelectedItem?.Pack;

    public ModPacksPage(
        IModPackLibrary library,
        IModPackLaunchService launch,
        IFilePickerService filePicker,
        INavigationService navigation,
        ISettingsManager settings,
        IPageFactory pages,
        INativeModService native,
        IWiiCompiledService wiiCompiled,
        IWiiCompiledBuilder builder,
        IDolphinOnDemand dolphin,
        IFileSystem files,
        ILicenseSync licenses,
        IQuickOnline quickOnline
    )
    {
        _quickOnline = quickOnline;
        _licenses = licenses;
        _files = files;
        _library = library;
        _launch = launch;
        _filePicker = filePicker;
        _navigation = navigation;
        _settings = settings;
        _native = native;
        _wiiCompiled = wiiCompiled;
        _builder = builder;
        _dolphin = dolphin;
        // Dolphin does not tell when it closes.
        _runningTimer = new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick());
        _runningTimer.Stop();
        InitializeComponent();
        Stage.SizeChanged += (_, _) => PlaceBanner();
        SizeChanged += (_, _) => SizeRooms();
        DataContext = this;
        _rooms = pages.Create<RoomsPanel>();
        RoomsHost.Content = _rooms;
        _rooms.RoomsShown += MakeRoom;
        AddHandler(DragDrop.DropEvent, OnDrop);
        Reload(settings.SELECTED_MOD_PACK.Get());
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _runningTimer.Start();
        UpdateRooms();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _runningTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void Reload(string? selectedId)
    {
        Packs.Clear();
        foreach (var item in ModPackItem.List(_library.GetPacks()).Append(ModPackItem.Original()))
            Packs.Add(item);
        Select(Packs.FirstOrDefault(item => item.Id == selectedId) ?? Packs[0]);
    }

    private void Select(ModPackItem selected)
    {
        foreach (var item in Packs)
            item.IsSelected = item == selected;
        Stage.Background = selected.Look.Banner == null ? selected.Look.Brush : selected.Look.BannerBrush;
        ShortNameText.Text = selected.Look.ShortName;
        var banner = selected.Look.Banner;
        BannerImage.Source = banner;
        BannerImage.IsVisible = BannerShade.IsVisible = banner != null;
        if (banner == null)
            TitleText.ClearValue(TextBlock.FontWeightProperty);
        else
            TitleText.FontWeight = FontWeight.Bold;
        PlaceBanner();
        ShortNameViewbox.IsVisible = banner == null;
        SizeRooms();
        DrawingImage.Source = banner == null ? selected.Look.Drawing : null;
        TitleText.Text = selected.Title;
        ShowAbout(selected);
        _latest = null;
        _versions = [];
        VersionButton.IsVisible = false;
        VersionNote.IsVisible = false;
        UpdatePlayer();
        if (selected.Native is { CanChooseVersion: true } choosable)
            _ = ShowVersionsAsync(selected, choosable);
        if (selected.Native is { } native)
            _ = ShowLatestAsync(selected, native);
    }

    private void ShowAbout(ModPackItem item)
    {
        var about = ModPackAbout.For(_files, item);
        AboutRow.IsVisible = about != null;
        CreditText.Text =
            about?.Authors is not { } authors ? null
            : about.IsFullCredit ? authors
            : t("mod_packs.about.by", new { authors });
        DescriptionText.Text = about?.Description;
        DescriptionText.IsVisible = about?.Description != null;
        LinksPanel.Children.Clear();
        foreach (var link in about?.Links ?? [])
        {
            var button = new ActionButton
            {
                Text = link.Title,
                IconData = (Geometry?)Application.Current!.FindResource("ExternalLink"),
                Variant = ActionButtonVariant.Label,
                Margin = new(0, 0, 16, 4),
            };
            ToolTip.SetTip(button, link.Url);
            button.Click += (_, _) => ViewUtils.OpenLink(link.Url);
            LinksPanel.Children.Add(button);
        }
    }

    /// <summary>Its installed release has no code for a PC.</summary>
    private bool IsDolphinOnly =>
        SelectedItem is { Native.PcCodePath: { } code, Pack: { } pack } && !File.Exists(Path.Combine(pack.RootFolderPath, code));

    private bool IsWiiCompiled => SelectedItem?.Pack != null && !IsDolphinOnly && _wiiCompiled.IsChosen;

    private void UpdatePlayer()
    {
        if (SelectedItem is not { } item)
            return;
        WiiCompiledChoice.IsEnabled = item.Pack != null && !IsDolphinOnly && _wiiCompiled.IsAvailable;
        ToolTip.SetTip(
            WiiCompiledArea,
            IsDolphinOnly ? t("mod_packs.wiicompiled.dolphin_only")
                : _wiiCompiled.IsAvailable ? null
                : t("mod_packs.wiicompiled.unavailable")
        );
        _isShowingPlayer = true;
        WiiCompiledChoice.IsChecked = IsWiiCompiled;
        DolphinChoice.IsChecked = !IsWiiCompiled;
        _isShowingPlayer = false;

        // What MKW100 makes by itself has its options in the game. The button keeps its place, so the page does not move.
        var hasOptions =
            item.Pack != null && !(IsWiiCompiled && (_wiiCompiled.IsMadeElsewhere(item.Id) || WiiCompiledGame.For(item.Id).IsMadeByOthers));
        OptionsButton.IsEnabled = hasOptions;
        OptionsButton.Opacity = hasOptions ? 1 : 0;
        // Also without options on this page: the program is given the folder. Only the official one has no way to take it.
        MyStuffButton.IsVisible = item.Pack?.Document.MyStuff.Count > 0 && !(IsWiiCompiled && WiiCompiledGame.For(item.Id).IsOfficial);
        _isBuildOutdated = false;
        if (IsWiiCompiled)
            _ = CheckBuildAsync(item.Pack!);
        UpdatePlayState();
        UpdateRooms();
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

    private async Task ShowVersionsAsync(ModPackItem item, NativeMod native)
    {
        var found = await _native.GetVersionsAsync(native);
        if (found.IsFailure || found.Value.Count == 0 || SelectedItem != item)
            return;
        _versions = found.Value;
        ShowVersionMenu(item, native);
        VersionButton.IsVisible = true;
        ShowVersionNote(native);
    }

    private void ShowVersionMenu(ModPackItem item, NativeMod native)
    {
        var newest = _versions.FirstOrDefault(release => !release.IsPreview);
        var wanted = _native.GetChosen(native.Id) ?? newest;
        var installed = item.Pack == null ? null : _native.GetInstalledVersion(item.Pack);
        string Name(NativeModRelease release) =>
            release.IsPreview ? t("mod_packs.versions.preview", new { version = release.Version })
            : release == newest ? t("mod_packs.versions.newest", new { version = release.Version })
            : release.Version;

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        if (this.FindResource("SplitButtonMenu") is ControlTheme theme)
            menu.FlyoutPresenterTheme = theme;
        foreach (var release in _versions)
        {
            var entry = new SplitButtonItem
            {
                Header = release.Version == installed ? t("mod_packs.versions.installed", new { version = Name(release) }) : Name(release),
            };
            entry.Click += async (_, _) => await ChooseVersionAsync(item, native, release);
            menu.Items.Add(entry);
        }
        VersionButton.Flyout = menu;

        if (wanted != null)
            VersionButton.Content =
                t(
                    wanted.Version == installed ? "mod_packs.versions.installed" : "mod_packs.versions.to_install",
                    new { version = Name(wanted) }
                ) + "  ▾";
    }

    // Online is meant for the newest release and for the newest beta, when that came out later.
    private void ShowVersionNote(NativeMod native)
    {
        var chosen = _native.GetChosen(native.Id);
        VersionNote.IsVisible = chosen != null && _versions.Count > 0;
        if (VersionNote.IsVisible)
            VersionNote.Text = NewerThan(chosen!) is { } newer
                ? t("mod_packs.versions.online", new { version = newer.Version })
                : t("mod_packs.versions.online_beta");
    }

    /// <summary>What to have instead of this release to play online, or null when it is fine.</summary>
    private NativeModRelease? NewerThan(NativeModRelease release)
    {
        // The list has the newest first.
        var newest = _versions.FirstOrDefault(other => release.IsPreview || !other.IsPreview);
        return newest?.Tag == release.Tag ? null : newest;
    }

    private async Task ChooseVersionAsync(ModPackItem item, NativeMod native, NativeModRelease picked)
    {
        // The menu of a mod that is no longer shown.
        if (SelectedItem != item)
            return;
        var newest = _versions.FirstOrDefault(release => !release.IsPreview);
        var result = TryCatch(() => _native.Choose(native.Id, picked == newest ? null : picked));
        ModPackMessages.ShowIfFailed(result);
        if (result.IsFailure)
            return;
        Serilog.Log.Information("Chose version {Version} of {Mod}", picked.Version, native.Id);
        ShowVersionMenu(item, native);
        ShowVersionNote(native);
        if (NewerThan(picked) is { } newer)
            new MessageBoxWindow()
                .SetMessageType(MessageBoxWindow.MessageType.Warning)
                .SetTitleText(t("mod_packs.versions.warning_title"))
                .SetInfoText(t("mod_packs.versions.online", new { version = newer.Version }))
                .Show();
        // Put in place right away, so the button stays "Play".
        if (item.Pack != null)
            await InstallAsync();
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

    // Without Dolphin the rooms can be looked at, not entered.
    private void UpdateRooms() =>
        _rooms.Show(Selected, IsWiiCompiled && Selected is { } mod && !WiiCompiledGame.For(mod.Id).IsMadeByOthers);

    /// <summary>The page is this tall in the smallest window; what a taller one adds goes to the rooms.</summary>
    private const double LeastHeight = 784;

    // A picture needs more of the page than a drawing, to stay above the play button.
    private void SizeRooms() => _rooms.ListHeight = (BannerImage.Source == null ? 270 : 165) + Math.Max(0, Bounds.Height - LeastHeight);

    /// <summary>
    /// The picture is as wide as the page. Its words end 86% down its 16:9 top part, so on a wide page it moves up,
    /// out of the way of the play button; what was added below the picture fills the rest.
    /// </summary>
    private void PlaceBanner()
    {
        var (width, height) = Stage.Bounds.Size;
        if (BannerImage.Source is not { } picture || width <= 0)
            return;
        var top = width * 9 / 16;
        var lift = Math.Clamp(top * 0.861 - (height - PlayAreaHeight), 0, top * 0.2);
        BannerImage.Width = width;
        BannerImage.Height = width * picture.Size.Height / picture.Size.Width;
        BannerImage.Margin = new(0, -lift, 0, 0);
    }

    /// <summary>The play button and the choice of player, from the bottom of the page.</summary>
    private const double PlayAreaHeight = 156;

    /// <summary>The picture of the mod gets smaller while its rooms are under it.</summary>
    private void MakeRoom(bool hasRooms)
    {
        PacksRow.Height = hasRooms ? 64 : 108;
        ShortNameViewbox.Height = hasRooms ? 170 : 250;
        DrawingImage.Width = hasRooms ? 520 : 690;
        DrawingImage.Margin = hasRooms ? new(120, 120, 0, 0) : new(32, 216, -80, 0);
    }

    private void QuickOnline_Click(object? sender, RoutedEventArgs e)
    {
        if (Selected is { } pack)
            _quickOnline.SetOn(pack.Id, QuickOnlineBox.IsChecked == true);
    }

    private void UpdatePlayState()
    {
        if (SelectedItem is not { } item)
            return;
        var install = _native.Running;
        var build = _builder.Running is { } running && running.ModId == item.Id && IsWiiCompiled ? running : null;
        var dolphin = (item.Pack != null || item.IsOriginal) && !IsWiiCompiled ? _dolphin.Running : null;
        var state =
            item.Id == install?.ModId || build != null || dolphin != null ? PlayState.Installing
            : item.Pack == null && !item.IsOriginal ? PlayState.Installable
            : item.Id == _startingId ? PlayState.Starting
            : item.Id == _launch.GetRunningPackId() || _wiiCompiled.IsRunning(item.Id) ? PlayState.Running
            : IsWiiCompiled && _wiiCompiled.FindGame(item.Id) == null ? PlayState.Compilable
            : IsOutdated(item, install) ? PlayState.Updatable
            : PlayState.Ready;
        PlayButton.Percentage = build?.Percentage ?? dolphin?.Percent ?? install?.Percentage;
        PlayButton.State = state;
        // Not while the mod is being played, installed or compiled.
        VersionButton.IsEnabled = state is PlayState.Ready or PlayState.Installable or PlayState.Updatable or PlayState.Compilable;
        PlayerText.Text =
            build != null ? DescribeBuild(build.Phase)
            : dolphin != null ? dolphin.Message
            : state == PlayState.Compilable ? DescribeCompilable(item)
            : state == PlayState.Updatable
                ? IsWiiCompiled ? t("mod_packs.wiicompiled.update_note")
                    : t("mod_packs.native.new_version", new { version = _latest!.Version })
            : IsWiiCompiled
                ? t(
                    WiiCompiledGame.For(item.Id) switch
                    {
                        { IsOfficial: true } => "mod_packs.wiicompiled.note_online_official",
                        // Only the program HNS Plus itself makes keeps races to rooms.
                        { Author.BuildPackageOf: null } => "mod_packs.wiicompiled.note_online",
                        { Author: not null } => "mod_packs.wiicompiled.note_online_official",
                        _ => "mod_packs.wiicompiled.note",
                    }
                )
            : (item.Pack != null || item.IsOriginal) && _dolphin.IsMissing ? t("mod_packs.dolphin_first")
            : item.IsOriginal ? t("mod_packs.original.note")
            : null;
        PlayerText.IsVisible = PlayerText.Text != null;
        QuickOnlineBox.IsVisible = item.Pack != null && _quickOnline.IsSupported(item.Id);
        QuickOnlineBox.IsChecked = item.Pack != null && _quickOnline.IsOn(item.Id);
        PickGameButton.IsVisible = state == PlayState.Compilable && _wiiCompiled.IsMadeElsewhere(item.Id);

        CancelButton.IsVisible = state == PlayState.Installing && PlayButton.Percentage != null;
        // A release read from an author's feed does not say its size.
        SizeText.IsVisible = state == PlayState.Installable && _latest is { Size: > 0 };
        if (_latest != null)
        {
            SizeText.Text = t("mod_packs.native.size", new { size = Math.Max(1, _latest.Size / 1_000_000) });
        }
    }

    /// <summary>Whether something newer has to be got before playing: the play button does that.</summary>
    private bool IsOutdated(ModPackItem item, NativeModInstall? install) =>
        item.Pack != null
        && (
            IsWiiCompiled
                ? _isBuildOutdated && _builder.Running == null
                // Only one mod is installed at a time.
                : install == null && _latest != null && _native.IsOutdated(item.Pack, _latest)
        );

    private static string DescribeBuild(WiiCompiledPhase phase) =>
        phase switch
        {
            WiiCompiledPhase.Downloading => t("mod_packs.wiicompiled.downloading"),
            WiiCompiledPhase.Preparing => t("mod_packs.wiicompiled.preparing"),
            _ => t("mod_packs.wiicompiled.compiling"),
        };

    private string DescribeCompilable(ModPackItem item)
    {
        var download = _builder.GetDownloadSize(item.Id);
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

    private void MyStuff_Click(object? sender, RoutedEventArgs e)
    {
        if (Selected is { } pack)
            _navigation.NavigateTo<MyStuffPage>(pack);
    }

    private async void Play_Click(object? sender, RoutedEventArgs e)
    {
        Serilog.Log.Information(
            "Play {Mod} {Version} with {Player}, button {State}",
            SelectedItem?.Id,
            Selected is { } chosen ? _native.GetInstalledVersion(chosen) : null,
            IsWiiCompiled ? "WiiCompiled" : "Dolphin",
            PlayButton.State
        );
        if (SelectedItem is { IsOriginal: true })
        {
            await LaunchInDolphinAsync(ModPackItem.OriginalId, _launch.LaunchOriginalAsync);
            return;
        }
        if (Selected is not { } pack)
        {
            await InstallAsync();
            return;
        }
        if (PlayButton.State == PlayState.Updatable && !IsWiiCompiled)
        {
            await InstallAsync();
            return;
        }
        // Read before the button changes for the check below.
        var needsBuild = PlayButton.State is PlayState.Compilable or PlayState.Updatable;
        // A newer version of the mod comes first, so that neither the game nor the build is made of an old one.
        if (await UpdateModAsync(pack) is not { } current)
            return;
        if (!ReferenceEquals(current, pack))
        {
            pack = current;
            needsBuild |= IsWiiCompiled && await Task.Run(() => _builder.IsOutdated(current));
        }
        if (IsWiiCompiled)
        {
            // Not while it is being made: that takes long, and the page can be used meanwhile.
            if (needsBuild)
                await BuildAsync(pack);
            else
            {
                // The licenses as the other mods have them. A game still running only puts this off.
                _licenses.Sync();
                _quickOnline.Prepare(pack, true);
                ModPackMessages.ShowIfFailed(_wiiCompiled.Launch(pack.Id));
            }
            UpdatePlayState();
            return;
        }
        await LaunchInDolphinAsync(pack.Id, () => _launch.LaunchAsync(pack));
    }

    /// <summary>The pack to go on with, or null when this is not the moment to.</summary>
    private async Task<ModPack?> UpdateModAsync(ModPack pack)
    {
        if (_isUpdating)
            return null;
        _isUpdating = true;
        _startingId = pack.Id;
        OperationResult<ModPack> updated;
        try
        {
            var updating = _native.UpdateAsync(pack);
            UpdatePlayState();
            updated = await updating;
        }
        catch (OperationCanceledException)
        {
            Reload(SelectedItem?.Id);
            return null;
        }
        finally
        {
            _isUpdating = false;
            _startingId = null;
            UpdatePlayState();
        }
        ModPackMessages.ShowIfFailed(updated);
        if (updated.IsFailure)
            return null;
        if (ReferenceEquals(updated.Value, pack))
            return pack;
        Reload(SelectedItem?.Id);
        // Another mod may be in front by now; starting this one then would surprise.
        return Selected?.Id == updated.Value.Id ? Selected : null;
    }

    private Task LaunchInDolphinAsync(string id, Func<Task<OperationResult>> launch) =>
        RunAsync(async () =>
        {
            _startingId = id;
            UpdatePlayState();
            try
            {
                ModPackMessages.ShowIfFailed(await launch());
            }
            finally
            {
                _startingId = null;
                UpdatePlayState();
            }
        });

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
            Serilog.Log.Error(result.Error.Exception, "Mod action failed: {Message}", result.Error.Message);
        if (result.IsFailure)
            new MessageBoxWindow()
                .SetMessageType(MessageBoxWindow.MessageType.Error)
                .SetTitleText(t("mod_packs.failed"))
                .SetInfoText(result.Error.Message)
                .Show();
    }
}
