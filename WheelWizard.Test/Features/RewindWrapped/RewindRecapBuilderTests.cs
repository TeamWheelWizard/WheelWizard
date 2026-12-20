using WheelWizard.RewindWrapped;
using WheelWizard.RewindWrapped.Domain;
using WheelWizard.RrRooms;
using WheelWizard.WiiManagement.GameLicense.Domain.Statistics;

namespace WheelWizard.Test.Features.RewindWrapped;

public class RewindRecapBuilderTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    private static RwfcPlayerVrHistoryEntry Race(string date, int change, int total) =>
        new()
        {
            Date = DateTime.SpecifyKind(DateTime.Parse(date), DateTimeKind.Utc),
            VrChange = change,
            TotalVr = total,
        };

    [Fact]
    public void BuildSeason_CountsRacesButNotTheStartingPoint()
    {
        var season = RewindRecapBuilder.BuildSeason(
            [
                Race("2026-09-20T06:15:29", 0, 9795),
                Race("2026-09-20T06:15:30", 124, 9919),
                Race("2026-09-20T06:27:54", -7, 9912),
                Race("2026-09-21T22:30:00", 90, 10002),
            ],
            2026,
            Utc
        )!;

        Assert.Equal(3, season.Races);
        Assert.Equal(2, season.Wins);
        Assert.Equal(9795, season.StartVr);
        Assert.Equal(10002, season.EndVr);
        Assert.Equal(207, season.NetVr);
        Assert.Equal(214, season.VrGained);
        Assert.Equal(2, season.ActiveDays);
    }

    [Fact]
    public void BuildSeason_CorrectionsMoveVrButArentRaces()
    {
        var season = RewindRecapBuilder.BuildSeason(
            [
                Race("2026-01-15T00:19:38", 0, 22982),
                Race("2026-01-15T00:19:39", 52417, 75399),
                Race("2026-01-15T00:30:00", 40, 75439),
                Race("2026-01-15T00:35:00", 30, 75469),
                Race("2026-01-16T10:00:00", 200, 75669),
                Race("2026-07-29T00:12:26", -42979, 32690),
                Race("2026-07-29T00:20:00", -10, 32680),
            ],
            2026,
            Utc
        )!;

        Assert.Equal(4, season.Races);
        Assert.Equal(3, season.Wins);
        Assert.Equal(270, season.VrGained);
        Assert.Equal(new RewindRace(new DateTime(2026, 1, 16, 10, 0, 0), 200), season.BestRace);
        Assert.Equal(new DateOnly(2026, 1, 16), season.BestDay.Date);
        Assert.Equal(200, season.BestDay.VrChange);
        Assert.Equal(3, season.LongestWinStreak);
        Assert.Equal(2, season.LongestSession.Races);
        Assert.Equal(22982, season.StartVr);
        Assert.Equal(32680, season.EndVr);
        Assert.Equal(75669, season.PeakVr);
        Assert.Equal(7, season.Journey.Count);
    }

    [Theory]
    [InlineData(RewindRecapBuilder.MaxRaceVrChange, 1)]
    [InlineData(-RewindRecapBuilder.MaxRaceVrChange, 1)]
    [InlineData(RewindRecapBuilder.MaxRaceVrChange + 1, 0)]
    [InlineData(-RewindRecapBuilder.MaxRaceVrChange - 1, 0)]
    public void BuildSeason_CountsChangesUpToTheRaceLimit(int change, int races)
    {
        var season = RewindRecapBuilder.BuildSeason([Race("2026-05-01T10:00:00", change, 50000)], 2026, Utc);

        Assert.Equal(races, season?.Races ?? 0);
    }

    [Fact]
    public void BuildSeason_LeavesOutOtherYears()
    {
        var season = RewindRecapBuilder.BuildSeason(
            [Race("2025-12-31T23:00:00", 50, 5050), Race("2026-01-01T10:00:00", 20, 5070)],
            2026,
            Utc
        )!;

        Assert.Equal(1, season.Races);
        Assert.Equal(5050, season.StartVr);
    }

    [Fact]
    public void BuildSeason_WithoutRacesIsNull()
    {
        Assert.Null(RewindRecapBuilder.BuildSeason([], 2026, Utc));
        Assert.Null(RewindRecapBuilder.BuildSeason([Race("2026-05-01T10:00:00", 0, 5000)], 2026, Utc));
    }

    [Fact]
    public void BuildSeason_FindsBestDayPeakAndBestRace()
    {
        var season = RewindRecapBuilder.BuildSeason(
            [
                Race("2026-03-01T10:00:00", 100, 5100),
                Race("2026-03-01T10:05:00", 50, 5150),
                Race("2026-03-02T10:00:00", 300, 5450),
                Race("2026-03-02T10:05:00", -400, 5050),
            ],
            2026,
            Utc
        )!;

        Assert.Equal(new DateOnly(2026, 3, 1), season.BestDay.Date);
        Assert.Equal(150, season.BestDay.VrChange);
        Assert.Equal(2, season.BestDay.Races);
        Assert.Equal(5450, season.PeakVr);
        Assert.Equal(300, season.BestRace.VrChange);
    }

    [Fact]
    public void BuildSeason_UsesLocalTimeForHoursAndDays()
    {
        var plusTwo = TimeZoneInfo.CreateCustomTimeZone("plus two", TimeSpan.FromHours(2), "plus two", "plus two");
        var season = RewindRecapBuilder.BuildSeason([Race("2026-06-05T23:30:00", 10, 5010)], 2026, plusTwo)!;

        Assert.Equal(1, season.RacesByHour[1]);
        Assert.Equal(DayOfWeek.Saturday, season.BusiestWeekday);
        Assert.Equal(1, season.RacesByWeekday[(int)DayOfWeek.Saturday]);
        Assert.Equal(RewindRhythm.NightOwl, season.Rhythm);
    }

    [Fact]
    public void LongestSession_SplitsOnLongBreaks()
    {
        var start = new DateTime(2026, 4, 1, 18, 0, 0);
        DateTime[] times =
        [
            start,
            start.AddMinutes(5),
            start.AddMinutes(60),
            start.AddMinutes(65),
            start.AddMinutes(70),
            start.AddMinutes(89),
        ];

        var session = RewindRecapBuilder.LongestSession(times);

        Assert.Equal(4, session.Races);
        Assert.Equal(start.AddMinutes(60), session.Start);
        Assert.Equal(TimeSpan.FromMinutes(29), session.Duration);
    }

    [Fact]
    public void LongestSession_OfOneRace()
    {
        var session = RewindRecapBuilder.LongestSession([new DateTime(2026, 1, 1)]);

        Assert.Equal(1, session.Races);
        Assert.Equal(TimeSpan.Zero, session.Duration);
    }

    [Theory]
    [InlineData(new[] { true, true, false, true, true, true, false }, 3)]
    [InlineData(new[] { false, false }, 0)]
    [InlineData(new bool[0], 0)]
    public void LongestStreak(bool[] wins, int expected) => Assert.Equal(expected, RewindRecapBuilder.LongestStreak(wins));

    [Theory]
    [InlineData(23, RewindRhythm.NightOwl)]
    [InlineData(7, RewindRhythm.EarlyBird)]
    [InlineData(14, RewindRhythm.DayRacer)]
    [InlineData(20, RewindRhythm.PrimeTime)]
    public void RhythmOf_PicksTheBusiestPartOfTheDay(int hour, RewindRhythm expected)
    {
        var byHour = new int[24];
        byHour[hour] = 5;
        byHour[(hour + 12) % 24] = 2;

        Assert.Equal(expected, RewindRecapBuilder.RhythmOf(byHour));
    }

    [Fact]
    public void Thin_KeepsEndsAndPeak()
    {
        var start = new DateTime(2026, 1, 1);
        var points = Enumerable.Range(0, 500).Select(i => new RewindPoint(start.AddMinutes(i), i == 251 ? 99_999 : i)).ToList();

        var thinned = RewindRecapBuilder.Thin(points, 50);

        Assert.True(thinned.Count <= 51);
        Assert.Equal(points[0], thinned[0]);
        Assert.Equal(points[^1], thinned[^1]);
        Assert.Contains(points[251], thinned);
        Assert.Equal(thinned.OrderBy(point => point.At), thinned);
    }

    [Fact]
    public void Favorite_IsTheMostPlayedWithItsShare()
    {
        var favorite = RewindRecapBuilder.Favorite(
            new Dictionary<Character, int>
            {
                [Character.Mario] = 10,
                [Character.FunkyKong] = 30,
                [Character.Daisy] = 0,
            }
        );

        Assert.Equal(Character.FunkyKong, favorite!.Value);
        Assert.Equal(30, favorite.Races);
        Assert.Equal(75, favorite.Share);
        Assert.Null(RewindRecapBuilder.Favorite(new Dictionary<Vehicle, int> { [Vehicle.Spear] = 0 }));
    }

    [Fact]
    public void BuildLifetime_NeedsARace()
    {
        Assert.Null(RewindRecapBuilder.BuildLifetime(new LicenseStatistics()));

        var statistics = new LicenseStatistics
        {
            RaceTotals = new RaceTotals { AllRacesCount = 12 },
            Performance = new Performance { FirstPlaces = 4, TricksPerformed = 80 },
        };
        var lifetime = RewindRecapBuilder.BuildLifetime(statistics)!;

        Assert.Equal(12u, lifetime.Races);
        Assert.Equal(4, lifetime.FirstPlaces);
        Assert.Equal(80, lifetime.Tricks);
        Assert.Null(lifetime.Character);
    }

    [Theory]
    [InlineData(WheelWizard.WiiManagement.GameLicense.Domain.Statistics.Character.BowserJr, "bowser_jr")]
    [InlineData(WheelWizard.WiiManagement.GameLicense.Domain.Statistics.Character.DryBowser, "dry_bowser")]
    public void Names_UseLanguageFileKeys(Character character, string key) => Assert.Equal(key, RewindNames.Key(character));

    [Fact]
    public void Names_EveryCharacterVehicleAndRhythmIsTranslated()
    {
        foreach (var character in Enum.GetValues<Character>())
            Assert.DoesNotContain("rewind.", RewindNames.Character(character));
        foreach (var vehicle in Enum.GetValues<Vehicle>())
            Assert.DoesNotContain("rewind.", RewindNames.Vehicle(vehicle));
        foreach (var rhythm in Enum.GetValues<RewindRhythm>())
            Assert.DoesNotContain("rewind.", RewindNames.Rhythm(rhythm) + RewindNames.RhythmBody(rhythm));
    }
}
