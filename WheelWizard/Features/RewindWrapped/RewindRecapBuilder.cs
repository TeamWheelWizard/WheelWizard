using WheelWizard.RewindWrapped.Domain;
using WheelWizard.RrRooms;
using WheelWizard.WiiManagement.GameLicense.Domain.Statistics;

namespace WheelWizard.RewindWrapped;

/// <summary>Turns VR history and save statistics into the numbers a Rewind shows.</summary>
public static class RewindRecapBuilder
{
    /// <summary>Races closer together than this belong to the same session.</summary>
    public static readonly TimeSpan SessionGap = TimeSpan.FromMinutes(20);

    /// <summary>
    /// No single race moves VR further than this; bigger changes are corrections such as a reset, which still move
    /// the VR line but aren't races.
    /// </summary>
    public const int MaxRaceVrChange = 1000;

    private const int JourneyPoints = 120;

    /// <summary>
    /// The year's online racing, or null without a single race in it. Entries are per race; the first entry of a
    /// history can be a starting point with no VR change, and some entries are corrections, neither of which is a race.
    /// </summary>
    public static RewindSeason? BuildSeason(IEnumerable<RwfcPlayerVrHistoryEntry> history, int year, TimeZoneInfo timeZone)
    {
        var entries = history
            .Select(entry => (Local: ToLocal(entry.Date, timeZone), entry.VrChange, entry.TotalVr))
            .Where(entry => entry.Local.Year == year)
            .OrderBy(entry => entry.Local)
            .ToList();
        var races = entries.Where(entry => entry.VrChange != 0 && Math.Abs(entry.VrChange) <= MaxRaceVrChange).ToList();
        if (races.Count == 0)
            return null;

        var first = entries[0];
        var last = entries[^1];
        var peak = entries.MaxBy(entry => entry.TotalVr);

        var days = races
            .GroupBy(race => DateOnly.FromDateTime(race.Local))
            .Select(day => new RewindDay(day.Key, day.Sum(race => race.VrChange), day.Count()))
            .ToList();
        var bestDay = days.OrderByDescending(day => day.VrChange).ThenByDescending(day => day.Races).First();
        var bestRace = races.MaxBy(race => race.VrChange);

        var byHour = new int[24];
        foreach (var race in races)
            byHour[race.Local.Hour]++;

        var byWeekday = new int[7];
        foreach (var race in races)
            byWeekday[(int)race.Local.DayOfWeek]++;
        var busiestWeekday = (DayOfWeek)Array.IndexOf(byWeekday, byWeekday.Max());

        return new RewindSeason
        {
            From = first.Local,
            To = last.Local,
            Races = races.Count,
            ActiveDays = days.Count,
            StartVr = first.TotalVr - first.VrChange,
            EndVr = last.TotalVr,
            PeakVr = peak.TotalVr,
            PeakAt = peak.Local,
            VrGained = races.Where(race => race.VrChange > 0).Sum(race => race.VrChange),
            Wins = races.Count(race => race.VrChange > 0),
            BestDay = bestDay,
            BestDayRaces = races.Where(race => DateOnly.FromDateTime(race.Local) == bestDay.Date).Select(race => race.VrChange).ToList(),
            BestRace = new RewindRace(bestRace.Local, bestRace.VrChange),
            LongestSession = LongestSession(races.Select(race => race.Local).ToList()),
            LongestWinStreak = LongestStreak(races.Select(race => race.VrChange > 0)),
            RacesByHour = byHour,
            RacesByWeekday = byWeekday,
            BusiestWeekday = busiestWeekday,
            Rhythm = RhythmOf(byHour),
            Journey = Thin(entries.Select(entry => new RewindPoint(entry.Local, entry.TotalVr)).ToList(), JourneyPoints),
        };
    }

