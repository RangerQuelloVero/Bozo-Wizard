using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Serilog;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Views.Components;

namespace WheelWizard.Diagnostics;

/// <summary>Notes in the log what was done, so that a problem someone reports can be followed step by step.</summary>
public static class ActivityLog
{
    private static bool _watchingClicks;

    /// <summary>Every button, tick and choice clicked anywhere in the app.</summary>
    public static void WatchClicks()
    {
        if (_watchingClicks)
            return;
        _watchingClicks = true;
        Button.ClickEvent.AddClassHandler<Button>(
            (button, e) =>
            {
                // The click of one inside another comes by here twice.
                if (!ReferenceEquals(e.Source, button))
                    return;
                Log.Information(
                    "Click {Control} \"{Text}\" {Checked} {About}",
                    button.Name ?? button.GetType().Name,
                    button is ActionButton action ? action.Text : button.Content as string,
                    button is ToggleButton toggle ? $"checked={toggle.IsChecked}" : "",
                    About(button.DataContext)
                );
            },
            RoutingStrategies.Bubble,
            handledEventsToo: true
        );
    }

    public static IDisposable WatchSettings(ISettingsSignalBus settings) => settings.Subscribe(signal => Changed(signal.Setting));

    private static void Changed(Setting setting)
    {
        // What tells one PC or console from another is nobody's business.
        if (setting.Name.Contains("mac", StringComparison.OrdinalIgnoreCase))
            return;
        Log.Information("Setting {Name} is now {Value}", setting.Name, setting.GetType().GetProperty("Value")?.GetValue(setting));
    }

    // What a row is about, such as a mod or a download. Not the people in a list.
    private static object? About(object? context) =>
        context?.GetType() is { } type ? (type.GetProperty("Id") ?? type.GetProperty("Title"))?.GetValue(context) : null;
}
