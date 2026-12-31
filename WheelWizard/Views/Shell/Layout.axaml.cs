using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using WheelWizard.AutoUpdating;
using WheelWizard.Branding;
using WheelWizard.MiiImages.Domain;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Views;
using WheelWizard.Onboarding;
using WheelWizard.Onboarding.Views;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Settings.Views;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell.Controls;
using WheelWizard.Views.Shell.Navigation;
using WheelWizard.WiiManagement.GameLicense;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;
using WheelWizard.WiiManagement.MiiManagement.Views;
using WheelWizard.WiiManagement.MiiManagement.Views.Editor;

namespace WheelWizard.Views.Shell;

public partial class Layout : BaseWindow
{
    private INavigationService Navigation { get; }
    private readonly IAutoUpdaterSingletonService _autoUpdater;

    protected override Control InteractionContent => CompleteGrid;

    public const double WindowHeight = 876;
    public const double WindowWidth = 820;

    /// <summary>The window can be dragged between these: the pages are made to fit the smallest one.</summary>
    private const double MinWindowWidth = 656;
    private const double MaxWindowWidth = 900;
    private const double MaxWindowHeight = 1100;
    private double _scale = 1;
    private static readonly Thickness PageMargin = new(32, 0, 32, 10);
    private static readonly TimeSpan PageSwapDuration = TimeSpan.FromMilliseconds(250);
    private static readonly IPageTransition EditorPageTransition = new CompositePageTransition
    {
        PageTransitions =
        [
            new PageSlide { Duration = PageSwapDuration, Orientation = PageSlide.SlideAxis.Horizontal },
            new CrossFade { Duration = PageSwapDuration, FillMode = FillMode.None },
        ],
    };

    private static readonly TimeSpan PlayTimeStep = TimeSpan.FromSeconds(5);
    private readonly DispatcherTimer _playTimeTimer;
    private Mii? _currentMii;
    private IDisposable? _settingsSignalSubscription;
    private readonly TaskCompletionSource _loaded = new();

    private IBrandingSingletonService BrandingService { get; }

    private IGameLicenseSingletonService GameLicenseService { get; }

    private ISettingsManager SettingsService { get; }

    private ISettingsSignalBus SettingsSignalBus { get; }

    private IOnboardingService Onboarding { get; }

    private IWiiCompiledBuilder Builder { get; }

    public Layout(
        INavigationService navigation,
        IBrandingSingletonService brandingService,
        IGameLicenseSingletonService gameLicenseService,
        ISettingsManager settingsService,
        ISettingsSignalBus settingsSignalBus,
        IAutoUpdaterSingletonService autoUpdater,
        IOnboardingService onboarding,
        IWiiCompiledBuilder builder,
        IPlayTime playTime
    )
    {
        _playTimeTimer = new(PlayTimeStep, DispatcherPriority.Background, (_, _) => playTime.Tick());
        Builder = builder;
        Onboarding = onboarding;
        Navigation = navigation;
        BrandingService = brandingService;
        GameLicenseService = gameLicenseService;
        SettingsService = settingsService;
        SettingsSignalBus = settingsSignalBus;
        InitializeComponent();
        CompleteGrid.SizeChanged += (_, e) =>
        {
            if (ContentArea.Content is SettingsPage settingsPage)
                settingsPage.UpdateLayoutWidth(e.NewSize.Width - PageMargin.Left - PageMargin.Right);
        };
        _autoUpdater = autoUpdater;
        _autoUpdater.UpdateAvailable += OnUpdateAvailable;
        UpdateUpdateButton();

        Navigation.PageChanged += Navigation_OnPageChanged;
        foreach (var tab in NavigationTabs.Children.OfType<NavigationTab>())
            tab.NavigationRequested += (_, pageType) => NavigateFromHeader(pageType);
        UpdateCurrentProfile();

        SizeChanged += (_, e) => FitContent(e.NewSize);
        ClampSavedWindowScaleToCurrentScreen();
        OnSettingChanged(SettingsService.SAVED_WINDOW_SCALE);
        _settingsSignalSubscription = SettingsSignalBus.Subscribe(OnSettingSignal);

        _playTimeTimer.Start();
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        Title = BrandingService.Branding.DisplayName;
        TitleLabel.Text = BrandingService.Branding.DisplayName;

        OpenInitialPage();
        _loaded.TrySetResult();
    }

    /// <summary>Opens the first page unless one is open already; call before showing the window so its first frame has content.</summary>
    public void OpenInitialPage()
    {
        // Doing this on opening would take the page out of the window again, which not every page survives.
        InstallModalHost();
        if (Navigation.CurrentPage is { } page)
        {
            if (ContentArea.Content != page)
                Navigation_OnPageChanged(this, page);
        }
        else if (Onboarding.IsRequired)
            Navigation.NavigateTo<OnboardingPage>();
        else
            Navigation.NavigateTo<ModPacksPage>();
    }

