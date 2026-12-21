using WheelWizard.WiiManagement.GameLicense.Domain.Statistics;

namespace WheelWizard.RewindWrapped.Domain;

/// <summary>
/// The whole RWFC community's year, written down once because the stats API is too slow to ask every time.
/// Taken from rwfc.net/api/racestats/global on 21 December 2026; RWFC started counting races on 25 March.
/// </summary>
public sealed record RewindCommunity
{
    /// <summary>Racers in a full room.</summary>
    public const int RoomSize = 12;

    public required int Year { get; init; }
    public required DateTime CountedSince { get; init; }
    public required DateTime CountedUntil { get; init; }

    /// <summary>The most racers online at the same time.</summary>
    public required int PeakOnline { get; init; }
    public required DateTime PeakOnlineAt { get; init; }
    public required int Races { get; init; }
    public required int Players { get; init; }

    /// <summary>Races per day of the week, indexed by <see cref="DayOfWeek"/>.</summary>
    public required IReadOnlyList<int> RacesByWeekday { get; init; }

    /// <summary>The most driven characters, most first.</summary>
    public required IReadOnlyList<RewindCommunityPick<Character>> TopCharacters { get; init; }
    public required RewindCommunityPick<Vehicle> TopVehicle { get; init; }
    public required string TopTrack { get; init; }
    public required int TopTrackRaces { get; init; }
    public required Character ComboCharacter { get; init; }
    public required Vehicle ComboVehicle { get; init; }
    public required int ComboPicks { get; init; }

    public int Days => Math.Max(1, (int)(CountedUntil - CountedSince).TotalDays);
    public int RacesPerDay => PerDay(Races);

    /// <summary>How often a new race started, on average.</summary>
    public int SecondsPerRace => (int)Math.Round(SecondsBetween(Races));

    /// <summary>A short race, to turn picks into time without overselling it.</summary>
    public const int MinutesPerRace = 2;

    public int PerDay(int races) => (int)Math.Round(races / (double)Days);

    /// <summary>Seconds between one race and the next, if they were spread evenly.</summary>
    public double SecondsBetween(int races) => Days * 86_400d / Math.Max(1, races);

    /// <summary>Years of nonstop racing, at <see cref="MinutesPerRace"/> a race.</summary>
    public double YearsOfRacing(int races) => races * (double)MinutesPerRace / (60 * 24 * 365.25);

    /// <summary>Full rooms the peak would fill.</summary>
    public int FullRooms => PeakOnline / RoomSize;
    public DayOfWeek BusiestWeekday => (DayOfWeek)RacesByWeekday.Select((races, day) => (races, day)).MaxBy(entry => entry.races).day;

    private static readonly RewindCommunity[] Years =
    [
        new()
        {
            Year = 2026,
            CountedSince = new(2026, 3, 25),
            CountedUntil = new(2026, 12, 21),
            PeakOnline = 691,
            PeakOnlineAt = new(2026, 9, 7),
            Races = 1_416_722,
            Players = 108_731,
            RacesByWeekday = [239_380, 200_672, 185_803, 181_334, 187_352, 196_732, 225_449],
            TopCharacters = [new(Character.FunkyKong, 4_858_879), new(Character.Daisy, 1_137_295), new(Character.Rosalina, 627_001)],
            TopVehicle = new(Vehicle.FlameRunner, 6_106_602),
            TopTrack = "GBA Rainbow Road",
            TopTrackRaces = 30_916,
            ComboCharacter = Character.FunkyKong,
            ComboVehicle = Vehicle.FlameRunner,
            ComboPicks = 4_751_562,
        },
    ];

    /// <summary>The community numbers of a year, or null when nobody wrote them down for it.</summary>
    public static RewindCommunity? For(int year) => Years.FirstOrDefault(community => community.Year == year);
}

/// <summary>Something the community picked, and in how many races.</summary>
public sealed record RewindCommunityPick<T>(T Value, int Races)
    where T : struct, Enum;
