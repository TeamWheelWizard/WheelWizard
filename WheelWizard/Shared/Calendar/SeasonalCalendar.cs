using WheelWizard.Settings;

namespace WheelWizard.Shared.Calendar;

public sealed class SeasonalCalendar(TimeProvider timeProvider, ISettingsManager settings) : SeasonalCalendarBase(timeProvider)
{
    protected override bool DecorationsEnabled => settings.CHRISTMAS_DECORATIONS.Get();
}
