using System.IO.Abstractions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using WheelWizard.ApplicationData;
using WheelWizard.DiscImages;
using WheelWizard.DolphinInstaller;
using WheelWizard.Launching;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Views;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.IO;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Shared.Processes;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Navigation;

namespace WheelWizard.Onboarding.Views;

/// <summary>
/// The first-run setup: the game, a Dolphin to run it, what the player already has, mods and controls. The last three can
/// be skipped. Without Dolphin, for playing with WiiCompiled, there is nothing to do for the third. It can be run again from the settings. Every step saves as it goes, so leaving halfway loses nothing.
/// </summary>
public partial class OnboardingPage : UserControl, IBlockingPage, IFullBleedPage
{
    private enum Step
    {
        Game,
        Dolphin,
        DolphinMissingExtension,
        DolphinInstalling,
        WiiData,
        Mods,
        Ready,
    }

    private sealed record Language(string Code, string Name)
    {
        public override string ToString() => Name;
    }

    private readonly IOnboardingService _onboarding;
    private readonly IManagedDolphinService _managedDolphin;
    private readonly IFilePickerService _filePicker;
    private readonly IFileSystem _fileSystem;
    private readonly IDiscImageService _discImages;
    private readonly INavigationService _navigation;
    private readonly ISettingsManager _settings;
    private readonly IApplicationDataLocation _applicationData;
    private readonly IApplicationDataRelocation _dataRelocation;
    private readonly IModPackLibrary _library;
    private readonly INativeModService _native;
    private readonly IWiiCompiledService _wiiCompiled;
    private readonly IDolphinLaunchService _dolphin;
    private readonly ILogger<OnboardingPage> _logger;
    private readonly DispatcherTimer _installTimer;

    private readonly Stack<Step> _history = new();
    private Step _step;
    private DetectedDolphin? _detectedDolphin;
    private DetectedDolphinData? _detectedData;
    private string? _gameFile;
    private bool _busy;

    private bool _hasGame;
    private bool _isEuropean;
    private bool _wiiDataDone;

    /// <summary>The player wants WiiCompiled only. Dolphin gets installed once a mod does need it.</summary>
    private bool _withoutDolphin;
    private bool _wasInstallingMod;

    // The running install, which Back cancels. A cancelled one may still be unwinding, so the next waits for it.
    private CancellationTokenSource? _installCancellation;
    private Task _installRun = Task.CompletedTask;

    // Set while an install is in a part that cannot be stopped halfway (a Flatpak install).
    private volatile bool _installUncancellable;

