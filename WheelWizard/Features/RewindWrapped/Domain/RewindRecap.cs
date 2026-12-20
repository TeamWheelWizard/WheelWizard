using WheelWizard.WiiManagement.GameLicense.Domain.Statistics;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;

namespace WheelWizard.RewindWrapped.Domain;

/// <summary>Everything a player's Rewind is made of. Parts are null when there is no data behind them.</summary>
public sealed record RewindRecap
{
    public required int Year { get; init; }
    public required string PlayerName { get; init; }
    public required string FriendCode { get; init; }
    public Mii? Mii { get; init; }

    /// <summary>Online racing this year, from the VR history RWFC keeps.</summary>
    public RewindSeason? Season { get; init; }

    /// <summary>The save file's statistics, which count since the license was made.</summary>
    public RewindLifetime? Lifetime { get; init; }

    /// <summary>Place on the RWFC leaderboard right now.</summary>
    public int? LeaderboardRank { get; init; }

    /// <summary>VR on the RWFC leaderboard right now.</summary>
    public int? CurrentVr { get; init; }

    /// <summary>The VR history could not be loaded (offline, or RWFC had a problem).</summary>
    public bool SeasonUnavailable { get; init; }

    public bool HasAnything => Season is not null || Lifetime is not null;
}

public sealed record RewindSeason
{
    /// <summary>First tracked race this year; RWFC history may start later than January.</summary>
    public required DateTime From { get; init; }
    public required DateTime To { get; init; }
    public required int Races { get; init; }
    public required int ActiveDays { get; init; }
    public required int StartVr { get; init; }
    public required int EndVr { get; init; }
    public required int PeakVr { get; init; }
    public required DateTime PeakAt { get; init; }

    /// <summary>All VR won, without the losses taken off.</summary>
    public required int VrGained { get; init; }
    public required int Wins { get; init; }

    public required RewindDay BestDay { get; init; }

    /// <summary>The VR change of every race on <see cref="BestDay"/>, in order.</summary>
    public required IReadOnlyList<int> BestDayRaces { get; init; }
    public required RewindRace BestRace { get; init; }
    public required RewindSession LongestSession { get; init; }

    /// <summary>Most races in a row that won VR.</summary>
    public required int LongestWinStreak { get; init; }

    /// <summary>Races per hour of the day (local time), index 0 is midnight.</summary>
    public required IReadOnlyList<int> RacesByHour { get; init; }

    /// <summary>Races per day of the week, indexed by <see cref="DayOfWeek"/>.</summary>
    public required IReadOnlyList<int> RacesByWeekday { get; init; }
    public required DayOfWeek BusiestWeekday { get; init; }
    public required RewindRhythm Rhythm { get; init; }

    /// <summary>VR over time, thinned out for drawing.</summary>
    public required IReadOnlyList<RewindPoint> Journey { get; init; }

    public int NetVr => EndVr - StartVr;
    public int PeakHour => RacesByHour.Select((races, hour) => (races, hour)).MaxBy(entry => entry.races).hour;
}

public sealed record RewindDay(DateOnly Date, int VrChange, int Races);

public sealed record RewindRace(DateTime At, int VrChange);

public sealed record RewindSession(DateTime Start, DateTime End, int Races)
{
    public TimeSpan Duration => End - Start;
}

public readonly record struct RewindPoint(DateTime At, int Vr);

/// <summary>When in the day someone races most.</summary>
public enum RewindRhythm
{
    EarlyBird,
    DayRacer,
    PrimeTime,
    NightOwl,
}

public sealed record RewindLifetime
{
    public required uint Races { get; init; }
    public required int FirstPlaces { get; init; }
    public required uint OnlineRaces { get; init; }
    public required int Tricks { get; init; }
    public required int ItemHitsDealt { get; init; }
    public required int ItemHitsReceived { get; init; }

    /// <summary>Kilometres, as the game's records screen shows them.</summary>
    public required float Distance { get; init; }
    public required int PercentInFirst { get; init; }
    public RewindFavorite<Character>? Character { get; init; }
    public RewindFavorite<Vehicle>? Vehicle { get; init; }
}

public sealed record RewindFavorite<T>(T Value, int Races, int Share)
    where T : struct, Enum;
