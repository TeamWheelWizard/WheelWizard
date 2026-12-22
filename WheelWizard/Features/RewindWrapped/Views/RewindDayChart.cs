using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace WheelWizard.RewindWrapped.Views;

/// <summary>
/// Every race of a day as a bar, VR won up and VR lost down, with the day's running total drawn over them. Bars come
/// in from left to right as <see cref="Progress"/> goes up.
/// </summary>
public sealed class RewindDayChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<int>?> ChangesProperty = AvaloniaProperty.Register<
        RewindDayChart,
        IReadOnlyList<int>?
    >(nameof(Changes));

    public IReadOnlyList<int>? Changes
    {
        get => GetValue(ChangesProperty);
        set => SetValue(ChangesProperty, value);
    }

    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<RewindDayChart, double>(
        nameof(Progress),
        1d
    );

    public double Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public static readonly StyledProperty<Color> AccentProperty = AvaloniaProperty.Register<RewindDayChart, Color>(
        nameof(Accent),
        Color.Parse("#FFD80D")
    );

    public Color Accent
    {
        get => GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    public static readonly StyledProperty<Color> LossProperty = AvaloniaProperty.Register<RewindDayChart, Color>(
        nameof(Loss),
        Color.Parse("#FF6581")
    );

    public Color Loss
    {
        get => GetValue(LossProperty);
        set => SetValue(LossProperty, value);
    }

    static RewindDayChart() => AffectsRender<RewindDayChart>(ChangesProperty, ProgressProperty, AccentProperty, LossProperty);

    public override void Render(DrawingContext context)
    {
        if (Changes is not { Count: > 0 } changes || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        // The bars take the bottom part, the running total the whole height.
        var barsTop = Bounds.Height * 0.45;
        var gains = changes.Max();
        var losses = -changes.Min();
        var span = Math.Max(1, Math.Max(0, gains) + Math.Max(0, losses));
        var zero = barsTop + (Bounds.Height - barsTop) * Math.Max(0, gains) / (double)span;
        var slot = Bounds.Width / changes.Count;
        var width = Math.Max(1, Math.Min(10, slot * 0.66));
        var shown = (int)Math.Ceiling(changes.Count * Math.Clamp(Progress, 0, 1));

        var won = new SolidColorBrush(Accent);
        var lost = new SolidColorBrush(Loss);
        for (var i = 0; i < shown; i++)
        {
            var height = (Bounds.Height - barsTop) * Math.Abs(changes[i]) / (double)span;
            var x = slot * i + (slot - width) / 2;
            var rect = changes[i] >= 0 ? new Rect(x, zero - height, width, height) : new Rect(x, zero, width, height);
            context.DrawRectangle(changes[i] >= 0 ? won : lost, null, rect, width / 2, width / 2);
        }

        context.DrawLine(new Pen(new SolidColorBrush(Colors.White, 0.15), 1), new Point(0, zero), new Point(Bounds.Width, zero));

        // Running total across the day.
        var totals = new List<double>(changes.Count);
        var total = 0d;
        foreach (var change in changes)
            totals.Add(total += change);
        var low = Math.Min(0, totals.Min());
        var high = Math.Max(1, totals.Max());
        var lineHeight = barsTop - 8;
        Point At(int i) => new(slot * i + slot / 2, 4 + lineHeight - (totals[i] - low) / (high - low) * lineHeight);

        if (shown < 2)
            return;
        var line = new StreamGeometry();
        using (var geometry = line.Open())
        {
            geometry.BeginFigure(At(0), false);
            for (var i = 1; i < shown; i++)
                geometry.LineTo(At(i));
            geometry.EndFigure(false);
        }

        context.DrawGeometry(
            null,
            new Pen(new SolidColorBrush(Colors.White, 0.85), 2.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round),
            line
        );
        context.DrawEllipse(new SolidColorBrush(Colors.White), new Pen(won, 3), At(shown - 1), 5, 5);
    }
}