    /// <summary>The save's statistics, or null when the license hasn't finished a race.</summary>
    public static RewindLifetime? BuildLifetime(LicenseStatistics statistics)
    {
        var totals = statistics.RaceTotals;
        if (totals.AllRacesCount == 0)
            return null;

        var performance = statistics.Performance;
        var completions = statistics.RaceCompletions;
        return new RewindLifetime
        {
            Races = totals.AllRacesCount,
            FirstPlaces = performance.FirstPlaces,
            OnlineRaces = totals.OnlineRacesCount,
            Tricks = performance.TricksPerformed,
            ItemHitsDealt = performance.ItemHitsDealt,
            ItemHitsReceived = performance.ItemHitsReceived,
            Distance = performance.DistanceTotal,
            PercentInFirst = Math.Clamp(performance.PercentTimeInFirstPlace, 0, 100),
            Character = Favorite(completions.CharacterCompletions),
            Vehicle = Favorite(completions.Vehicle),
        };
    }

    public static RewindFavorite<T>? Favorite<T>(IReadOnlyDictionary<T, int> completions)
        where T : struct, Enum
    {
        var total = completions.Values.Where(races => races > 0).Sum();
        if (total == 0)
            return null;
        var (value, races) = completions.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).First();
        return new RewindFavorite<T>(value, races, (int)Math.Round(races * 100.0 / total));
    }

    /// <summary>The longest run of races with no gap over <see cref="SessionGap"/>; times must be sorted.</summary>
    public static RewindSession LongestSession(IReadOnlyList<DateTime> times)
    {
        var best = new RewindSession(times[0], times[0], 1);
        var start = 0;
        for (var i = 1; i <= times.Count; i++)
        {
            if (i < times.Count && times[i] - times[i - 1] <= SessionGap)
                continue;
            var session = new RewindSession(times[start], times[i - 1], i - start);
            if (session.Races > best.Races || (session.Races == best.Races && session.Duration > best.Duration))
                best = session;
            start = i;
        }

        return best;
    }

    public static int LongestStreak(IEnumerable<bool> wins)
    {
        int best = 0,
            current = 0;
        foreach (var win in wins)
        {
            current = win ? current + 1 : 0;
            best = Math.Max(best, current);
        }

        return best;
    }

    /// <summary>The part of the day (night 22-5, morning 5-12, day 12-18, evening 18-22) with the most races.</summary>
    public static RewindRhythm RhythmOf(IReadOnlyList<int> racesByHour)
    {
        int Sum(params int[] hours) => hours.Sum(hour => racesByHour[hour]);
        var parts = new (RewindRhythm Rhythm, int Races)[]
        {
            (RewindRhythm.NightOwl, Sum(22, 23, 0, 1, 2, 3, 4)),
            (RewindRhythm.EarlyBird, Sum(5, 6, 7, 8, 9, 10, 11)),
            (RewindRhythm.DayRacer, Sum(12, 13, 14, 15, 16, 17)),
            (RewindRhythm.PrimeTime, Sum(18, 19, 20, 21)),
        };
        return parts.MaxBy(part => part.Races).Rhythm;
    }

    /// <summary>At most <paramref name="count"/> points, always keeping the first, last and highest.</summary>
    public static IReadOnlyList<RewindPoint> Thin(IReadOnlyList<RewindPoint> points, int count)
    {
        if (points.Count <= count)
            return points;

        var peak = points.MaxBy(point => point.Vr);
        var step = (points.Count - 1) / (double)(count - 1);
        var thinned = Enumerable.Range(0, count).Select(i => points[(int)Math.Round(i * step)]).ToList();
        if (!thinned.Contains(peak))
        {
            thinned.Add(peak);
            thinned.Sort((a, b) => a.At.CompareTo(b.At));
        }

        return thinned;
    }

    private static DateTime ToLocal(DateTime date, TimeZoneInfo timeZone)
    {
        var utc = date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : DateTime.SpecifyKind(date, DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeFromUtc(utc, timeZone);
    }
}
