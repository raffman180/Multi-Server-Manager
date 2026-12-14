using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Esm.Core;

namespace Esm.App.Views;

/// <summary>
/// The fire's level as a tall tube: cold ash when off, an ember while updating or starting, full flame
/// online, banked low while saving. The level moves with an exponential ease-out; online it breathes slowly.
/// </summary>
public sealed class FlameGauge : Border
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(ServerState), typeof(FlameGauge), new PropertyMetadata(ServerState.Offline, (d, _) => ((FlameGauge)d).Animate()));

    public ServerState State
    {
        get => (ServerState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    readonly Rectangle _fill;
    readonly ScaleTransform _scale = new(1, 0.04);
    readonly Rectangle _ash;

    public FlameGauge()
    {
        CornerRadius = new CornerRadius(28);
        Background = (Brush)Application.Current.FindResource("HairlineBrush");
        ClipToBounds = true;
        _ash = new Rectangle
        {
            Fill = (Brush)Application.Current.FindResource("CinderBrush"),
            Height = 10,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        _fill = new Rectangle
        {
            Fill = (Brush)Application.Current.FindResource("FlameFillBrush"),
            RenderTransformOrigin = new Point(0.5, 1),
            RenderTransform = _scale,
        };
        var grid = new Grid();
        grid.Children.Add(_ash);
        grid.Children.Add(_fill);
        Child = grid;
        Loaded += (_, _) => { ApplyClip(); Animate(); };
        SizeChanged += (_, _) => ApplyClip();
        AutomationPropertiesHelper();
    }

    void AutomationPropertiesHelper() => System.Windows.Automation.AutomationProperties.SetName(this, "Flame level");

    void ApplyClip()
    {
        // round the fill with the tube (Border does not clip children to its corners)
        Child.Clip = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), CornerRadius.TopLeft, CornerRadius.TopLeft);
    }

    static double LevelOf(ServerState s) => s switch
    {
        ServerState.Online => 0.86,
        ServerState.Starting => 0.42,
        ServerState.Updating => 0.24,
        ServerState.Stopping => 0.18,
        _ => 0.0,
    };

    void Animate()
    {
        var level = LevelOf(State);
        _fill.Opacity = State == ServerState.Offline ? 0 : 1;
        var motion = SystemParameters.ClientAreaAnimation && RenderCapability.Tier > 0;
        if (!motion)
        {
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _scale.ScaleY = Math.Max(level, 0.001);
            return;
        }

        var to = new DoubleAnimation(Math.Max(level, 0.001), TimeSpan.FromMilliseconds(State == ServerState.Online ? 900 : 650))
        {
            EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 },
        };
        if (State == ServerState.Online)
        {
            // after rising, breathe: a slow ±2 % flicker that never draws the eye away from the work
            to.Completed += (_, _) =>
            {
                if (State != ServerState.Online) return;
                var breathe = new DoubleAnimation(level - 0.02, level + 0.015, TimeSpan.FromSeconds(2.6))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                };
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, breathe, HandoffBehavior.SnapshotAndReplace);
            };
        }
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, to, HandoffBehavior.SnapshotAndReplace);
    }
}
