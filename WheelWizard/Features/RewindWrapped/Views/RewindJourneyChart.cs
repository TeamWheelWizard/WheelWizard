using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using WheelWizard.RewindWrapped.Domain;

namespace WheelWizard.RewindWrapped.Views;

/// <summary>
/// VR over the year as a line that draws itself from left to right while <see cref="Progress"/> goes up, with a
/// light on the highest point once the line gets there.
/// </summary>
public sealed class RewindJourneyChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<RewindPoint>?> PointsProperty = AvaloniaProperty.Register<
        RewindJourneyChart,
        IReadOnlyList<RewindPoint>?
    >(nameof(Points));

    public IReadOnlyList<RewindPoint>? Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<RewindJourneyChart, double>(
        nameof(Progress),
        1d
    );

    public double Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public static readonly StyledProperty<Color> AccentProperty = AvaloniaProperty.Register<RewindJourneyChart, Color>(
        nameof(Accent),
        Color.Parse("#34EAC5")
    );

    public Color Accent
    {
        get => GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    static RewindJourneyChart() => AffectsRender<RewindJourneyChart>(PointsProperty, ProgressProperty, AccentProperty);

    private const double Inset = 10;

    public override void Render(DrawingContext context)
    {
        if (Points is not { Count: > 1 } points || Bounds.Width <= Inset * 2 || Bounds.Height <= Inset * 2)
            return;

        var plot = new Rect(Bounds.Size).Deflate(Inset);
        var start = points[0].At;
        var span = Math.Max(1, (points[^1].At - start).TotalSeconds);
        var low = points.Min(point => point.Vr);
        var high = points.Max(point => point.Vr);
        var range = Math.Max(1, high - low);
        Point Place(RewindPoint point) =>
            new(
                plot.Left + (point.At - start).TotalSeconds / span * plot.Width,
                plot.Bottom - (point.Vr - low) / (double)range * plot.Height
            );

        // Faint guides at the bottom, middle and top.
        var guide = new Pen(new SolidColorBrush(Colors.White, 0.06), 1, new DashStyle([3, 4], 0));
        for (var i = 0; i <= 2; i++)
        {
            var y = plot.Bottom - plot.Height * i / 2;
            context.DrawLine(guide, new Point(plot.Left, y), new Point(plot.Right, y));
        }

        var placed = points.Select(Place).ToList();
        var progress = Math.Clamp(Progress, 0, 1);
        var reach = plot.Left + plot.Width * progress;

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var lineContext = line.Open())
        using (var areaContext = area.Open())
        {
            lineContext.BeginFigure(placed[0], false);
            areaContext.BeginFigure(new Point(placed[0].X, plot.Bottom), true);
            areaContext.LineTo(placed[0]);
            foreach (var point in placed.Skip(1))
            {
                lineContext.LineTo(point);
                areaContext.LineTo(point);
            }

            areaContext.LineTo(new Point(placed[^1].X, plot.Bottom));
            lineContext.EndFigure(false);
            areaContext.EndFigure(true);
        }

        var fill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(WithAlpha(Accent, 0x66), 0), new GradientStop(WithAlpha(Accent, 0), 1) },
        };
        var stroke = new Pen(new SolidColorBrush(Accent), 3, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        using (context.PushClip(new Rect(0, 0, reach, Bounds.Height)))
        {
            context.DrawGeometry(fill, null, area);
            context.DrawGeometry(null, stroke, line);
        }

        // The pen tip, where the line is being drawn.
        if (progress < 1 && LastBefore(placed, reach) is { } tip)
            context.DrawEllipse(new SolidColorBrush(Colors.White), null, tip, 4, 4);

        var peakIndex = points.Select((point, index) => (point.Vr, index)).MaxBy(entry => entry.Vr).index;
        var peak = placed[peakIndex];
        if (peak.X > reach)
            return;
        context.DrawEllipse(new SolidColorBrush(WithAlpha(Accent, 0x40)), null, peak, 13, 13);
        context.DrawEllipse(new SolidColorBrush(Colors.White), new Pen(new SolidColorBrush(Accent), 3), peak, 6, 6);
    }

    /// <summary>Where the line is at <paramref name="x"/>.</summary>
    private static Point? LastBefore(IReadOnlyList<Point> placed, double x)
    {
        for (var i = 1; i < placed.Count; i++)
        {
            if (placed[i].X < x)
                continue;
            var a = placed[i - 1];
            var b = placed[i];
            var t = b.X - a.X < 0.001 ? 1 : (x - a.X) / (b.X - a.X);
            return new Point(x, a.Y + (b.Y - a.Y) * t);
        }

        return null;
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
}
