using Avalonia.Controls;
using Avalonia.Media;

namespace WheelWizard.Views;

/// <summary>
/// The dark theme: the colours of Constants.axaml with paper and ink the other way around. It is the last of the
/// app's dictionaries, so it wins over the light ones when it has anything in it. The styles read their colours
/// once while they load, so <see cref="IsOn"/> has to be set before that, and changing it takes a restart.
/// </summary>
public sealed class DarkPalette : ResourceDictionary
{
    public static bool IsOn { get; set; }

    private static readonly (string Key, string Color)[] Palette =
    [
        ("Neutral50", "#F4F5F7"),
        ("Neutral100", "#E6E8EC"),
        ("Neutral200", "#D3D6DD"),
        ("Neutral300", "#C6CAD2"),
        ("Neutral400", "#ADB2BD"),
        ("Neutral500", "#959BA7"),
        ("Neutral600", "#7C828E"),
        ("Neutral700", "#444854"),
        ("Neutral800", "#2C2F37"),
        ("Neutral900", "#22242A"),
        ("Neutral950", "#17181C"),
        ("Brand50", "#17181C"),
        ("Brand100", "#2C2F37"),
        ("Brand200", "#C6CAD2"),
        ("Brand300", "#F4F5F7"),
        ("Brand400", "#F4F5F7"),
        ("Brand500", "#F4F5F7"),
        ("Brand600", "#F4F5F7"),
        ("Brand700", "#D3D6DD"),
        ("Brand800", "#C6CAD2"),
        ("Brand900", "#F4F5F7"),
        ("Brand950", "#FFFFFF"),
        ("Danger300", "#FF7A8F"),
        ("Danger400", "#E8455E"),
        ("Danger500", "#E8455E"),
        ("Danger700", "#FF7A8F"),
        ("Warning300", "#F4C430"),
        ("Warning400", "#F4C430"),
        ("Blue300", "#5AA9F5"),
        ("Blue600", "#5AA9F5"),
        ("StatusSuccess", "#4CC985"),
        ("StatusWarning", "#F4C430"),
        ("StatusDanger", "#FF7A8F"),
        ("StatusInfo", "#5AB8E8"),
        ("StatusSpecial", "#B995E8"),
    ];

    // The brushes of Constants.axaml took their colour from their own file, so each is made again.
    private static readonly (string Key, string Color)[] Brushes =
    [
        ("BackgroundColor", "Neutral950"),
        ("FrameColor", "Neutral950"),
        ("BackgroundLineColor", "Neutral700"),
        ("BodyTextColor", "Neutral300"),
        ("TitleTextColor", "Neutral50"),
        ("TitleIconColor", "Neutral500"),
        ("TitleTextHoverColor", "Neutral400"),
        ("FormFieldLabelColor", "Neutral300"),
        ("IntenseTitleColor", "Neutral50"),
        ("ButtonBackground", "Neutral800"),
        ("ButtonForeground", "Neutral300"),
        ("ButtonPointerOverBackground", "Neutral700"),
        ("ButtonPointerOverForeground", "Neutral300"),
        ("ButtonPressedBackground", "Neutral600"),
        ("ButtonPressedForeground", "Neutral300"),
        ("ButtonDisabledBackground", "Neutral800"),
        ("ButtonDisabledForeground", "Neutral600"),
    ];

    public DarkPalette()
    {
        if (!IsOn)
            return;
        foreach (var (key, color) in Palette)
            this[key] = Color.Parse(color);
        foreach (var (key, color) in Brushes)
            this[key] = new SolidColorBrush((Color)this[color]!);
    }
}
