using Avalonia.Controls;
using WheelWizard.Emulators;
using WheelWizard.ModPacks.Views;
using WheelWizard.Views.Components;

namespace WheelWizard.Settings.Views;

public partial class WiiCompiledSettings : UserControl
{
    private readonly IWiiCompiledOptions _options;

    public WiiCompiledSettings(IWiiCompiledOptions options)
    {
        _options = options;
        InitializeComponent();
        Build();
    }

    private void Build()
    {
        Rows.Children.Clear();
        var recommended = SettingRows.Button(t("emulator.recommended"), ActionButtonTone.Brand);
        recommended.Click += (_, _) => UseRecommended();
        Rows.Children.Add(recommended);
        Rows.Children.Add(SettingRows.Note(t("emulator.wiicompiled_note")));

        (string, string)[] resolutions =
        [
            (t("emulator.automatic"), "0.0"),
            ("1x", "1.0"),
            ("1.5x", "1.5"),
            ("2x", "2.0"),
            ("3x (1080p)", "3.0"),
            ("4x (1440p)", "4.0"),
            ("6x (4K)", "6.0"),
            ("8x", "8.0"),
        ];
        Rows.Children.Add(Choice("resolution", "video", "resolution_multiplier", resolutions, "0.0"));
        Rows.Children.Add(
            Choice(
                "renderer",
                "video",
                "graphics_api",
                [(t("emulator.automatic"), "\"auto\""), ("DirectX 12", "\"d3d12\""), ("Vulkan", "\"vulkan\"")],
                "\"auto\""
            )
        );
        Rows.Children.Add(
            Choice(
                "display",
                "video",
                "display_mode",
                [
                    (t("emulator.windowed"), "\"windowed\""),
                    (t("emulator.borderless"), "\"borderless\""),
                    (t("emulator.exclusive"), "\"exclusive\""),
                ],
                "\"windowed\""
            )
        );
        Rows.Children.Add(Switch("vsync", "video", "vsync", false));
        Rows.Children.Add(Switch("fps", "video", "show_fps", false));

        (string, string)[] rates =
        [
            (t("emulator.off"), "0"),
            ("120 FPS", "120"),
            ("180 FPS", "180"),
            ("240 FPS", "240"),
            ("300 FPS", "300"),
            ("360 FPS", "360"),
        ];
        var volumes = Enumerable.Range(0, 11).Select(step => ($"{step * 10}%", step == 10 ? "1.0" : $"0.{step}")).ToArray();
        Rows.Children.Add(
            SettingRows.Advanced(
                [
                    Switch("widescreen", "video", "widescreen", true),
                    Switch("force_aspect", "video", "force_aspect", false),
                    Choice("interpolation", "video", "frame_interpolation_fps", rates, "0"),
                    Switch("skip_shaders", "video", "skip_unready_pipelines", false),
                    Switch("copy_filter", "video", "disable_copy_filter", false),
                    Choice("bloom", "video", "disabled_post_processing_paths", [(t("emulator.on"), "0"), (t("emulator.off"), "16")], "0"),
                    Switch("low_latency", "video", "late_tick_start", false),
                    Switch("rumble", "controller", "rumble", true),
                    Choice("volume", "audio", "volume", volumes, "1.0"),
                    Choice("music_volume", "audio", "music_volume", volumes, "1.0"),
                    Choice("effects_volume", "audio", "sound_effects_volume", volumes, "1.0"),
                    Choice("voices_volume", "audio", "voices_volume", volumes, "1.0"),
                ]
            )
        );
    }

    private Border Choice(string name, string section, string key, IReadOnlyList<(string, string)> options, string fallback) =>
        SettingRows.Choice(
            t($"emulator.{name}"),
            null,
            options,
            _options.Get(section, key) ?? fallback,
            value => Save((section, key, value))
        );

    private Border Switch(string name, string section, string key, bool fallback) =>
        SettingRows.Switch(
            t($"emulator.{name}"),
            null,
            _options.Get(section, key) is { } value ? value == "true" : fallback,
            on => Save((section, key, on ? "true" : "false"))
        );

    private void Save(params (string, string, string)[] values) => ModPackMessages.ShowIfFailed(_options.Set(values));

    private void UseRecommended()
    {
        Save(
            ("video", "resolution_multiplier", "0.0"),
            ("video", "graphics_api", "\"auto\""),
            ("video", "display_mode", "\"borderless\""),
            ("video", "vsync", "true"),
            ("video", "frame_interpolation_fps", "0"),
            ("video", "skip_unready_pipelines", "true"),
            ("video", "late_tick_start", "false")
        );
        Build();
    }
}