    public OnboardingPage(
        IOnboardingService onboarding,
        IManagedDolphinService managedDolphin,
        IFilePickerService filePicker,
        IFileSystem fileSystem,
        IDiscImageService discImages,
        INavigationService navigation,
        ISettingsManager settings,
        IApplicationDataLocation applicationData,
        IApplicationDataRelocation dataRelocation,
        IModPackLibrary library,
        INativeModService native,
        IWiiCompiledService wiiCompiled,
        IDolphinLaunchService dolphin,
        ILogger<OnboardingPage> logger
    )
    {
        _settings = settings;
        _applicationData = applicationData;
        _dataRelocation = dataRelocation;
        _onboarding = onboarding;
        _managedDolphin = managedDolphin;
        _filePicker = filePicker;
        _fileSystem = fileSystem;
        _discImages = discImages;
        _navigation = navigation;
        _library = library;
        _native = native;
        _wiiCompiled = wiiCompiled;
        _dolphin = dolphin;
        _logger = logger;
        _installTimer = new(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => UpdateModInstall());
        _installTimer.Stop();
        InitializeComponent();

        AddHandler(DragDrop.DropEvent, OnDrop);
        EnterCommandButton.IsVisible = OperatingSystem.IsLinux();
        ShowManagedDescription();
        MissingExtensionPanel.Text = "flatpak install flathub io.github.TeamWheelWizard.WheelWizard.Backend.DolphinEmu";

        // Run again from the settings, with everything set up already.
        LeaveButton.IsVisible = _settings.Get(_settings.ONBOARDING_COMPLETED);
        _withoutDolphin = LeaveButton.IsVisible && !_settings.PathsSetupCorrectly() && _settings.Get(_settings.PLAY_WITH_WIICOMPILED);
        ShowLanguages();
        LanguageDropdown.SelectionChanged += Language_OnSelectionChanged;

        _navigation.IsLocked = true;
        _onboarding.MarkStarted();
        Show(Step.Game);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _installTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _installTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    #region Steps

    private void GoTo(Step step)
    {
        _history.Push(_step);
        Show(step);
    }

    private void Show(Step step)
    {
        _step = step;
        GamePanel.IsVisible = step == Step.Game;
        SourcePanel.IsVisible = step == Step.Dolphin;
        MissingExtensionPanel.IsVisible = step == Step.DolphinMissingExtension;
        ProgressPanel.IsVisible = step == Step.DolphinInstalling;
        WiiDataPanel.IsVisible = step == Step.WiiData;
        ModsPanel.IsVisible = step == Step.Mods;
        ReadyPanel.IsVisible = step == Step.Ready;
        foreach (var error in new[] { SourceErrorText, WiiDataErrorText, ModsErrorText, ReadyErrorText })
            error.IsVisible = false;

        (var number, TitleText.Text, BodyText.Text) = step switch
        {
            Step.Game => (1, t("onboarding.game_title"), t("onboarding.game_body")),
            Step.Dolphin => (
                2,
                t(HasWiiCompiledMods ? "onboarding.dolphin_title" : "onboarding.dolphin_only_title"),
                t(HasWiiCompiledMods ? "onboarding.dolphin_body" : "onboarding.dolphin_only_body")
            ),
            Step.DolphinMissingExtension => (
                2,
                t("onboarding.dolphin_missing_extension_title"),
                t("onboarding.dolphin_missing_extension_body")
            ),
            Step.DolphinInstalling => (2, t("onboarding.dolphin_installing_title"), string.Empty),
            Step.WiiData => (3, t("onboarding.wii_title"), t("onboarding.wii_body")),
            Step.Mods => (4, t("onboarding.mods_title"), t(_withoutDolphin ? "onboarding.mods_body_wiicompiled" : "onboarding.mods_body")),
            _ => (5, t("onboarding.ready_title"), t(_withoutDolphin ? "onboarding.ready_body_wiicompiled" : "onboarding.ready_body")),
        };
        BodyText.IsVisible = !string.IsNullOrEmpty(BodyText.Text);
        NumberText.Text = number.ToString();
        for (var i = 0; i < StepBar.Children.Count; i++)
            StepBar.Children[i].Classes.Set("Reached", i < number);

        switch (step)
        {
            case Step.Game:
                ShowGameFile(_gameFile ?? ExistingGameFile());
                break;
            case Step.Dolphin:
                ShowDolphins();
                break;
            case Step.WiiData:
                ShowWiiData();
                break;
            case Step.Mods:
                ShowMods();
                break;
            case Step.Ready:
                // They are Dolphin's.
                ControlsTile.IsVisible = !_withoutDolphin;
                break;
        }
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        BackButton.IsVisible = CanGoBack;
        LanguageDropdown.IsVisible = _step == Step.Game;
        LeaveButton.IsEnabled = !_busy;
        ContinueButton.IsVisible = _step is not (Step.DolphinInstalling or Step.DolphinMissingExtension);
        ContinueButton.IsEnabled =
            !_busy
            && _step switch
            {
                Step.Game => _hasGame,
                Step.Dolphin => _withoutDolphin || _settings.PathsSetupCorrectly(),
                _ => true,
            };
        ContinueButton.Text = _step switch
        {
            Step.WiiData when !_wiiDataDone => t("onboarding.skip"),
            Step.Mods when _library.GetPacks().Count == 0 && _native.Running == null => t("onboarding.skip"),
            Step.Ready => t("onboarding.start"),
            _ => t("onboarding.continue"),
        };
    }

    private void Continue_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        switch (_step)
        {
            case Step.Game:
                if (_gameFile is null)
                    return;
                if (_onboarding.SetGameFile(_gameFile).IsFailure)
                    ShowGameFile(_gameFile);
                else
                    _ = GoToDolphinAsync();
                break;
            case Step.Dolphin:
                GoTo(_withoutDolphin ? Step.Mods : Step.WiiData);
                break;
            case Step.WiiData:
                GoTo(Step.Mods);
                break;
            case Step.Mods:
                GoTo(Step.Ready);
                break;
            case Step.Ready:
                Finish(_onboarding.Finish());
                break;
        }
    }

