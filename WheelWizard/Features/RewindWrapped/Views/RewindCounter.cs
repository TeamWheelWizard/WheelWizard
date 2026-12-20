using Avalonia;
using Avalonia.Controls;

namespace WheelWizard.RewindWrapped.Views;

/// <summary>A number that counts up to <see cref="Value"/> as <see cref="Progress"/> goes from 0 to 1.</summary>
public sealed class RewindCounter : TextBlock
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<RewindCounter, double>(nameof(Value));

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<RewindCounter, double>(nameof(Progress), 1d);

    public double Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public static readonly StyledProperty<string> FormatProperty = AvaloniaProperty.Register<RewindCounter, string>(nameof(Format), "N0");

    public string Format
    {
        get => GetValue(FormatProperty);
        set => SetValue(FormatProperty, value);
    }

    public static readonly StyledProperty<string> PrefixProperty = AvaloniaProperty.Register<RewindCounter, string>(
        nameof(Prefix),
        string.Empty
    );

    public string Prefix
    {
        get => GetValue(PrefixProperty);
        set => SetValue(PrefixProperty, value);
    }

    public static readonly StyledProperty<string> SuffixProperty = AvaloniaProperty.Register<RewindCounter, string>(
        nameof(Suffix),
        string.Empty
    );

    public string Suffix
    {
        get => GetValue(SuffixProperty);
        set => SetValue(SuffixProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public RewindCounter() => UpdateText();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (
            change.Property == ValueProperty
            || change.Property == ProgressProperty
            || change.Property == FormatProperty
            || change.Property == PrefixProperty
            || change.Property == SuffixProperty
        )
            UpdateText();
    }

    private void UpdateText()
    {
        var shown = Value * Math.Clamp(Progress, 0, 1);
        // Whole numbers count in whole steps, so the last digit doesn't flicker through decimals.
        if (Format.StartsWith("N0", StringComparison.Ordinal))
            shown = Math.Round(shown);
        Text = Prefix + shown.ToString(Format) + Suffix;
    }
}
