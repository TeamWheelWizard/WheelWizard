using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace WheelWizard.RewindWrapped.Views;

/// <summary>A ring that fills up to <see cref="Share"/> percent (clockwise from the top) as <see cref="Progress"/> goes up.</summary>
public sealed class RewindRing : Control
{
    public static readonly StyledProperty<double> ShareProperty = AvaloniaProperty.Register<RewindRing, double>(nameof(Share));

    public double Share
    {
        get => GetValue(ShareProperty);
        set => SetValue(ShareProperty, value);
    }

    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<RewindRing, double>(nameof(Progress), 1d);

    public double Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public static readonly StyledProperty<double> ThicknessProperty = AvaloniaProperty.Register<RewindRing, double>(nameof(Thickness), 14);

    public double Thickness
    {
        get => GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    public static readonly StyledProperty<Color> AccentProperty = AvaloniaProperty.Register<RewindRing, Color>(
        nameof(Accent),
        Color.Parse("#34EAC5")
    );

    public Color Accent
    {
        get => GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    static RewindRing() => AffectsRender<RewindRing>(ShareProperty, ProgressProperty, ThicknessProperty, AccentProperty);

    public override void Render(DrawingContext context)
    {
        var radius = Math.Min(Bounds.Width, Bounds.Height) / 2 - Thickness / 2;
        if (radius <= 0)
            return;

        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        context.DrawEllipse(null, new Pen(new SolidColorBrush(Colors.White, 0.08), Thickness), center, radius, radius);

        var sweep = Math.Clamp(Share / 100 * Math.Clamp(Progress, 0, 1), 0, 0.9999) * Math.PI * 2;
        if (sweep <= 0)
            return;
        Point On(double angle) => new(center.X + Math.Sin(angle) * radius, center.Y - Math.Cos(angle) * radius);

        var arc = new StreamGeometry();
        using (var geometry = arc.Open())
        {
            geometry.BeginFigure(On(0), false);
            geometry.ArcTo(On(sweep), new Size(radius, radius), 0, sweep > Math.PI, SweepDirection.Clockwise);
            geometry.EndFigure(false);
        }

        var light = Color.FromArgb(0x33, Accent.R, Accent.G, Accent.B);
        context.DrawGeometry(null, new Pen(new SolidColorBrush(light), Thickness + 10, lineCap: PenLineCap.Round), arc);
        context.DrawGeometry(null, new Pen(new SolidColorBrush(Accent), Thickness, lineCap: PenLineCap.Round), arc);
    }
}
