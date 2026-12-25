using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace WheelWizard.Views.Shell.Controls;

/// <summary>A string of Christmas lights hung over its whole width, softly twinkling.</summary>
public class FairyLights : Control
{
    public static readonly StyledProperty<bool> TwinkleProperty = AvaloniaProperty.Register<FairyLights, bool>(nameof(Twinkle), true);

    private const double LightGap = 26;
    private const int LightsPerSwag = 4;
    private const double Sag = 7;

    private static readonly IPen Wire = new Pen(new SolidColorBrush(Color.Parse("#6C7389")), 1).ToImmutable();
    private static readonly Color[] Colors =
    [
        Color.Parse("#FF6581"),
        Color.Parse("#FFD479"),
        Color.Parse("#34EAC5"),
        Color.Parse("#7CC4FF"),
    ];

    private readonly DispatcherTimer _timer;

    public FairyLights()
    {
        IsHitTestVisible = false;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) => InvalidateVisual();
    }

    /// <summary>False keeps every light steadily on.</summary>
    public bool Twinkle
    {
        get => GetValue(TwinkleProperty);
        set => SetValue(TwinkleProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateTimer(attached: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        UpdateTimer(attached: false);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TwinkleProperty && change.Property != IsVisibleProperty)
            return;
        UpdateTimer(TopLevel.GetTopLevel(this) is not null);
        InvalidateVisual();
    }

    private void UpdateTimer(bool attached) => _timer.IsEnabled = attached && IsVisible && Twinkle;

    public override void Render(DrawingContext context)
    {
        var swags = Math.Max(1, (int)Math.Round(Bounds.Width / (LightGap * LightsPerSwag)));
        var swagWidth = Bounds.Width / swags;
        var wire = new StreamGeometry();
        using (var path = wire.Open())
        {
            path.BeginFigure(new Point(0, 0), false);
            for (var i = 0; i < swags; i++)
                path.QuadraticBezierTo(new Point((i + 0.5) * swagWidth, Sag * 2), new Point((i + 1) * swagWidth, 0));
            path.EndFigure(false);
        }

        context.DrawGeometry(null, Wire, wire);

        var seconds = Environment.TickCount64 / 1000d;
        for (var i = 0; i < swags * LightsPerSwag; i++)
        {
            var along = (i % LightsPerSwag + 0.5) / LightsPerSwag;
            var bulb = new Point((i / LightsPerSwag + along) * swagWidth, 4 * Sag * along * (1 - along) + 3);
            var glow = Twinkle ? 0.7 + 0.3 * Math.Sin(seconds * 1.4 + i * 2.1) : 1;
            var color = Colors[i % Colors.Length];
            context.DrawEllipse(new SolidColorBrush(color, 0.18 * glow), null, bulb, 6, 6);
            context.DrawEllipse(new SolidColorBrush(color, 0.35 + 0.65 * glow), null, bulb, 2.2, 3);
        }
    }
}