    public Task WaitUntilLoadedAsync(CancellationToken cancellationToken) => _loaded.Task.WaitAsync(cancellationToken);

    protected override void OnClosed(EventArgs e)
    {
        _playTimeTimer.Stop();
        _autoUpdater.UpdateAvailable -= OnUpdateAvailable;
        Navigation.PageChanged -= Navigation_OnPageChanged;
        _settingsSignalSubscription?.Dispose();
        _settingsSignalSubscription = null;
        base.OnClosed(e);
    }

    private void OnUpdateAvailable(object? sender, EventArgs e) => Dispatcher.UIThread.Post(UpdateUpdateButton);

    private void UpdateUpdateButton()
    {
        UpdateButton.IsVisible = _autoUpdater.IsUpdateAvailable;
    }

    private async void UpdateButton_OnClick(object? sender, RoutedEventArgs e) => await _autoUpdater.ShowAvailableUpdateAsync();

    private void OnSettingSignal(SettingChangedSignal signal) => OnSettingChanged(signal.Setting);

    private void OnSettingChanged(Setting setting)
    {
        // Note that this method will also be called whenever the setting changes
        if (setting == SettingsService.WINDOW_SCALE || setting == SettingsService.SAVED_WINDOW_SCALE)
        {
            // The setting is on top of what fits the screen, so 1 is right on any of them.
            var scaleFactor = ScreenFit * GetUsableWindowScale(SettingsService.WINDOW_SCALE.Value);
            CompleteGrid.Resources["SettingsRowGap"] = 2d / scaleFactor;
            _scale = scaleFactor;
            // Widest limits first, so that no step asks for a size outside them.
            (MinWidth, MinHeight, MaxWidth, MaxHeight) = (0, 0, double.PositiveInfinity, double.PositiveInfinity);
            Width = WindowWidth * scaleFactor;
            Height = WindowHeight * scaleFactor;
            MinWidth = MinWindowWidth * scaleFactor;
            MinHeight = WindowHeight * scaleFactor;
            MaxWidth = MaxWindowWidth * scaleFactor;
            MaxHeight = MaxWindowHeight * scaleFactor;
            CompleteGrid.RenderTransform = new ScaleTransform(scaleFactor, scaleFactor);
            FitContent(new Size(Width, Height));
            //ExtendClientAreaToDecorationsHint = scaleFactor <= 1.2f;
            return;
        }
    }

    /// <summary>The content is laid out at its unscaled size and then scaled around its middle.</summary>
    private void FitContent(Size window)
    {
        // Native chrome is reserved inside the window height, outside content scaling.
        var height = window.Height - 30;
        CompleteGrid.Margin = new((window.Width - window.Width / _scale) / 2, (height - height / _scale) / 2);
    }

    private void ClampSavedWindowScaleToCurrentScreen()
    {
        var savedScale = SettingsService.Get<double>(SettingsService.SAVED_WINDOW_SCALE);
        var usableScale = GetUsableWindowScale(savedScale);
        // Earlier versions saved the scale that filled a small screen: nobody chose it, and it would now shrink twice.
        if (
            savedScale < 1
            && ViewUtils.GetAvailableSize(this) is { } screen
            && Math.Abs(savedScale - Math.Min(screen.Width / WindowWidth, screen.Height / WindowHeight)) < 0.005
        )
            usableScale = 1;
        if (!savedScale.Equals(usableScale))
            SettingsService.Set(SettingsService.SAVED_WINDOW_SCALE, usableScale);
    }

    private double ScreenFit =>
        ViewUtils.GetAvailableSize(this) is { } screen ? ViewUtils.GetScreenFit(screen, new(WindowWidth, WindowHeight)) : 1;

    /// <summary>The nearest scale to the asked one that keeps the window on its screen.</summary>
    public double GetUsableWindowScale(double requestedScale) =>
        ViewUtils.GetUsableWindowScale(requestedScale, new Size(WindowWidth, WindowHeight) * ScreenFit, this);

    private void Navigation_OnPageChanged(object? sender, UserControl page) => NavigateToPage(page);

    /// <summary>
    /// The current page may ask before letting you go (see <see cref="INavigationGuard"/>); until it does, the
    /// header keeps showing the page you're on.
    /// </summary>
    private void NavigateFromHeader(Type pageType)
    {
        Navigation.NavigateTo(pageType);
        if (Navigation.CurrentPage is { } current && current.GetType() != pageType)
            UpdateHeaderSelection(current);
    }

    private bool _closeConfirmed;
    private bool _closePromptOpen;
    private int _closeBlocks;

