using NSubstitute;
using WheelWizard.RewindWrapped;
using WheelWizard.RrRooms;
using WheelWizard.Shared.Services;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.Test.Features.RewindWrapped;

public class RewindRecapServiceTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static RewindRecapService At(string now) =>
        new(
            Substitute.For<IGameLicenseSingletonService>(),
            Substitute.For<IApiCaller<IRwfcApi>>(),
            new FixedTime(DateTimeOffset.Parse(now + "Z"))
        );

    [Theory]
    [InlineData("2026-12-20T12:00:00", true)]
    [InlineData("2027-01-15T23:59:59", true)]
    [InlineData("2027-01-16T00:00:00", false)]
    [InlineData("2027-12-20T12:00:00", false)]
    public void IsAvailable_EndsAfterTheFifteenthOfJanuary(string now, bool available)
    {
        var service = At(now);

        Assert.Equal(available, service.IsAvailable);
        Assert.Equal(2026, service.Year);
    }
}
