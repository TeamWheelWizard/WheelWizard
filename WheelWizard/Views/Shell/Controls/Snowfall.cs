using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace WheelWizard.Views.Shell.Controls;

/// <summary>Snow drifting down over whatever is behind it. Purely decoration: it never takes pointer input.</summary>
public class Snowfall : Control
{
    private const int FlakeCount = 55;

    private readonly record struct Flake(double X, double Start, double Radius, double Speed, double Sway, double SwaySpeed, IBrush Brush);

    private readonly Flake[] _flakes = new Flake[FlakeCount];
    private TimeSpan _time;
    private bool _running;

    public Snowfall()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        for (var i = 0; i < _flakes.Length; i++)
        {
            // Near flakes are bigger, faster and brighter.
            var near = Random.Shared.NextDouble();
            _flakes[i] = new Flake(
                X: Random.Shared.NextDouble(),
                Start: Random.Shared.NextDouble(),
                Radius: 1 + near * 2.2,
                Speed: 22 + near * 38,
                Sway: 6 + Random.Shared.NextDouble() * 14,
                SwaySpeed: 0.3 + Random.Shared.NextDouble() * 0.6,
                Brush: new SolidColorBrush(Colors.White, 0.2 + near * 0.5).ToImmutable()
            );
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _running = false;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty)
            Start();
    }

    private void Start()
    {
        if (_running || !IsVisible || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;
        _running = true;
        topLevel.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan time)
    {
        if (!_running || !IsVisible || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            _running = false;
            return;
        }

        _time = time;
        InvalidateVisual();
        topLevel.RequestAnimationFrame(OnFrame);
    }

    public override void Render(DrawingContext context)
    {
        var seconds = _time.TotalSeconds;
        foreach (var flake in _flakes)
        {
            var fall = Bounds.Height + flake.Radius * 2;
            var y = (flake.Start * fall + seconds * flake.Speed) % fall - flake.Radius;
            var x = flake.X * Bounds.Width + Math.Sin(seconds * flake.SwaySpeed + flake.Start * Math.Tau) * flake.Sway;
            context.DrawEllipse(flake.Brush, null, new Point(x, y), flake.Radius, flake.Radius);
        }
    }
}
