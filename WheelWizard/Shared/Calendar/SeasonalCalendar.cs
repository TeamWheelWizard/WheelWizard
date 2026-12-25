using WheelWizard.Settings;

namespace WheelWizard.Shared.Calendar;

public interface ISeasonalCalendar
{
    bool IsAprilFirst { get; }

    /// <summary>All of December, whether or not the user wants the decorations.</summary>
    bool IsChristmasSeason { get; }

    /// <summary>Miis wear Santa hats and the app is decorated: it's December and the user hasn't turned that off.</summary>
    bool IsChristmas { get; }
}

public sealed class SeasonalCalendar(TimeProvider timeProvider, ISettingsManager settings) : ISeasonalCalendar
{
    private static readonly TimeZoneInfo LondonTimeZone = GetLondonTimeZone();

    public bool IsAprilFirst
    {
        get
        {
            var now = timeProvider.GetUtcNow();
            var localNow = TimeZoneInfo.ConvertTime(now, timeProvider.LocalTimeZone);
            if (localNow.Month == 4 && localNow.Day == 1)
                return true;

            var londonNow = TimeZoneInfo.ConvertTime(now, LondonTimeZone);
            return londonNow.Month == 4 && londonNow.Day == 1;
        }
    }

    public bool IsChristmas => IsChristmasSeason && settings.CHRISTMAS_DECORATIONS.Get();

    public bool IsChristmasSeason => TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), timeProvider.LocalTimeZone).Month == 12;

    private static TimeZoneInfo GetLondonTimeZone()
    {
        foreach (var timeZoneId in new[] { "Europe/London", "GMT Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }

        return TimeZoneInfo.Utc;
    }
}
