using System.Text.RegularExpressions;
using WheelWizard.RewindWrapped.Domain;
using WheelWizard.WiiManagement.GameLicense.Domain.Statistics;

namespace WheelWizard.RewindWrapped;

/// <summary>Display names for what a Rewind talks about.</summary>
public static partial class RewindNames
{
    public static string Character(Character character) => t($"rewind.character.{Key(character)}");

    public static string Vehicle(Vehicle vehicle) => t($"rewind.vehicle.{Key(vehicle)}");

    public static string Rhythm(RewindRhythm rhythm) => t($"rewind.rhythm.{Key(rhythm)}.title");

    public static string RhythmBody(RewindRhythm rhythm) => t($"rewind.rhythm.{Key(rhythm)}.body");

    /// <summary>"BabyPeach" → "baby_peach", the way the language files name them.</summary>
    public static string Key<T>(T value)
        where T : struct, Enum => WordStart().Replace(value.ToString(), "_$1").ToLowerInvariant();

    [GeneratedRegex("(?<=[a-z])([A-Z])")]
    private static partial Regex WordStart();
}
