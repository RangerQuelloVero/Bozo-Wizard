using Avalonia.Controls;
using Avalonia.Interactivity;
using WheelWizard.ApplicationData;
using WheelWizard.ModPacks.Views;
using WheelWizard.Uninstall;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;

namespace WheelWizard.Settings.Views;

/// <summary>Removes the mods, also the settings, or everything.</summary>
public partial class UninstallSettings : UserControl
{
    private readonly IUninstallService _uninstall;
    private readonly IApplicationDataLocation _data;
    private int _measure;

    public UninstallSettings(IUninstallService uninstall, IApplicationDataLocation data)
    {
        _uninstall = uninstall;
        _data = data;
        InitializeComponent();
        EverythingText.Text = t(uninstall.CanRemoveProgram ? "uninstall.everything_extra" : "uninstall.everything_extra_files");
        ShowSizes();
    }

    private bool KeepsSaves => KeepSaves.IsChecked == true;

    private void KeepSaves_OnChanged(object? sender, RoutedEventArgs e)
    {
        if (_uninstall != null!)
            ShowSizes();
    }

    /// <summary>Compiled games have thousands of files, so this can take a moment.</summary>
    private async void ShowSizes()
    {
        var measure = ++_measure;
        var keep = KeepsSaves;
        (UninstallLevel Level, TextBlock Text)[] rows =
        [
            (UninstallLevel.Mods, ModsSize),
            (UninstallLevel.Settings, SettingsSize),
            (UninstallLevel.Everything, EverythingSize),
        ];
        try
        {
            var sizes = await Task.Run(() => rows.Select(row => _uninstall.GetSize(row.Level, keep)).ToArray());
            if (measure != _measure)
                return;
            for (var i = 0; i < rows.Length; i++)
                rows[i].Text.Text = t("uninstall.frees", new { size = Describe(sizes[i]) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only a hint.
        }
    }

    private static string Describe(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.#} GB" : $"{bytes / 1e6:0} MB";

    private async void Mods_OnClick(object? sender, RoutedEventArgs e) => await RunAsync(UninstallLevel.Mods);

    private async void Settings_OnClick(object? sender, RoutedEventArgs e) => await RunAsync(UninstallLevel.Settings);

    private async void Everything_OnClick(object? sender, RoutedEventArgs e) => await RunAsync(UninstallLevel.Everything);

    private async Task RunAsync(UninstallLevel level)
    {
        var keep = KeepsSaves;
        var (question, action) = level switch
        {
            UninstallLevel.Mods => ("uninstall.mods_question", "uninstall.action"),
            UninstallLevel.Settings => ("uninstall.settings_question", "uninstall.action"),
            _ => ("uninstall.everything_question", "uninstall.everything_action"),
        };
        var saves = keep ? t("uninstall.saves_stay", new { folder = _data.DirectoryPath }) : t("uninstall.saves_go");
        var confirmed = await new YesNoWindow()
            .SetMainText(t(question))
            .SetExtraText(saves)
            .SetButtonText(t(action), t("action.cancel"))
            .SetButtonTones(ActionButtonTone.Danger, ActionButtonTone.Secondary)
            .AwaitAnswer();
        if (!confirmed)
            return;

        IsEnabled = false;
        var result = await Task.Run(() => _uninstall.Run(level, keep));
        IsEnabled = true;
        ModPackMessages.ShowIfFailed(result);
        ShowSizes();
    }
}
