using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Styling;

namespace WheelWizard.RewindWrapped.Views;

/// <summary>Plays a 0 to 1 progress property, the way every animated part of a Rewind slide reveals itself.</summary>
public static class RewindMotion
{
    public static Task PlayAsync(
        Animatable target,
        AvaloniaProperty<double> property,
        TimeSpan duration,
        TimeSpan delay,
        CancellationToken cancellationToken,
        Easing? easing = null
    )
    {
        target.SetValue(property, 0d);
        var animation = new Animation
        {
            Duration = duration,
            Delay = delay,
            Easing = easing ?? new QuinticEaseOut(),
            FillMode = FillMode.Both,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(property, 0d) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(property, 1d) } },
            },
        };
        return RunAsync(animation, target, property, cancellationToken);
    }

    private static async Task RunAsync(Animation animation, Animatable target, AvaloniaProperty<double> property, CancellationToken token)
    {
        try
        {
            await animation.RunAsync(target, token);
        }
        catch (OperationCanceledException) { }

        // Animated values don't stay once the animation is gone: keep where it got to.
        target.SetValue(property, token.IsCancellationRequested ? target.GetValue(property) : 1d);
    }
}
