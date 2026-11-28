using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Starlight.Events;

namespace Starlight.App;

/// <summary>
/// The orb at the centre of the canvas: a glowing core with two rings. It shows the voice state: slow and dim when idle,
/// a pulse with the microphone level while listening, faster rings while thinking or acting, and grey when paused.
/// Animations run only while the window shows it.
/// </summary>
internal sealed class OrbView : Grid
{
    private readonly Ellipse _core = new();
    private readonly Ellipse _dashed = new() { StrokeThickness = 1, StrokeDashArray = [4, 6] };
    private readonly Path _arc = new() { StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly RotateTransform _dashedTurn = new();
    private readonly RotateTransform _arcTurn = new();
    private readonly ScaleTransform _pulse = new(1, 1);
    private AssistantState _state = AssistantState.Idle;

    public OrbView(double size, bool rings = true)
    {
        Width = Height = size;
        var coreSize = rings ? size * 0.46 : size;
        _core.Width = _core.Height = coreSize;
        _core.RenderTransformOrigin = new Point(0.5, 0.5);
        _core.RenderTransform = _pulse;
        if (rings)
        {
            _dashed.Width = _dashed.Height = size;
            _dashed.RenderTransformOrigin = new Point(0.5, 0.5);
            _dashed.RenderTransform = _dashedTurn;
            var r = size * 0.36;
            var c = size / 2;
            _arc.Data = new PathGeometry([new PathFigure(new Point(c, c - r), [new ArcSegment(new Point(c + r, c), new Size(r, r), 0, false, SweepDirection.Clockwise, true)], false),
                new PathFigure(new Point(c, c + r), [new ArcSegment(new Point(c - r, c), new Size(r, r), 0, false, SweepDirection.Clockwise, true)], false)]);
            _arc.RenderTransformOrigin = new Point(0.5, 0.5);
            _arc.RenderTransform = _arcTurn;
            Children.Add(_dashed);
            Children.Add(_arc);
        }
        Children.Add(_core);
        IsHitTestVisible = false;
        Paint();
        // Subscribed only while on screen: the static event must not keep old tiles or closed windows alive.
        Loaded += (_, _) => { Theme.Changed -= Paint; Theme.Changed += Paint; Paint(); Animate(); };
        Unloaded += (_, _) => { Theme.Changed -= Paint; Stop(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Animate(); else Stop(); };
    }

    public void SetState(AssistantState state)
    {
        if (state == _state)
        {
            return;
        }
        _state = state;
        Paint();
        if (IsVisible)
        {
            Animate();
        }
    }

    /// <summary>Microphone level 0 to 1 while listening.</summary>
    public void SetLevel(double level)
    {
        if (_state != AssistantState.Listening)
        {
            return;
        }
        var s = 1 + Math.Clamp(level, 0, 1) * 0.25;
        _pulse.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _pulse.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _pulse.ScaleX = _pulse.ScaleY = s;
    }

    private bool Quiet => _state is AssistantState.Paused or AssistantState.Killed;

    private void Paint()
    {
        var p = Theme.Colours;
        var accent = Quiet ? Theme.ColorOf(p.Label) : Theme.ColorOf(p.Accent);
        var clear = accent;
        clear.A = 0;
        _core.Fill = new RadialGradientBrush(
        [
            new GradientStop(Colors.White, 0),
            new GradientStop(Colors.White, 0.12),
            new GradientStop(accent, 0.45),
            new GradientStop(clear, 1),
        ]);
        _core.Opacity = _state == AssistantState.Idle ? 0.85 : Quiet ? 0.5 : 1;
        _dashed.Stroke = new SolidColorBrush(Theme.ColorOf(Quiet ? p.Label : p.Accent, 0.35));
        _arc.Stroke = new SolidColorBrush(Theme.ColorOf(Quiet ? p.Label : p.Accent, 0.9));
    }

    private void Animate()
    {
        Stop();
        if (Quiet)
        {
            return;
        }
        var fast = _state is AssistantState.Thinking or AssistantState.Acting;
        Spin(_arcTurn, fast ? 1.6 : 7, clockwise: true);
        Spin(_dashedTurn, fast ? 6 : 24, clockwise: false);
        if (_state is AssistantState.Idle or AssistantState.Speaking or AssistantState.Asking or AssistantState.Thinking or AssistantState.Acting)
        {
            var breathe = new DoubleAnimation(1, _state == AssistantState.Speaking ? 1.12 : 1.05, TimeSpan.FromSeconds(_state == AssistantState.Speaking ? 0.4 : 1.5))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase(),
            };
            _pulse.BeginAnimation(ScaleTransform.ScaleXProperty, breathe);
            _pulse.BeginAnimation(ScaleTransform.ScaleYProperty, breathe);
        }
    }

    private static void Spin(RotateTransform t, double seconds, bool clockwise) =>
        t.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, clockwise ? 360 : -360, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever });

    private void Stop()
    {
        _arcTurn.BeginAnimation(RotateTransform.AngleProperty, null);
        _dashedTurn.BeginAnimation(RotateTransform.AngleProperty, null);
        _pulse.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _pulse.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }
}
