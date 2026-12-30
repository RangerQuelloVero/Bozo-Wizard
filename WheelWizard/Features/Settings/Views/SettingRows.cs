using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WheelWizard.Views.Components;

namespace WheelWizard.Settings.Views;

/// <summary>The rows of the settings of the emulators, which are too many and too alike to write out one by one.</summary>
internal static class SettingRows
{
    public static Border Choice(
        string title,
        string? note,
        IReadOnlyList<(string Label, string Value)> options,
        string current,
        Action<string> choose
    )
    {
        var dropdown = new Dropdown { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        foreach (var option in options)
            dropdown.Items.Add(option.Label);
        dropdown.SelectedIndex = options.ToList().FindIndex(option => Same(option.Value, current));
        dropdown.SelectionChanged += (_, _) =>
        {
            if (dropdown.SelectedIndex >= 0)
                choose(options[dropdown.SelectedIndex].Value);
        };
        return Row(title, note, dropdown);
    }

    public static Border Switch(string title, string? note, bool current, Action<bool> choose)
    {
        var toggle = new ToggleCheckBox
        {
            Variant = ToggleVariant.Switch,
            IsChecked = current,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        toggle.IsCheckedChanged += (_, _) => choose(toggle.IsChecked == true);
        return Row(title, note, toggle);
    }

    /// <summary>A button that shows and hides what is rarely needed.</summary>
    public static StackPanel Advanced(IEnumerable<Control> rows)
    {
        var list = new StackPanel { Spacing = 4, IsVisible = false };
        list.Children.AddRange(rows);
        var button = Button(t("emulator.advanced"), ActionButtonTone.Secondary);
        button.Click += (_, _) => list.IsVisible = !list.IsVisible;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.AddRange([button, list]);
        return panel;
    }

    public static ActionButton Button(string text, ActionButtonTone tone) =>
        new()
        {
            Text = text,
            Tone = tone,
            Size = ButtonSize.Compact,
            HorizontalAlignment = HorizontalAlignment.Left,
        };

    public static TextBlock Note(string text) =>
        new()
        {
            Classes = { "TinyText" },
            Text = text,
            TextWrapping = TextWrapping.Wrap,
        };

    // Files hold the same number in more than one way, such as 2 and 2.0.
    private static bool Same(string option, string current) =>
        option.Equals(current, StringComparison.OrdinalIgnoreCase)
        || double.TryParse(option, CultureInfo.InvariantCulture, out var a)
            && double.TryParse(current, CultureInfo.InvariantCulture, out var b)
            && Math.Abs(a - b) < 0.001;

    private static Border Row(string title, string? note, Control control)
    {
        var texts = new StackPanel
        {
            Spacing = 3,
            Margin = new(0, 0, 16, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        texts.Children.Add(new FormFieldLabel { Text = title });
        if (note != null)
            texts.Children.Add(Note(note));
        Grid.SetColumn(control, 1);
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), MinHeight = 40 };
        grid.Children.AddRange([texts, control]);
        return new() { Classes = { "SettingsBlockStyle", "SettingsRowStyle", "SettingsRowSingle" }, Child = grid };
    }
}
