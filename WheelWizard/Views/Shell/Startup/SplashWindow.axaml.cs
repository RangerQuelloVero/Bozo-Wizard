using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;

namespace WheelWizard.Views.Shell.Startup;

/// <summary>A medallion with the logo that turns while the launcher starts.</summary>
public partial class SplashWindow : Window
{
    private static readonly TimeSpan Turn = TimeSpan.FromSeconds(1.6);

    // The coin is drawn as a stack of discs behind its face, which give it a side to show while it turns.
    private const int EdgeDiscs = 12;
    private const double Thickness = 18;
    private const int Steps = 48;

    // A null depth stands for the face; Light says how dark the layer is at a point of the turn.
    private readonly List<(Control Control, double? Depth, Func<double, double, double>? Light)> _layers = [];
    private readonly List<(CompositionVisual Visual, CompositionAnimationGroup Motion)> _motions = [];
    private Stopwatch? _shownFor;

    public SplashWindow()
    {
        AvaloniaXamlLoader.Load(this);
        // Linux's managed decoration border surrounds even this undecorated transparent window.
        if (OperatingSystem.IsLinux())
            WindowDecorationsTheme = null;

        var coin = this.FindControl<Grid>("Entrance")!;
        var face = this.FindControl<Image>("Coin")!;
        for (var i = 0; i < EdgeDiscs; i++)
        {
            var disc = new Ellipse
            {
                Margin = new Thickness(1),
                // Lit from above, so the side of the coin looks round.
                Fill = i % 2 == 0 ? Gradient(false, "#C99A1E", "#5C3F05") : Gradient(false, "#E0AD27", "#6E4B07"),
            };
            coin.Children.Insert(i, disc);
            _layers.Add((disc, Thickness * ((double)i / (EdgeDiscs - 1) - 0.5), null));
        }
        // The face is at whichever side of the coin is toward the player.
        _layers.Add((face, null, null));
        // Shadows on the face tell which side of it is going away. The first darkens all of it as it turns aside.
        AddShade(coin, Gradient(true, "#FF000000", "#FF000000"), (_, cos) => 0.35 * (1 - Math.Abs(cos)));
        AddShade(coin, Gradient(true, "#00000000", "#FF000000"), (sin, cos) => sin * cos > 0 ? 0.7 * Math.Abs(sin) : 0);
        AddShade(coin, Gradient(true, "#FF000000", "#00000000"), (sin, cos) => sin * cos < 0 ? 0.7 * Math.Abs(sin) : 0);
    }

    private void AddShade(Grid coin, IBrush fill, Func<double, double, double> light)
    {
        var shade = new Ellipse { Fill = fill, Opacity = 0 };
        coin.Children.Add(shade);
        _layers.Add((shade, null, light));
    }

    private static LinearGradientBrush Gradient(bool across, string from, string to) =>
        new()
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(across ? 1 : 0, across ? 0 : 1, RelativeUnit.Relative),
            GradientStops = { new(Color.Parse(from), 0), new(Color.Parse(to), 1) },
        };

    /// <summary>Waits until the coin has turned once, so that a quick start still shows it.</summary>
    public Task FirstTurnAsync(CancellationToken cancellationToken)
    {
        var left = _shownFor is null ? TimeSpan.Zero : Turn - _shownFor.Elapsed;
        return left > TimeSpan.Zero ? Task.Delay(left, cancellationToken) : Task.CompletedTask;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_motions.Count > 0)
            return;
        UpdateLayout();
        var entrance = this.FindControl<Grid>("Entrance")!;
        if (ElementComposition.GetElementVisual(entrance) is not { } whole)
            return;
        var compositor = whole.Compositor;

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        fade.Duration = TimeSpan.FromMilliseconds(180);
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, new CubicEaseOut());
        var appear = compositor.CreateAnimationGroup();
        appear.Add(fade);
        Start(whole, appear);

        foreach (var (control, depth, light) in _layers)
        {
            if (ElementComposition.GetElementVisual(control) is { } visual)
                Start(visual, Spin(compositor, control, depth, light));
        }
        var shadow = this.FindControl<Ellipse>("Shadow")!;
        if (ElementComposition.GetElementVisual(shadow) is { } below)
            Start(below, Narrow(compositor, shadow));
        _shownFor = Stopwatch.StartNew();
    }

    /// <summary>A turn around the upright axis, without ever showing the logo mirrored.</summary>
    private static CompositionAnimationGroup Spin(
        Compositor compositor,
        Control control,
        double? depth,
        Func<double, double, double>? light
    )
    {
        var linear = new LinearEasing();
        var scale = compositor.CreateVector3DKeyFrameAnimation();
        scale.Target = "Scale";
        var shift = compositor.CreateVector3DKeyFrameAnimation();
        shift.Target = "Translation";
        for (var step = 0; step <= Steps; step++)
        {
            var (sin, cos) = Math.SinCos(Math.Tau * step / Steps);
            var at = (float)step / Steps;
            var z = depth ?? (cos >= 0 ? Thickness : -Thickness) / 2;
            scale.InsertKeyFrame(at, new Vector3D(Math.Max(Math.Abs(cos), 0.02), 1, 1), linear);
            shift.InsertKeyFrame(at, new Vector3D(z * sin, 0, 0), linear);
        }
        scale.Duration = shift.Duration = Turn;
        scale.IterationBehavior = shift.IterationBehavior = AnimationIterationBehavior.Forever;

        var visual = ElementComposition.GetElementVisual(control)!;
        visual.CenterPoint = new Vector3D(control.Bounds.Width / 2, control.Bounds.Height / 2, 0);
        var motion = compositor.CreateAnimationGroup();
        motion.Add(scale);
        motion.Add(shift);
        if (light is not null)
        {
            var shade = compositor.CreateScalarKeyFrameAnimation();
            shade.Target = "Opacity";
            for (var step = 0; step <= Steps; step++)
            {
                var (sin, cos) = Math.SinCos(Math.Tau * step / Steps);
                shade.InsertKeyFrame((float)step / Steps, (float)light(sin, cos), linear);
            }
            shade.Duration = Turn;
            shade.IterationBehavior = AnimationIterationBehavior.Forever;
            motion.Add(shade);
        }
        return motion;
    }

    /// <summary>The shadow below is as wide as the coin looks.</summary>
    private static CompositionAnimationGroup Narrow(Compositor compositor, Control shadow)
    {
        var linear = new LinearEasing();
        var scale = compositor.CreateVector3DKeyFrameAnimation();
        scale.Target = "Scale";
        for (var step = 0; step <= Steps; step++)
        {
            var width = 0.35 + 0.65 * Math.Abs(Math.Cos(Math.Tau * step / Steps));
            scale.InsertKeyFrame((float)step / Steps, new Vector3D(width, 1, 1), linear);
        }
        scale.Duration = Turn;
        scale.IterationBehavior = AnimationIterationBehavior.Forever;

        var visual = ElementComposition.GetElementVisual(shadow)!;
        visual.CenterPoint = new Vector3D(shadow.Bounds.Width / 2, shadow.Bounds.Height / 2, 0);
        var motion = compositor.CreateAnimationGroup();
        motion.Add(scale);
        return motion;
    }

    // One render-thread start: UI initialization cannot pause or restart this motion.
    private void Start(CompositionVisual visual, CompositionAnimationGroup motion)
    {
        _motions.Add((visual, motion));
        visual.StartAnimationGroup(motion);
    }

    protected override void OnClosed(EventArgs e)
    {
        foreach (var (visual, motion) in _motions)
            visual.StopAnimationGroup(motion);
        base.OnClosed(e);
    }
}
