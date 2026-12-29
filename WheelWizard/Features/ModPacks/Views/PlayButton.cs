using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace WheelWizard.ModPacks.Views;

public enum PlayState
{
    Ready,
    Starting,
    Running,

    /// <summary>The WiiCompiled version has to be made first.</summary>
    Compilable,

    /// <summary>Not installed yet: pressing it installs the mod.</summary>
    Installable,

    /// <summary>Installing the mod or Dolphin, or making the WiiCompiled version.</summary>
    Installing,

    /// <summary>A newer version has to be got or made: pressing it does that.</summary>
    Updatable,
}

/// <summary>
/// The one large slanted shape of a page. It fills up while the game starts or the mod is installed, and turns black while it runs, during which it
/// cannot be pressed.
/// </summary>
[PseudoClasses(":starting", ":running", ":installing")]
public class PlayButton : Button
{
    public static readonly StyledProperty<PlayState> StateProperty = AvaloniaProperty.Register<PlayButton, PlayState>(nameof(State));

    public static readonly StyledProperty<int?> PercentageProperty = AvaloniaProperty.Register<PlayButton, int?>(nameof(Percentage));

    /// <summary>How much of the mod is downloaded, or null when that is done.</summary>
    public int? Percentage
    {
        get => GetValue(PercentageProperty);
        set => SetValue(PercentageProperty, value);
    }

    public PlayState State
    {
        get => GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    private Border? _download;

    public PlayButton() => UpdateState();

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _download = e.NameScope.Find<Border>("PART_Download");
        UpdateState();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StateProperty || change.Property == PercentageProperty)
            UpdateState();
    }

    private void UpdateState()
    {
        PseudoClasses.Set(":starting", State == PlayState.Starting);
        PseudoClasses.Set(":running", State == PlayState.Running);
        PseudoClasses.Set(":installing", State == PlayState.Installing);
        if (_download != null)
            _download.RenderTransform = new ScaleTransform((Percentage ?? 100) / 100d, 1);
        Content = State switch
        {
            PlayState.Starting => t("mod_packs.starting"),
            PlayState.Running => t("mod_packs.running"),
            PlayState.Compilable => t("mod_packs.wiicompiled.build"),
            PlayState.Updatable => t("action.update"),
            PlayState.Installable => t("mod_packs.native.install"),
            PlayState.Installing => Percentage is { } percentage ? $"{percentage}%" : t("mod_packs.installing"),
            _ => t("action.play"),
        };
    }

    protected override void OnClick()
    {
        if (State is PlayState.Ready or PlayState.Compilable or PlayState.Installable or PlayState.Updatable)
            base.OnClick();
    }
}
