using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace WheelWizard.RewindWrapped.Views;

/// <summary>
/// A 24 hour clock (midnight at the top) with a bar for each hour of the day, as long as the races in it. The bars grow
/// out as <see cref="Progress"/> goes up, the busiest hour last and brightest.
/// </summary>
public sealed class RewindClockChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<int>?> ValuesProperty = AvaloniaProperty.Register<
        RewindClockChart,
        IReadOnlyList<int>?
    >(nameof(Values));

    public IReadOnlyList<int>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<RewindClockChart, double>(
        nameof(Progress),
        1d
    );

    public double Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public static readonly StyledProperty<Color> AccentProperty = AvaloniaProperty.Register<RewindClockChart, Color>(
        nameof(Accent),
        Color.Parse("#79BAFF")
    );

    public Color Accent
    {
        get => GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    static RewindClockChart() => AffectsRender<RewindClockChart>(ValuesProperty, ProgressProperty, AccentProperty);

    private static readonly Typeface LabelFace = new("avares://WheelWizard/Resources/Fonts/Roboto-Regular.ttf#Roboto");

    public override void Render(DrawingContext context)
    {
        if (Values is not { Count: 24 } values)
            return;

        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var outer = Math.Min(Bounds.Width, Bounds.Height) / 2 - 18;
        var inner = outer * 0.36;
        if (outer <= inner)
            return;

        var max = Math.Max(1, values.Max());
        var peak = values.Select((races, hour) => (races, hour)).MaxBy(entry => entry.races).hour;
        var progress = Math.Clamp(Progress, 0, 1);

        context.DrawEllipse(null, new Pen(new SolidColorBrush(Colors.White, 0.07), 1), center, outer, outer);
        context.DrawEllipse(
            new SolidColorBrush(WithAlpha(Accent, 0x14)),
            new Pen(new SolidColorBrush(Colors.White, 0.1), 1),
            center,
            inner - 6,
            inner - 6
        );

        for (var hour = 0; hour < 24; hour++)
        {
            // Bars grow one after the other around the clock.
            var local = Math.Clamp(progress * 1.6 - hour / 24.0 * 0.6, 0, 1);
            var eased = 1 - Math.Pow(1 - local, 3);
            var share = values[hour] / (double)max;
            var length = Math.Max(3, (outer - inner) * share) * eased;
            var angle = (hour + 0.5) / 24.0 * Math.PI * 2 - Math.PI / 2;
            var direction = new Vector(Math.Cos(angle), Math.Sin(angle));
            var from = center + direction * inner;
            var to = center + direction * (inner + length);
            var isPeak = hour == peak && values[hour] > 0;
            var color = isPeak ? Accent : WithAlpha(Accent, (byte)(0x38 + 0x90 * share));
            context.DrawLine(new Pen(new SolidColorBrush(color), isPeak ? 10 : 8, lineCap: PenLineCap.Round), from, to);
        }

        // Midnight, 6, noon and 18 around the outside.
        var labels = new SolidColorBrush(Colors.White, 0.4);
        for (var hour = 0; hour < 24; hour += 6)
        {
            var angle = hour / 24.0 * Math.PI * 2 - Math.PI / 2;
            var text = new FormattedText(
                hour.ToString("00"),
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                LabelFace,
                11,
                labels
            );
            var spot = center + new Vector(Math.Cos(angle), Math.Sin(angle)) * (outer + 11);
            context.DrawText(text, new Point(spot.X - text.Width / 2, spot.Y - text.Height / 2));
        }
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
}
