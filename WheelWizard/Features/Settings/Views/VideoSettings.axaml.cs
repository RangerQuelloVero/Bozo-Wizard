using Avalonia.Controls;
using Avalonia.Interactivity;
using WheelWizard.Emulators;
using WheelWizard.ModPacks.Views;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Components;
using WheelWizard.Views.Shell.Navigation;

namespace WheelWizard.Settings.Views;

public partial class VideoSettings : UserControl
{
    private static readonly string[] ResolutionOptions =
    [
        "1x (640x528)",
        "2x (1280x1056)",
        "3x (1920x1584)",
        "4x (2560x2112)",
        "5x (3200x2640)",
        "6x (3840x3168)",
        "7x (4480x3696)",
        "8x (5120x4224)",
    ];

    private readonly bool _settingsAreDisabled;

    private ISettingsManager SettingsService { get; }
    private readonly IDolphinTuning _dolphin;

    private readonly IGamepadDetector _gamepads;

    public VideoSettings(ISettingsManager settingsService, IPageFactory pages, IDolphinTuning dolphin, IGamepadDetector gamepads)
    {
        _gamepads = gamepads;
        SettingsService = settingsService;
        _dolphin = dolphin;
        InitializeComponent();
        _settingsAreDisabled = !SettingsService.PathsSetupCorrectly();
        DisabledWarningText.IsVisible = _settingsAreDisabled;
        VideoBorder.IsEnabled = !_settingsAreDisabled;
        NandHost.Content = pages.Create<NandSettings>();

        foreach (var resolution in ResolutionOptions)
            ResolutionDropdown.Items.Add(resolution);

        if (!_settingsAreDisabled)
            LoadSettings();
        ForceLoadSettings();
        BuildRecommended();
        BuildAdvanced();

        // Attach event handlers after loading settings to avoid unwanted triggers
        ResolutionDropdown.SelectionChanged += ResolutionDropdown_OnSelectionChanged;
        VSyncButton.IsCheckedChanged += VSync_OnClick;
        ShowFPSButton.IsCheckedChanged += ShowFPS_OnClick;
        RendererDropdown.SelectionChanged += RendererDropdown_OnSelectionChanged;
        DisableForce.IsCheckedChanged += ClickForceWiimote;
        LaunchWithDolphin.IsCheckedChanged += ClickLaunchWithDolphinWindow;
    }

    private void BuildRecommended()
    {
        var recommended = SettingRows.Button(t("emulator.recommended"), ActionButtonTone.Brand);
        recommended.Click += (_, _) => UseRecommended();
        RecommendedHost.Children.Add(recommended);
        RecommendedHost.Children.Add(SettingRows.Note(t("emulator.dolphin_note")));
        // The names of the controls are those of Windows.
        if (!OperatingSystem.IsWindows())
            return;
        var controller = SettingRows.Button(t("emulator.controller"), ActionButtonTone.Secondary);
        var result = SettingRows.Note(t("emulator.controller_note"));
        controller.Click += async (_, _) =>
        {
            controller.IsEnabled = false;
            await MapControllerAsync(result);
            controller.IsEnabled = true;
        };
        RecommendedHost.Children.Add(controller);
        RecommendedHost.Children.Add(result);
    }

    private async Task MapControllerAsync(TextBlock result)
    {
        var detected = await Task.Run(_gamepads.Detect);
        if (detected.IsFailure)
        {
            ModPackMessages.ShowIfFailed(detected);
            return;
        }
        if (detected.Value.Count == 0)
        {
            result.Text = t("emulator.controller_none");
            return;
        }
        var pad = detected.Value[0];
        var mapped = _dolphin.MapController(pad);
        ModPackMessages.ShowIfFailed(mapped);
        if (mapped.IsSuccess)
            result.Text = t("emulator.controller_done", new { controller = pad.Name });
    }

    private void BuildAdvanced()
    {
        AdvancedHost.Content = SettingRows.Advanced(
            [
                Switch("fullscreen", "Dolphin.ini", "Display", "Fullscreen", false),
                Choice(
                    "aspect",
                    "GFX.ini",
                    "Settings",
                    "AspectRatio",
                    [(t("emulator.automatic"), "0"), ("16:9", "1"), ("4:3", "2"), (t("emulator.stretch"), "3")],
                    "0"
                ),
                Choice(
                    "antialiasing",
                    "GFX.ini",
                    "Settings",
                    "MSAA",
                    [(t("emulator.off"), "0x00000001"), ("2x", "0x00000002"), ("4x", "0x00000004"), ("8x", "0x00000008")],
                    "0x00000001"
                ),
                Choice(
                    "anisotropy",
                    "GFX.ini",
                    "Enhancements",
                    "MaxAnisotropy",
                    [("1x", "0"), ("2x", "1"), ("4x", "2"), ("8x", "3"), ("16x", "4")],
                    "0"
                ),
                Choice(
                    "shaders",
                    "GFX.ini",
                    "Settings",
                    "ShaderCompilationMode",
                    [
                        (t("emulator.shaders_sync"), "0"),
                        (t("emulator.shaders_uber"), "1"),
                        (t("emulator.shaders_hybrid"), "2"),
                        (t("emulator.shaders_skip"), "3"),
                    ],
                    "0"
                ),
                Switch("shaders_before", "GFX.ini", "Settings", "WaitForShadersBeforeStarting", false),
                Switch("dual_core", "Dolphin.ini", "Core", "CPUThread", true),
                Choice(
                    "volume",
                    "Dolphin.ini",
                    "DSP",
                    "Volume",
                    Enumerable.Range(0, 11).Select(step => ($"{step * 10}%", $"{step * 10}")).ToArray(),
                    "100"
                ),
            ]
        );
    }