    private void Leave_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!_busy)
            Finish(_onboarding.Finish());
    }

    // An install is backed out of by cancelling it; other work (detecting, importing, copying) is short.
    private bool CanGoBack => _history.Count > 0 && (_installCancellation is not null ? !_installUncancellable : !_busy);

    private void Back_OnClick(object? sender, RoutedEventArgs e) => GoBack();

    private void GoBack()
    {
        if (!CanGoBack)
            return;

        if (_installCancellation is { } install)
        {
            install.Cancel();
            _installCancellation = null;
            SetBusy(false);
        }

        Show(_history.Pop());
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        IsEnabled = !busy || _step == Step.DolphinInstalling;
        UpdateButtons();
    }

    private void SetInstallUncancellable(bool uncancellable)
    {
        _installUncancellable = uncancellable;
        UpdateButtons();
    }

    private void StartInstall(Func<CancellationToken, Task> install)
    {
        var cancellation = new CancellationTokenSource();
        _installCancellation = cancellation;
        _installRun = RunInstallAsync(_installRun, install, cancellation);
    }

    private async Task RunInstallAsync(Task previous, Func<CancellationToken, Task> install, CancellationTokenSource cancellation)
    {
        SetInstallUncancellable(false);
        SetBusy(true);
        StepRetryButton.IsVisible = false;
        SelectOwnInsteadButton.IsVisible = false;
        StepErrorText.IsVisible = false;
        try
        {
            await previous;
            cancellation.Token.ThrowIfCancellationRequested();
            await install(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Back cancelled it and already moved on.
        }
        catch (Exception exception) when (!cancellation.IsCancellationRequested)
        {
            _logger.LogError(exception, "An onboarding install failed");
            ShowStepError(exception.Message, null);
        }
        finally
        {
            // Back already let go of a cancelled install, and a newer one may own the page by now.
            if (_installCancellation == cancellation)
            {
                _installCancellation = null;
                SetInstallUncancellable(false);
                SetBusy(false);
            }

            cancellation.Dispose();
        }
    }

    #endregion

    #region Language

    private void ShowLanguages()
    {
        var languages = SettingValues.WhWzLanguages.Select(language => new Language(language.Key, language.Value())).ToArray();
        LanguageDropdown.ItemsSource = languages;
        LanguageDropdown.SelectedItem = languages.FirstOrDefault(language => language.Code == _settings.Get(_settings.WW_LANGUAGE));
    }

    private void Language_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (LanguageDropdown.SelectedItem is not Language language || language.Code == _settings.Get(_settings.WW_LANGUAGE))
            return;
        _settings.Set(_settings.WW_LANGUAGE, language.Code);
        ShowManagedDescription();
        Show(_step);
    }

    #endregion

    #region Data location

    private void ShowDataLocation()
    {
        var folder = _applicationData.DirectoryPath;
        try
        {
            var drive = _fileSystem.DriveContaining(folder);
            var size = $"{drive.AvailableFreeSpace / (1024d * 1024 * 1024):0.#} GB";
            DataFolderText.Text = t("onboarding.data_place_free", new { folder, size });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _logger.LogDebug(exception, "Could not read the free space for {Folder}", folder);
            DataFolderText.Text = folder;
        }
    }

    private async void DataLocationChange_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        // Busy from the folder picker on, so Continue cannot install into a folder being moved.
        SetBusy(true);
        try
        {
            await _dataRelocation.ChangeAsync(_ => { });
        }
        finally
        {
            SetBusy(false);
            Show(_step);
        }
    }

    #endregion

    #region Dolphin

    private void ShowManagedDescription() =>
        ManagedDescriptionText.Text =
            _managedDolphin.Kind == ManagedDolphinKind.Flatpak
                ? t("onboarding.dolphin_managed_description_flatpak")
                : t("onboarding.dolphin_managed_description");

    private async Task GoToDolphinAsync()
    {
        if (_onboarding.IsMissingBundledDolphin)
        {
            GoTo(Step.DolphinMissingExtension);
            return;
        }

        if (_onboarding.HasBundledDolphin)
        {
            // The Flatpak ships its own Dolphin, so there is nothing to choose.
            var result = _onboarding.UseBundledDolphin();
            if (result.IsFailure)
                _logger.LogWarning("Setting up the bundled Dolphin failed: {Message}", result.Error.Message);
            GoTo(Step.WiiData);
            return;
        }

        // Asking a found Dolphin for its version starts a process, so keep it off the UI thread.
        SetBusy(true);
        try
        {
            _detectedDolphin = await Task.Run(_onboarding.DetectDolphin);
        }
        finally
        {
            SetBusy(false);
        }

        GoTo(Step.Dolphin);
    }

    /// <summary>The one in use, or else one that was found, comes first.</summary>
    private void ShowDolphins()
    {
        ShowDataLocation();
        var isSet = _settings.PathsSetupCorrectly();
        FoundTile.IsVisible = isSet || _detectedDolphin is not null;
        FoundTile.Classes.Set("Chosen", isSet && !_withoutDolphin);
        WiiCompiledTile.IsVisible = HasWiiCompiledMods;
        // It is made from the code of the European game.
        WiiCompiledTile.IsEnabled = _isEuropean;
        WiiCompiledTile.Classes.Set("Chosen", _withoutDolphin);
        WiiCompiledText.Text = t(_isEuropean ? "onboarding.wiicompiled_description" : "onboarding.wiicompiled_not_europe");
        FoundTitle.Text = t(isSet ? "onboarding.dolphin_current" : "onboarding.dolphin_found");
        FoundText.Text =
            !isSet ? string.Join(" · ", new[] { _detectedDolphin?.DisplayPath, _detectedDolphin?.Version }.OfType<string>())
            : _managedDolphin.IsActive ? t("onboarding.managed_dolphin_label")
            : _settings.Get(_settings.DOLPHIN_LOCATION);
        ManagedTile.IsVisible =
            _managedDolphin.Kind is ManagedDolphinKind.Portable or ManagedDolphinKind.Flatpak && !(isSet && _managedDolphin.IsActive);
        // Moving a setup that works belongs to the settings.
        DataLocationChangeButton.IsVisible = !LeaveButton.IsVisible;
    }

    private void FoundDolphin_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_settings.PathsSetupCorrectly())
        {
            UseDolphin();
            GoTo(Step.WiiData);
        }
        else if (_detectedDolphin is not null)
            ApplyOwnDolphin(_detectedDolphin.Location);
    }

    private void WiiCompiled_OnClick(object? sender, RoutedEventArgs e)
    {
        _withoutDolphin = true;
        _wiiCompiled.Choose(true);
        GoTo(Step.Mods);
    }

    private void UseDolphin()
    {
        _withoutDolphin = false;
        _wiiCompiled.Choose(false);
    }

    private void ManagedDolphin_OnClick(object? sender, RoutedEventArgs e)
    {
        GoTo(Step.DolphinInstalling);
        StartInstall(InstallManagedDolphinAsync);
    }

    private async Task InstallManagedDolphinAsync(CancellationToken cancellationToken)
    {
        ShowProgress(0, t("onboarding.dolphin_downloading"));
        // Look for the user's other Dolphin before the install points the settings at the managed one.
        _detectedData ??= await Task.Run(_onboarding.DetectDolphinData, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        OperationResult result;
        // Coming back to this step after an install must not download Dolphin a second time.
        if (_managedDolphin.IsInstalled)
            result = _managedDolphin.Activate();
        else
        {
            // A Flatpak install cannot be stopped halfway.
            SetInstallUncancellable(_managedDolphin.Kind == ManagedDolphinKind.Flatpak);
            var progress = new Progress<ManagedDolphinProgress>(value =>
            {
                if (!cancellationToken.IsCancellationRequested)
                    ShowProgress(value.Percent, value.Message);
            });
            result = await _managedDolphin.InstallAsync(progress, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (result.IsFailure)
        {
            ShowStepError($"{t("onboarding.dolphin_install_failed")} {result.Error.Message}", result.Error);
            return;
        }

        UseDolphin();
        // Replacing the install step keeps it out of the history, so Back returns to where Dolphin was picked.
        Show(Step.WiiData);
    }

    private async void OwnDolphin_OnClick(object? sender, RoutedEventArgs e)
    {
        var location = await PickDolphinAsync();
        if (location is null)
            return;
        ApplyOwnDolphin(location);
    }

    private async void EnterCommand_OnClick(object? sender, RoutedEventArgs e)
    {
        var command = await new TextInputWindow()
            .SetMainText(t("onboarding.dolphin_enter_command"))
            .SetPlaceholderText(t("dolphin_command.example", new { command = ManagedDolphinService.FlatpakCommand }))
            .SetButtonText(t("action.cancel"), t("action.save"))
            .SetValidation((_, value) => string.IsNullOrWhiteSpace(value) ? Fail(t("dolphin_command.empty")) : Ok())
            .ShowDialog();
        if (!string.IsNullOrWhiteSpace(command))
            ApplyOwnDolphin(command.Trim());
    }

    private void ApplyOwnDolphin(string location)
    {
        var result = _onboarding.UseOwnDolphin(location);
        if (result.IsFailure)
        {
            ShowSourceError(result.Error.Message);
            return;
        }

        _detectedData = null;
        UseDolphin();
        GoTo(Step.WiiData);
    }

    private async Task<string?> PickDolphinAsync()
    {
        if (OperatingSystem.IsMacOS())
        {
            var folders = await _filePicker.SelectFolderAsync(t("helper_text.select_dolphin_macos"));
            var app = folders.FirstOrDefault()?.TryGetLocalPath();
            return app is null ? null : ShellQuoting.QuoteUnixArgument(_fileSystem.Path.Combine(app, "Contents", "MacOS", "Dolphin"));
        }

        var patterns = OperatingSystem.IsWindows() ? new[] { "*.exe" } : new[] { "*" };
        var file = await _filePicker.OpenSingleFileAsync(t("file_picker.dolphin"), [new("Dolphin") { Patterns = patterns }]);
        if (string.IsNullOrWhiteSpace(file))
            return null;
        if (OperatingSystem.IsWindows())
        {
            if (string.Equals(_fileSystem.Path.GetFileName(file), "DolphinTool.exe", StringComparison.OrdinalIgnoreCase))
            {
                ShowSourceError(t("onboarding.dolphin_invalid"));
                return null;
            }

            return file;
        }

        return ShellQuoting.QuoteUnixArgument(file);
    }

    // The managed install only starts from the source step, which is where the own Dolphin gets picked.
    private void SelectOwnInstead_OnClick(object? sender, RoutedEventArgs e) => GoBack();

    private void ShowSourceError(string message)
    {
        SourceErrorText.Text = message;
        SourceErrorText.IsVisible = true;
    }

    #endregion

    #region Wii data

    private void ShowWiiData()
    {
        // Only the Dolphin Bozo Wizard manages starts empty; the player's own has it all.
        if (_onboarding.CopiesNand)
            _detectedData ??= _onboarding.DetectDolphinData();
        ImportTile.IsVisible = _onboarding.CopiesNand && _detectedData is not null;
        ImportPathText.Text = _detectedData?.UserFolderPath;
        NandFileTile.IsVisible = _onboarding.CopiesNand;
        NandText.Text = t(_onboarding.CopiesNand ? "onboarding.nand_copy" : "onboarding.nand_link");
        WiiDataResultText.IsVisible = _wiiDataDone;
    }

    private async void Import_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!_busy && _detectedData is { } data)
            await UseWiiDataAsync(ImportTile, () => UseNandFolder(data.WiiFolderPath, _ => _onboarding.ImportDolphinData(data)));
    }

    private async void Nand_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        var folders = await _filePicker.SelectFolderAsync(t("onboarding.nand_pick"));
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder)
            await UseWiiDataAsync(NandTile, () => UseNandFolder(folder, _onboarding.UseNand));
    }

    private async void NandFile_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        var file = await _filePicker.OpenSingleFileAsync(t("onboarding.nand_file_pick"), [new("nand.bin") { Patterns = ["*.bin"] }]);
        if (!string.IsNullOrEmpty(file))
            await UseWiiDataAsync(NandFileTile, () => _onboarding.UseNandBackup(file));
    }

    private OperationResult<WiiNand> UseNandFolder(string folder, Func<WiiNand, OperationResult> use)
    {
        if (_onboarding.FindNand(folder) is not { } nand)
            return Fail(t("onboarding.nand_invalid"));
        var result = use(nand);
        return result.IsFailure ? result.Error : nand;
    }

    private async Task UseWiiDataAsync(Button tile, Func<OperationResult<WiiNand>> use)
    {
        WiiDataErrorText.IsVisible = false;
        SetBusy(true);
        try
        {
            // A NAND can be large.
            var result = await Task.Run(use);
            if (result.IsFailure)
            {
                ShowError(WiiDataErrorText, result.Error.Message);
                return;
            }

            var nand = result.Value;
            _wiiDataDone = true;
            ImportTile.Classes.Set("Chosen", tile == ImportTile);
            NandTile.Classes.Set("Chosen", tile == NandTile);
            NandFileTile.Classes.Set("Chosen", tile == NandFileTile);
            string?[] contents = [nand.HasMiis ? t("onboarding.nand_miis") : null, nand.HasGameSave ? t("onboarding.nand_save") : null];
            WiiDataResultText.Text =
                nand.HasMiis || nand.HasGameSave
                    ? t("onboarding.nand_done", new { contents = string.Join(", ", contents.OfType<string>()) })
                    : t("onboarding.nand_done_empty");
            WiiDataResultText.IsVisible = true;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static void ShowError(TextBlock text, string message)
    {
        text.Text = message;
        text.IsVisible = true;
    }

    #endregion

    #region Mods

    /// <summary>Without a mod to use it with, WiiCompiled is a choice that leads nowhere.</summary>
    private bool HasWiiCompiledMods =>
        OperatingSystem.IsWindows() && ModPackItem.List(_library.GetPacks()).Any(mod => _wiiCompiled.IsAvailable(mod.Id));

    private void ShowMods()
    {
        ModsList.ItemsSource = ModPackItem
            .List(_library.GetPacks())
            .Select(mod => new OnboardingModItem(mod, _wiiCompiled.IsAvailable(mod.Id), _withoutDolphin))
            .ToArray();
        UpdateModInstall();
    }

    /// <summary>An install goes on while you continue with the next step.</summary>
    private void UpdateModInstall()
    {
        var running = _native.Running;
        var finished = _wasInstallingMod && running == null;
        _wasInstallingMod = running != null;
        if (_step != Step.Mods)
            return;
        if (finished)
            ShowMods();
        foreach (var mod in ModsList.Items.OfType<OnboardingModItem>())
            mod.Update(running);
        UpdateButtons();
    }

    private async void InstallMod_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: OnboardingModItem { CanInstall: true, Native: { } native } })
            return;
        ModsErrorText.IsVisible = false;
        try
        {
            var installing = _native.InstallAsync(native);
            UpdateModInstall();
            Added(await installing);
        }
        catch (OperationCanceledException)
        {
            // Cancelled on the page of the mods.
        }
    }

    private async void AddMod_OnClick(object? sender, RoutedEventArgs e)
    {
        var filter = new FilePickerFileType(t("mod_packs.title")) { Patterns = ["*.zip", "*.7z", "*.rar"] };
        if (await _filePicker.OpenSingleFileAsync(t("mod_packs.from_archive"), [filter]) is { } file)
            await AddModAsync(file);
    }

    private async Task AddModAsync(string source)
    {
        if (_busy)
            return;
        ModsErrorText.IsVisible = false;
        SetBusy(true);
        try
        {
            Added(await _library.ImportAsync(source));
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>The last one added is the one in front when the setup is done.</summary>
    private void Added(OperationResult<ModPacks.Domain.ModPack> result)
    {
        if (result.IsSuccess)
            _settings.SELECTED_MOD_PACK.Set(result.Value.Id);
        else
            ShowError(ModsErrorText, result.Error.Message);
        if (_step == Step.Mods)
            ShowMods();
    }

    #endregion

    #region Controls

    private async void Controls_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        ReadyErrorText.IsVisible = false;
        SetBusy(true);
        try
        {
            var result = await _dolphin.LaunchDolphin();
            if (result.IsFailure)
                ShowError(ReadyErrorText, result.Error.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    #endregion

    #region Game file

    private string? ExistingGameFile()
    {
        var current = _settings.Get(_settings.GAME_LOCATION);
        return string.IsNullOrWhiteSpace(current) ? null : current;
    }

    private async void PickGame_OnClick(object? sender, RoutedEventArgs e)
    {
        var fileType = new FilePickerFileType(t("file_picker.games"))
        {
            Patterns = _discImages.SupportedExtensions.Select(extension => "*" + extension).ToArray(),
        };
        var file = await _filePicker.OpenSingleFileAsync(t("file_picker.mario_kart"), [fileType]);
        if (!string.IsNullOrEmpty(file))
            ShowGameFile(file);
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var file = e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrEmpty(file) || _busy)
            return;
        if (_step == Step.Game)
            ShowGameFile(file);
        else if (_step == Step.Mods)
            await AddModAsync(file);
    }

    private void ShowGameFile(string? file)
    {
        var check = string.IsNullOrWhiteSpace(file) ? null : _onboarding.CheckGameFile(file);
        _hasGame = check is { IsValid: true };
        // A wrong file leaves nothing picked, only the reason.
        _gameFile = _hasGame ? file : null;
        _isEuropean = check is { IsEuropean: true };

        GameTile.Classes.Set("Chosen", _hasGame);
        GameIcon.Data = Icon(_hasGame ? "CheckMark" : "FileImport");
        GameTileTitle.Text = _hasGame ? check!.Message : t("onboarding.game_pick");
        GameTileText.Text = _hasGame
            ? t("onboarding.game_change", new { file = _fileSystem.Path.GetFileName(file) })
            : t(
                "onboarding.game_drop",
                new
                {
                    formats = string.Join(
                        ", ",
                        _discImages.SupportedExtensions.Select(extension => extension.TrimStart('.').ToUpperInvariant())
                    ),
                }
            );
        GameErrorText.Text = check?.Message;
        GameErrorText.IsVisible = check is { IsValid: false };
        GameNoteText.Text = t("onboarding.game_not_europe");
        GameNoteText.IsVisible = check is { IsValid: true, IsEuropean: false };
        UpdateButtons();
    }

    #endregion

    #region Progress and finishing

    private void ShowProgress(int percent, string message)
    {
        StepProgressBar.Value = Math.Clamp(percent, 0, 100);
        StepProgressText.Text = message;
    }

    private static bool IsKnownWarning(OperationError? error) =>
        error?.MessageTranslation is >= (MessageTranslation)1000 and < MessageTranslation.Error_StanderdError;

    private void ShowStepError(string message, OperationError? error)
    {
        if (IsKnownWarning(error))
            message = MessageTranslationHelper.GetTranslationText(error!.MessageTranslation!.Value).Item2 ?? message;
        StepErrorText.Text = message;
        StepErrorText.IsVisible = true;
        StepRetryButton.IsVisible = true;
        SelectOwnInsteadButton.IsVisible = true;
    }

    private void StepRetry_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        StartInstall(InstallManagedDolphinAsync);
    }

    private void Finish(OperationResult result)
    {
        if (result.IsFailure)
        {
            _logger.LogError("Finishing the onboarding failed: {Message}", result.Error.Message);
            return;
        }

        _navigation.IsLocked = false;
        _navigation.NavigateAway(typeof(ModPacksPage));
        ViewUtils.GetLayout().UpdateCurrentProfile();
    }

    #endregion

    // The first step is shown before the page is in the window, where it could find them by itself.
    private static Geometry? Icon(string key) => Application.Current?.FindResource(key) as Geometry;
}