    /// <summary>While blocked, the user cannot close the window at all, for work that must not be cut off halfway.</summary>
    public void SetCloseBlocked(bool blocked) => _closeBlocks = Math.Max(0, _closeBlocks + (blocked ? 1 : -1));

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        if (_closeBlocks > 0 && !e.IsProgrammatic && e.CloseReason == WindowCloseReason.WindowClosing)
        {
            e.Cancel = true;
            base.OnClosing(e);
            return;
        }

        var confirm = GetCloseConfirmation();
        if (confirm == null)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        base.OnClosing(e);
        if (_closePromptOpen)
            return;
        _closePromptOpen = true;
        try
        {
            if (!await confirm())
                return;
            _closeConfirmed = true;
            Close();
        }
        finally
        {
            _closePromptOpen = false;
        }
    }

    private Func<Task<bool>>? GetCloseConfirmation()
    {
        if (_closeConfirmed)
            return null;
        if (Navigation.CurrentPage is INavigationGuard { HasUnsavedWork: true } page)
            return page.ConfirmLeaveAsync;
        if (Builder.Running == null)
            return null;
        return () =>
            new YesNoWindow()
                .SetMainText(t("mod_packs.wiicompiled.close_title"))
                .SetExtraText(t("mod_packs.wiicompiled.close_extra"))
                .AwaitAnswer();
    }

    public void NavigateToPage(UserControl page)
    {
        var oldPage = ContentArea.Content as Control;
        var isMiisToEditor = oldPage is MiiListPage && page is MiiEditorPage;
        var isEditorToMiis = oldPage is MiiEditorPage && page is MiiListPage;

        ContentArea.PageTransition = isMiisToEditor || isEditorToMiis ? EditorPageTransition : null;
        ContentArea.IsTransitionReversed = isEditorToMiis;
        if (page is SettingsPage settingsPage)
            settingsPage.UpdateLayoutWidth(
                (CompleteGrid.Bounds.Width > 0 ? CompleteGrid.Bounds.Width : WindowWidth) - PageMargin.Left - PageMargin.Right
            );
        ContentArea.Margin = page is IFullBleedPage ? default : PageMargin;
        ContentArea.Content = page;
        UpdateHeaderSelection(page);
        // A page that has to be finished first keeps the rest of the app visible but out of reach.
        var blocking = page is IBlockingPage;
        Header.IsEnabled = !blocking;
        Header.Opacity = blocking ? 0.35 : 1;
    }

    private void UpdateHeaderSelection(UserControl page)
    {
        var section = page switch
        {
            ModPackOptionsPage or MyStuffPage => typeof(ModPacksPage),
            MiiEditorPage => typeof(MiiListPage),
            _ => page.GetType(),
        };
        foreach (var tab in NavigationTabs.Children.OfType<NavigationTab>())
            tab.IsChecked = tab.PageType == section;
    }

    /// <summary>
    /// The Mii that keeps you company on loading popups: the current license's, or null with
    /// animations or loading popup Miis turned off.
    /// </summary>
    public Mii? LoadingCompanionMii => SettingsService.ENABLE_ANIMATIONS.Get() && SettingsService.LOADING_MIIS.Get() ? _currentMii : null;

    /// <summary>Reads the current license again, e.g. after another profile was chosen.</summary>
    public void UpdateCurrentProfile()
    {
        GameLicenseService.LoadLicense();
        // A license without a Mii shows the locked one.
        _currentMii = LockedMii.For(GameLicenseService.ActiveUser.Mii);
    }

    private void TopBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    public void HideDevelopmentFeatures()
    {
        if (ContentArea.Content is SettingsPage settingsPage)
            settingsPage.HideDevelopmentFeatures();
    }

    public bool CompleteContentEnabled => InteractionContent.IsEnabled;

    public void ShowAppInfo() => Navigation.NavigateTo<SettingsPage>(typeof(AppInfo));

    public void ShowSettings() => Navigation.NavigateTo<SettingsPage>();

    /// <summary>The project this launcher is based on.</summary>
    public void OpenProject() => ViewUtils.OpenLink(BrandingService.Branding.RepositoryUrl.ToString());

    private void CloseSnackbar_OnClick(object? sender, RoutedEventArgs e)
    {
        Snackbar.Classes.Remove("show");
        Snackbar.IsVisible = false;
    }

    public void ShowSnackbar(string message, ViewUtils.SnackbarType type)
    {
        Serilog.Log.Information("Snackbar {Type}: {Message}", type, message);
        Snackbar.Classes.Clear();

        SnackbarText.Text = message;
        Snackbar.Classes.Add("show");
        Snackbar.Classes.Add(type.ToString().ToLower());
    }
}