    private Border Choice(string name, string file, string section, string key, IReadOnlyList<(string, string)> options, string fallback) =>
        SettingRows.Choice(
            t($"emulator.{name}"),
            null,
            options,
            _dolphin.Get(file, section, key) ?? fallback,
            value => ModPackMessages.ShowIfFailed(_dolphin.Set(file, section, key, value))
        );

    private Border Switch(string name, string file, string section, string key, bool fallback) =>
        SettingRows.Switch(
            t($"emulator.{name}"),
            null,
            _dolphin.Get(file, section, key) is { } value ? value.Equals("True", StringComparison.OrdinalIgnoreCase) : fallback,
            on => ModPackMessages.ShowIfFailed(_dolphin.Set(file, section, key, on ? "True" : "False"))
        );

    /// <summary>What plays well on most PCs, with the picture as sharp as the screen can show.</summary>
    private void UseRecommended()
    {
        var height = TopLevel.GetTopLevel(this)?.Screens?.Primary?.Bounds.Height ?? 1080;
        // Dolphin's 2x is 720p, 3x 1080p, 4x 1440p and 6x 4K.
        var resolution = height switch
        {
            <= 800 => 2,
            <= 1200 => 3,
            <= 1600 => 4,
            _ => 6,
        };
        ResolutionDropdown.SelectedIndex = resolution - 1;
        VSyncButton.IsChecked = false;
        RendererDropdown.SelectedItem = RendererLabel(SettingValues.GFXRenderers.Keys.First());
        (string File, string Section, string Key, string Value)[] values =
        [
            ("Dolphin.ini", "Display", "Fullscreen", "True"),
            ("Dolphin.ini", "Core", "CPUThread", "True"),
            ("GFX.ini", "Settings", "ShaderCompilationMode", "2"),
            ("GFX.ini", "Settings", "WaitForShadersBeforeStarting", "True"),
            ("GFX.ini", "Settings", "MSAA", "0x00000002"),
            ("GFX.ini", "Settings", "SSAA", "False"),
        ];
        foreach (var (file, section, key, value) in values)
        {
            var saved = _dolphin.Set(file, section, key, value);
            ModPackMessages.ShowIfFailed(saved);
            if (saved.IsFailure)
                break;
        }
        BuildAdvanced();
    }

    private void ClickForceWiimote(object? sender, RoutedEventArgs e)
    {
        SettingsEditing.Set(SettingsService, SettingsService.FORCE_WIIMOTE, DisableForce.IsChecked == true);
    }

    private void ClickLaunchWithDolphinWindow(object? sender, RoutedEventArgs e)
    {
        SettingsEditing.Set(SettingsService, SettingsService.LAUNCH_WITH_DOLPHIN, LaunchWithDolphin.IsChecked == true);
    }

    private void LoadSettings()
    {
        // Load settings that are enabled for editing
        VSyncButton.IsChecked = SettingsService.Get<bool>(SettingsService.VSYNC);
        ShowFPSButton.IsChecked = SettingsService.Get<bool>(SettingsService.SHOW_FPS);
        DisableForce.IsChecked = SettingsService.Get<bool>(SettingsService.FORCE_WIIMOTE);
        LaunchWithDolphin.IsChecked = SettingsService.Get<bool>(SettingsService.LAUNCH_WITH_DOLPHIN);

        var resolution = SettingsService.Get<int>(SettingsService.INTERNAL_RESOLUTION);
        ResolutionDropdown.SelectedIndex = resolution is >= 1 and <= 8 ? resolution - 1 : -1;
    }

    private void ForceLoadSettings()
    {
        // Load settings that always display, regardless of editing being enabled
        foreach (var renderer in SettingValues.GFXRenderers.Keys)
        {
            RendererDropdown.Items.Add(RendererLabel(renderer));
        }

        var currentRenderer = SettingsService.Get<string>(SettingsService.GFX_BACKEND);
        var renderDisplayName = SettingValues.GFXRenderers.FirstOrDefault(x => x.Value == currentRenderer).Key;
        if (renderDisplayName != null)
        {
            RendererDropdown.SelectedItem = RendererLabel(renderDisplayName);
        }
    }

    private static string RendererLabel(string renderer) =>
        renderer == SettingValues.GFXRenderers.Keys.First() ? $"{renderer} ({t("state.default")})" : renderer;

    private void ResolutionDropdown_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ResolutionDropdown.SelectedIndex >= 0)
            SettingsEditing.Set(SettingsService, SettingsService.INTERNAL_RESOLUTION, ResolutionDropdown.SelectedIndex + 1);
    }

    private void VSync_OnClick(object? sender, RoutedEventArgs e)
    {
        SettingsEditing.Set(SettingsService, SettingsService.VSYNC, VSyncButton.IsChecked == true);
    }

    private void ShowFPS_OnClick(object? sender, RoutedEventArgs e)
    {
        SettingsEditing.Set(SettingsService, SettingsService.SHOW_FPS, ShowFPSButton.IsChecked == true);
    }

    private void RendererDropdown_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var selectedDisplayName = RendererDropdown.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(selectedDisplayName))
            return;

        var actualValue = SettingValues.GFXRenderers.FirstOrDefault(x => RendererLabel(x.Key) == selectedDisplayName).Value;
        if (actualValue != null)
        {
            SettingsEditing.Set(SettingsService, SettingsService.GFX_BACKEND, actualValue);
        }
        else
        {
            MessageTranslationHelper.ShowMessage(
                MessageTranslation.Warning_UnkownRendererSelected,
                null,
                new { renderer = selectedDisplayName }
            );
        }
    }
}
