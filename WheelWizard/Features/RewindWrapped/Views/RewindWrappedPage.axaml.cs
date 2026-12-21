using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Microsoft.Extensions.Logging;
using WheelWizard.MiiImages;
using WheelWizard.MiiImages.Domain;
using WheelWizard.RewindWrapped.Domain;
using WheelWizard.Settings;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Controls;
using WheelWizard.Views.Shell.Navigation;

namespace WheelWizard.RewindWrapped.Views;

/// <summary>Opens the Rewind of a license; closing it goes back to <see cref="ReturnTo"/>.</summary>
public sealed record RewindRequest(int LicenseIndex, Type ReturnTo);

/// <summary>
/// A player's year as a story: full-page slides that play one after another (click or use the arrow keys to skip),
/// presented by their own Mii, and a card at the end to save and share.
/// </summary>
public partial class RewindWrappedPage : UserControl, ILockedSidebarPage
{
    /// <summary>
    /// One slide: its panel, the colour family of its light (a key prefix like "Brand"), what the Mii does when it
    /// shows and the animations it plays.
    /// </summary>
    private sealed record Slide(Grid Panel, string Accent, string[] MiiReaction, Action<CancellationToken>? Play = null);

    /// <summary>The Mii reacts once the slide has had a moment to come in.</summary>
    private static readonly TimeSpan ReactionDelay = TimeSpan.FromMilliseconds(500);

    private const double BackZone = 0.28;
    private const double EarthKilometres = 40_075;
    private const int MaxStreakLights = 40;
    private const double ReelFontSize = 76;
    private const double ReelHeight = 92;
    private const double ReelWidth = 50;

    private readonly RewindRequest _request;
    private readonly IRewindRecapService _recaps;
    private readonly IMiiImagesSingletonService _images;
    private readonly IFilePickerService _files;
    private readonly INavigationService _navigation;
    private readonly ILogger<RewindWrappedPage> _logger;
    private readonly bool _animate;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<Slide> _slides = [];
    private readonly List<Border> _segmentFills = [];

    private RewindRecap? _recap;
    private int _current = -1;
    private bool _started;
    private bool _glowFlip;
    private CancellationTokenSource? _slideAnimations;
    private CancellationTokenSource? _sweep;

    public RewindWrappedPage(
        RewindRequest request,
        IRewindRecapService recaps,
        IMiiImagesSingletonService images,
        IFilePickerService files,
        INavigationService navigation,
        ISettingsManager settings,
        ILogger<RewindWrappedPage> logger
    )
    {
        _logger = logger;
        _request = request;
        _recaps = recaps;
        _images = images;
        _files = files;
        _navigation = navigation;
        _animate = settings.Get<bool>(settings.ENABLE_ANIMATIONS);
        InitializeComponent();
        Root.Classes.Set("Animated", _animate);
        KeyDown += OnKeyDown;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Focus();
        if (_started)
            return;
        _started = true;
        _ = LoadAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _lifetime.Cancel();
        _slideAnimations?.Cancel();
        _sweep?.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    #region Loading

    private async Task LoadAsync()
    {
        RewindRecap recap;
        Bitmap? picture = null;
        try
        {
            recap = await _recaps.BuildAsync(_request.LicenseIndex, _lifetime.Token);
            if (recap.Mii is { } mii && await _images.GetImageAsync(mii, MiiImageVariants.RewindCard) is { IsSuccess: true } image)
                picture = image.Value;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_lifetime.IsCancellationRequested)
            return;

        _recap = recap;
        LoadingInfo.IsVisible = false;
        if (!recap.HasAnything)
        {
            EmptyInfo.IsVisible = true;
            return;
        }

        try
        {
            FinaleCard.Fill(recap, picture);
            ExportCard.Fill(recap, picture);
            BuildSlides(recap);
            UppercaseKickers();
            Start(recap);
        }
        catch (Exception exception)
        {
            // Odd data shouldn't leave an empty page: say there's nothing to show rather than nothing at all.
            _logger.LogError(exception, "Couldn't show the Rewind");
            SlideHost.IsVisible = StoryBar.IsVisible = Hint.IsVisible = MiiStage.IsVisible = false;
            EmptyInfo.IsVisible = true;
        }
    }

    private void Start(RewindRecap recap)
    {
        SlideHost.IsVisible = StoryBar.IsVisible = Hint.IsVisible = true;
        if (recap.Mii is not null)
        {
            MiiStage.IsVisible = true;
            StageMii.ArriveWith(["shared/appear"]);
            StageMii.Mii = recap.Mii;
        }

        Show(0);
    }

    private void BuildSlides(RewindRecap recap)
    {
        AddIntro(recap);
        if (recap.Season is { } season)
        {
            AddRaces(season);
            if (season.Journey.Count > 1)
                AddJourney(season);
            if (season.BestDay.VrChange > 0)
                AddBestDay(season);
            AddRhythm(season);
            if (season.LongestSession.Races >= 3)
                AddMarathon(season);
        }

        if (recap.Lifetime is { } lifetime)
        {
            if (lifetime.Character is not null)
                AddMain(lifetime);
            AddLifetime(lifetime);
        }

        if (recap.LeaderboardRank is { } rank)
            AddRank(rank, recap.CurrentVr);
        if (RewindCommunity.For(recap.Year) is { } community)
        {
            AddPeak(community);
            AddNonstop(community);
            AddFavourites(community);
        }
        AddFinale(recap);

        Segments.Children.Clear();
        _segmentFills.Clear();
        foreach (var _ in _slides)
        {
            var fill = new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(2),
                RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                RenderTransform = new ScaleTransform(0, 1),
            };
            var track = new Border
            {
                Height = 4,
                Margin = new Thickness(2, 0),
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Colors.White, 0.18),
                ClipToBounds = true,
                Child = fill,
            };
            _segmentFills.Add(fill);
            Segments.Children.Add(track);
        }
    }

    private void UppercaseKickers()
    {
        foreach (var kicker in SlideHost.GetLogicalDescendants().OfType<TextBlock>().Where(text => text.Classes.Contains("Kicker")))
            kicker.Text = kicker.Text?.ToUpper(CultureInfo.CurrentCulture);
    }

    #endregion

    #region Slides

    private void AddIntro(RewindRecap recap)
    {
        IntroYear.Text = recap.Year.ToString(CultureInfo.InvariantCulture);
        IntroTitle.Text = t("rewind.intro.title", new { name = recap.PlayerName });
        IntroBody.Text = t("rewind.intro.body", new { year = recap.Year });
        OfflineNote.IsVisible = recap.SeasonUnavailable;
        _slides.Add(new(IntroSlide, "Brand", []));
    }

    private void AddRaces(RewindSeason season)
    {
        var culture = CultureInfo.CurrentCulture;
        RacesKicker.Text = t("rewind.races.kicker");
        RacesCounter.Value = season.Races;
        RacesBody.Text = t(
            "rewind.races.body",
            new
            {
                days = season.ActiveDays.ToString("N0"),
                from = season.From.ToString("d MMMM", culture),
                weekday = culture.DateTimeFormat.GetDayName(season.BusiestWeekday),
            }
        );
        RacesWins.Text = t("rewind.races.wins", new { wins = season.Wins.ToString("N0") });
        var bars = FillWeekBars(WeekBars, season.RacesByWeekday, season.BusiestWeekday, 140);

        _slides.Add(
            new(
                RacesSlide,
                "Blue",
                ["editor/favorite_color"],
                token =>
                {
                    Count(RacesCounter, TimeSpan.FromSeconds(1.8), TimeSpan.FromSeconds(0.3), token);
                    for (var i = 0; i < bars.Count; i++)
                        Grow(bars[i], TimeSpan.FromSeconds(0.75 + i * 0.07), token);
                }
            )
        );
    }

    private void AddJourney(RewindSeason season)
    {
        var culture = CultureInfo.CurrentCulture;
        JourneyTitle.Text = t("rewind.journey.title", new { start = season.StartVr.ToString("N0"), end = season.EndVr.ToString("N0") });
        JourneyCounter.Value = season.NetVr;
        JourneyCounter.Prefix = season.NetVr >= 0 ? "+" : string.Empty;
        JourneyChart.Points = season.Journey;
        JourneyPeak.Text = t(
            "rewind.journey.peak",
            new { vr = season.PeakVr.ToString("N0"), date = season.PeakAt.ToString("d MMMM", culture) }
        );
        JourneyBody.Text =
            season.NetVr >= 0
                ? t("rewind.journey.body_up", new { vr = season.NetVr.ToString("N0"), gained = season.VrGained.ToString("N0") })
                : t("rewind.journey.body_down", new { vr = Math.Abs(season.NetVr).ToString("N0") });

        _slides.Add(
            new(
                JourneySlide,
                "Brand",
                ["editor/name"],
                token =>
                {
                    Count(JourneyCounter, TimeSpan.FromSeconds(2.2), TimeSpan.FromSeconds(0.3), token);
                    Reveal(JourneyChart, RewindJourneyChart.ProgressProperty, TimeSpan.FromSeconds(2.6), TimeSpan.FromSeconds(0.4), token);
                }
            )
        );
    }

    private void AddBestDay(RewindSeason season)
    {
        var culture = CultureInfo.CurrentCulture;
        var date = season.BestDay.Date.ToDateTime(TimeOnly.MinValue);
        BestDayTitle.Text = t("rewind.best_day.title", new { date = date.ToString("dddd d MMMM", culture) });
        BestDayCounter.Value = season.BestDay.VrChange;
        CalendarMonth.Text = date.ToString("MMM", culture).TrimEnd('.').ToUpper(culture);
        CalendarDay.Text = date.Day.ToString(culture);
        BestDayBody.Text = t(
            "rewind.best_day.body",
            new { races = season.BestDay.Races.ToString("N0"), vr = season.BestDay.VrChange.ToString("N0") }
        );
        BestDayChart.Changes = season.BestDayRaces;
        BestDayChart.Accent = Color("Warning400");
        BestDayChart.Loss = Color("Danger400");
        BestRaceText.Text = t(
            "rewind.best_day.best_race",
            new { vr = season.BestRace.VrChange.ToString("N0"), date = season.BestRace.At.ToString("d MMMM", culture) }
        );

        _slides.Add(
            new(
                BestDaySlide,
                "Warning",
                ["editor/favorite"],
                token =>
                {
                    Count(BestDayCounter, TimeSpan.FromSeconds(1.6), TimeSpan.FromSeconds(0.35), token);
                    Reveal(BestDayChart, RewindDayChart.ProgressProperty, TimeSpan.FromSeconds(2.4), TimeSpan.FromSeconds(0.6), token);
                }
            )
        );
    }

    private void AddRhythm(RewindSeason season)
    {
        var accent = season.Rhythm switch
        {
            RewindRhythm.EarlyBird => "Warning",
            RewindRhythm.DayRacer => "Brand",
            RewindRhythm.PrimeTime => "Danger",
            _ => "Blue",
        };
        RhythmSlide.Classes.Set("Blue", accent == "Blue");
        RhythmSlide.Classes.Set("Gold", accent == "Warning");
        RhythmSlide.Classes.Set("Pink", accent == "Danger");

        var hour = DateTime.Today.AddHours(season.PeakHour).ToString("t", CultureInfo.CurrentCulture);
        RhythmTitle.Text = RewindNames.Rhythm(season.Rhythm);
        RhythmTitle.Foreground = Brush($"{accent}200");
        RhythmBody.Text = RewindNames.RhythmBody(season.Rhythm);
        RhythmPeakText.Text = t("rewind.rhythm.peak_hour", new { hour });
        RhythmPeakHour.Text = hour;
        RhythmIcon.Data = this.FindResource("Hourglass") as Geometry;
        RhythmClock.Values = season.RacesByHour;
        RhythmClock.Accent = Color($"{accent}300");

        _slides.Add(
            new(
                RhythmSlide,
                accent,
                ["editor/enter"],
                token => Reveal(RhythmClock, RewindClockChart.ProgressProperty, TimeSpan.FromSeconds(2.4), TimeSpan.FromSeconds(0.4), token)
            )
        );
    }

    private void AddMarathon(RewindSeason season)
    {
        var session = season.LongestSession;
        var duration = session.Duration;
        var length =
            duration.TotalHours >= 1
                ? $"{t("time.hours", count: (int)duration.TotalHours)} {t("time.minutes", count: duration.Minutes)}"
                : t("time.minutes", count: Math.Max(1, (int)duration.TotalMinutes));
        MarathonCounter.Value = session.Races;
        MarathonTitle.Text = t("rewind.marathon.title");
        MarathonDuration.Text = length.Replace("  ", " ");
        MarathonBody.Text = t("rewind.marathon.body", new { date = session.Start.ToString("d MMMM", CultureInfo.CurrentCulture) });

        var streak = season.LongestWinStreak;
        StreakBlock.IsVisible = streak >= 2;
        StreakText.Text = t("rewind.marathon.streak", count: streak);
        StreakDots.Children.Clear();
        var lights = new List<Control>();
        for (var i = 0; i < Math.Min(streak, MaxStreakLights); i++)
        {
            var light = new Ellipse
            {
                Width = 14,
                Height = 14,
                Fill = Brush(i == Math.Min(streak, MaxStreakLights) - 1 ? "Danger300" : "Danger500"),
                RenderTransformOrigin = RelativePoint.Center,
            };
            lights.Add(light);
            StreakDots.Children.Add(light);
        }

        if (streak > MaxStreakLights)
            StreakDots.Children.Add(
                new TextBlock
                {
                    Text = "+",
                    FontSize = 12,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brush("Danger300"),
                }
            );

        _slides.Add(
            new(
                MarathonSlide,
                "Danger",
                ["editor/body_shape"],
                token =>
                {
                    Count(MarathonCounter, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(0.3), token);
                    for (var i = 0; i < lights.Count; i++)
                        Pop(lights[i], TimeSpan.FromSeconds(1.5 + i * 0.045), token);
                }
            )
        );
    }

    private void AddMain(RewindLifetime lifetime)
    {
        var character = lifetime.Character!;
        var name = RewindNames.Character(character.Value);
        MainCharacter.Text = name;
        CharacterRing.Share = CharacterShare.Value = character.Share;
        CharacterRingLabel.Text = name;
        MainCharacterBody.Text = t("rewind.main.character", new { name, share = character.Share });
        MainVehicleRow.IsVisible = MainVehicleBody.IsVisible = VehicleRingPanel.IsVisible = lifetime.Vehicle is not null;
        if (lifetime.Vehicle is { } vehicle)
        {
            var vehicleName = RewindNames.Vehicle(vehicle.Value);
            MainVehicle.Text = vehicleName;
            VehicleRing.Share = VehicleShare.Value = vehicle.Share;
            VehicleRingLabel.Text = vehicleName;
            MainVehicleBody.Text = t("rewind.main.vehicle", new { name = vehicleName, share = vehicle.Share });
        }

        _slides.Add(
            new(
                MainSlide,
                "Brand",
                ["editor/randomize"],
                token =>
                {
                    Reveal(CharacterRing, RewindRing.ProgressProperty, TimeSpan.FromSeconds(1.6), TimeSpan.FromSeconds(0.5), token);
                    Count(CharacterShare, TimeSpan.FromSeconds(1.6), TimeSpan.FromSeconds(0.5), token);
                    Reveal(VehicleRing, RewindRing.ProgressProperty, TimeSpan.FromSeconds(1.6), TimeSpan.FromSeconds(0.9), token);
                    Count(VehicleShare, TimeSpan.FromSeconds(1.6), TimeSpan.FromSeconds(0.9), token);
                }
            )
        );
    }

    private void AddLifetime(RewindLifetime lifetime)
    {
        LifetimeTitle.Text = t(
            "rewind.lifetime.title",
            new { races = lifetime.Races.ToString("N0"), wins = lifetime.FirstPlaces.ToString("N0") }
        );
        var counters = new List<RewindCounter>();
        LifetimeTiles.Children.Clear();
        void Tile(string label, double value, string suffix = "") => counters.Add(AddTile(LifetimeTiles, label, value, suffix));

        Tile(t("rewind.lifetime.tricks"), lifetime.Tricks);
        Tile(t("rewind.lifetime.distance"), Math.Floor(lifetime.Distance));
        Tile(t("rewind.lifetime.hits_dealt"), lifetime.ItemHitsDealt);
        Tile(t("rewind.lifetime.hits_taken"), lifetime.ItemHitsReceived);
        Tile(t("rewind.lifetime.first_place"), lifetime.PercentInFirst, "%");
        Tile(t("rewind.card.online_races"), lifetime.OnlineRaces);

        AroundEarth.IsVisible = EarthIcon.IsVisible = lifetime.Distance >= EarthKilometres;
        AroundEarth.Text = t("rewind.lifetime.around_earth", new { times = (lifetime.Distance / EarthKilometres).ToString("0.#") });

        _slides.Add(
            new(
                LifetimeSlide,
                "Blue",
                ["editor/favorite_color"],
                token =>
                {
                    for (var i = 0; i < counters.Count; i++)
                        Count(counters[i], TimeSpan.FromSeconds(1.4), TimeSpan.FromSeconds(0.7 + i * 0.12), token);
                }
            )
        );
    }

    private void AddRank(int rank, int? vr)
    {
        RankCounter.Value = rank;
        RankBody.Text = t("rewind.rank.body", new { vr = vr?.ToString("N0") ?? "?" });
        _slides.Add(new(RankSlide, "Warning", ["editor/favorite"]));
    }

    private void AddPeak(RewindCommunity community)
    {
        PeakTitle.Text = community.PeakOnlineAt.ToString("dddd d MMMM", CultureInfo.CurrentCulture);
        PeakCounter.Value = community.PeakOnline;
        PeakBody.Text = t("rewind.community.peak.body", new { rooms = community.FullRooms, size = RewindCommunity.RoomSize });

        // A little room per 12 racers, its seats lit in all sorts of colours.
        string[] shades = ["Danger300", "Warning300", "Blue300", "Brand300", "Danger200", "Warning200"];
        var faded = new SolidColorBrush(Colors.White, 0.08);
        PeakRooms.Children.Clear();
        var rooms = new List<Control>();
        for (var room = 0; room * RewindCommunity.RoomSize < community.PeakOnline; room++)
        {
            var racers = Math.Min(RewindCommunity.RoomSize, community.PeakOnline - room * RewindCommunity.RoomSize);
            var seats = new UniformGrid
            {
                Columns = 4,
                Rows = 3,
                Margin = new Thickness(6, 5),
            };
            for (var seat = 0; seat < RewindCommunity.RoomSize; seat++)
                seats.Children.Add(
                    new Ellipse
                    {
                        Width = 6,
                        Height = 6,
                        Fill = seat < racers ? Brush(shades[(room * 5 + seat * 7) % shades.Length]) : faded,
                    }
                );

            var box = new Border
            {
                Width = 44,
                Height = 32,
                Margin = new Thickness(0, 0, 7, 7),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Colors.White, 0.06),
                BorderBrush = new SolidColorBrush(Colors.White, 0.14),
                BorderThickness = new Thickness(1),
                RenderTransformOrigin = RelativePoint.Center,
                Child = seats,
            };
            rooms.Add(box);
            PeakRooms.Children.Add(box);
        }

        _slides.Add(
            new(
                PeakSlide,
                "Danger",
                ["editor/favorite"],
                token =>
                {
                    Count(PeakCounter, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(0.3), token);
                    // The rooms fill up in a wave from the top left.
                    for (var i = 0; i < rooms.Count; i++)
                        Pop(rooms[i], TimeSpan.FromSeconds(0.45 + (i % PeakRooms.Columns + i / PeakRooms.Columns) * 0.07), token);
                }
            )
        );
    }

    private void AddNonstop(RewindCommunity community)
    {
        var culture = CultureInfo.CurrentCulture;
        NonstopCounter.Value = community.Races;
        NonstopPace.Text = t("rewind.community.nonstop.pace", new { seconds = community.SecondsPerRace });
        NonstopBody.Text = t(
            "rewind.community.nonstop.body",
            new { weekday = culture.DateTimeFormat.GetDayName(community.BusiestWeekday) }
        );
        NonstopSince.Text = t("rewind.community.since", new { date = community.CountedSince.ToString("d MMMM", culture) });

        NonstopTiles.Children.Clear();
        RewindCounter[] counters =
        [
            AddTile(NonstopTiles, t("rewind.community.nonstop.players"), community.Players),
            AddTile(NonstopTiles, t("rewind.community.nonstop.per_day"), community.RacesPerDay),
        ];
        var bars = FillWeekBars(NonstopWeek, community.RacesByWeekday, community.BusiestWeekday, 104);

        _slides.Add(
            new(
                NonstopSlide,
                "Blue",
                ["editor/enter"],
                token =>
                {
                    Count(NonstopCounter, TimeSpan.FromSeconds(2.4), TimeSpan.FromSeconds(0.3), token);
                    for (var i = 0; i < counters.Length; i++)
                        Count(counters[i], TimeSpan.FromSeconds(1.6), TimeSpan.FromSeconds(0.8 + i * 0.15), token);
                    for (var i = 0; i < bars.Count; i++)
                        Grow(bars[i], TimeSpan.FromSeconds(1 + i * 0.07), token);
                }
            )
        );
    }

    private void AddFavourites(RewindCommunity community)
    {
        var culture = CultureInfo.CurrentCulture;
        var winner = community.TopCharacters[0];
        var name = RewindNames.Character(winner.Value);
        FavouritesTitle.Text = t("rewind.community.favourites.title", new { name });
        FavouriteTrack.Text = community.TopTrack;
        FavouriteTrackRaces.Text = t("rewind.community.favourites.races", new { races = community.TopTrackRaces.ToString("N0") });
        FavouriteCombo.Text = t(
            "rewind.community.favourites.combo_name",
            new { character = RewindNames.Character(community.ComboCharacter), vehicle = RewindNames.Vehicle(community.ComboVehicle) }
        );
        FavouriteComboPicks.Text = t("rewind.community.favourites.picks", new { picks = community.ComboPicks.ToString("N0") });
        FavouritesBody.IsVisible = community.TopCharacters.Count > 1;
        if (community.TopCharacters.Count > 1)
            FavouritesBody.Text = t(
                "rewind.community.favourites.body",
                new
                {
                    name = RewindNames.Character(community.TopCharacters[1].Value),
                    races = community.TopCharacters[1].Races.ToString("N0"),
                }
            );

        // The number, one slot machine reel per digit.
        Reels.Children.Clear();
        var reels = new List<(Control Strip, double Stop)>();
        foreach (var character in winner.Races.ToString("N0", culture))
        {
            if (!char.IsDigit(character))
            {
                Reels.Children.Add(
                    new TextBlock
                    {
                        Text = character.ToString(),
                        FontSize = ReelFontSize,
                        FontWeight = FontWeight.Black,
                        LineHeight = ReelHeight,
                        Height = ReelHeight,
                        Foreground = ReelInk(),
                        Margin = new Thickness(-1, 0, -1, 0),
                    }
                );
                continue;
            }

            // Each reel spins round a few laps (later ones a lap more, so they all spin about as fast) and stops on its digit.
            var laps = 2 + reels.Count;
            var stop = -((laps * 10) + (character - '0')) * ReelHeight;
            var strip = new TextBlock
            {
                Text = string.Join('\n', Enumerable.Range(0, (laps + 1) * 10).Select(i => i % 10)),
                FontSize = ReelFontSize,
                FontWeight = FontWeight.Black,
                LineHeight = ReelHeight,
                Foreground = ReelInk(),
                TextAlignment = TextAlignment.Center,
                Width = ReelWidth,
                RenderTransform = new TranslateTransform(0, stop),
            };
            reels.Add((strip, stop));
            var shade = Color("Neutral950");
            Reels.Children.Add(
                new Border
                {
                    Width = ReelWidth,
                    Height = ReelHeight,
                    Margin = new Thickness(2, 0),
                    CornerRadius = new CornerRadius(10),
                    Background = new SolidColorBrush(Colors.White, 0.06),
                    BorderBrush = new SolidColorBrush(Colors.White, 0.1),
                    BorderThickness = new Thickness(1),
                    ClipToBounds = true,
                    Child = new Panel
                    {
                        Children =
                        {
                            new Canvas { Children = { strip } },
                            // The window of a slot machine: digits fade out at the top and bottom edge.
                            new Border
                            {
                                IsHitTestVisible = false,
                                Background = new LinearGradientBrush
                                {
                                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                                    GradientStops =
                                    {
                                        new GradientStop(Avalonia.Media.Color.FromArgb(0xCC, shade.R, shade.G, shade.B), 0),
                                        new GradientStop(Avalonia.Media.Color.FromArgb(0, shade.R, shade.G, shade.B), 0.22),
                                        new GradientStop(Avalonia.Media.Color.FromArgb(0, shade.R, shade.G, shade.B), 0.78),
                                        new GradientStop(Avalonia.Media.Color.FromArgb(0xCC, shade.R, shade.G, shade.B), 1),
                                    },
                                },
                            },
                        },
                    },
                }
            );
        }

        // What a number that big means.
        FavouriteFacts.Children.Clear();
        var facts = new List<Control>();
        var factCounters = new List<RewindCounter>();
        var perDay = community.PerDay(winner.Races);
        var years = community.YearsOfRacing(winner.Races);
        Control Fact(string icon, string shade, Control value, string text)
        {
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"),
                Children =
                {
                    new Border
                    {
                        Width = 42,
                        Height = 42,
                        CornerRadius = new CornerRadius(9999),
                        Background = new SolidColorBrush(Color(shade), 0.16),
                        BorderBrush = new SolidColorBrush(Color(shade), 0.45),
                        BorderThickness = new Thickness(1),
                        Child = new PathIcon
                        {
                            Data = this.FindResource(icon) as Geometry,
                            Width = 18,
                            Height = 18,
                            Foreground = Brush(shade),
                        },
                    },
                },
            };
            value.VerticalAlignment = VerticalAlignment.Center;
            value.Margin = new Thickness(14, 0, 12, 0);
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            var words = new TextBlock
            {
                Text = text,
                FontSize = 13,
                LineHeight = 17,
                Foreground = Brush("Neutral300"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(words, 2);
            row.Children.Add(words);
            facts.Add(row);
            FavouriteFacts.Children.Add(row);
            return row;
        }

        RewindCounter Number(double value, string shade, string format = "N0", string suffix = "")
        {
            var counter = new RewindCounter
            {
                Value = value,
                Format = format,
                Suffix = suffix,
                FontSize = 30,
                FontWeight = FontWeight.Black,
                LetterSpacing = -1,
                Foreground = Brush(shade),
            };
            factCounters.Add(counter);
            return counter;
        }

        Fact("Hourglass", "Warning300", Number(perDay, "Warning200"), t("rewind.community.favourites.per_day", new { name }));
        Fact(
            "Play",
            "Danger300",
            Number(community.SecondsBetween(winner.Races), "Danger200", "0.0", " s"),
            t("rewind.community.favourites.every", new { name })
        );
        Fact(
            "Global",
            "Blue300",
            Number(Math.Floor(years), "Blue200", suffix: " " + t("rewind.community.favourites.years_unit")),
            t("rewind.community.favourites.years", new { minutes = RewindCommunity.MinutesPerRace })
        );

        // A light for every year of it.
        var yearLights = new List<Control>();
        var yearStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(56, -2, 0, 0),
        };
        for (var year = 0; year < Math.Ceiling(years); year++)
        {
            var whole = year + 1 <= years;
            var light = new Border
            {
                Width = whole ? 19 : 19 * (years - year),
                Height = 12,
                CornerRadius = new CornerRadius(3),
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color("Blue200"), 0), new GradientStop(Color("Blue500"), 1) },
                },
                RenderTransformOrigin = RelativePoint.Center,
            };
            yearLights.Add(light);
            yearStrip.Children.Add(light);
        }

        facts.Add(yearStrip);
        FavouriteFacts.Children.Add(yearStrip);

        _slides.Add(
            new(
                FavouritesSlide,
                "Warning",
                ["editor/randomize"],
                token =>
                {
                    // The reels stop one after another, left to right.
                    for (var i = 0; i < reels.Count; i++)
                        Roll(reels[i].Strip, reels[i].Stop, TimeSpan.FromSeconds(1.1 + i * 0.22), TimeSpan.FromSeconds(0.3), token);
                    var landed = TimeSpan.FromSeconds(0.3 + 1.1 + Math.Max(0, reels.Count - 1) * 0.22);

                    for (var i = 0; i < facts.Count - 1; i++)
                    {
                        var at = landed + TimeSpan.FromSeconds(0.25 + i * 0.55);
                        Enter(facts[i], at, token);
                        Count(factCounters[i], TimeSpan.FromSeconds(1.2), at, token);
                    }

                    var lightsAt = landed + TimeSpan.FromSeconds(0.25 + (facts.Count - 2) * 0.55 + 0.3);
                    for (var i = 0; i < yearLights.Count; i++)
                        Pop(yearLights[i], lightsAt + TimeSpan.FromSeconds(i * 0.06), token);

                    var tilesAt = lightsAt + TimeSpan.FromSeconds(yearLights.Count * 0.06 + 0.2);
                    Enter(TrackTile, tilesAt, token);
                    Enter(ComboTile, tilesAt + TimeSpan.FromSeconds(0.15), token);
                    Enter(FavouritesBody, tilesAt + TimeSpan.FromSeconds(0.3), token);
                }
            )
        );
    }

    /// <summary>Gold, shading down over every line of a reel.</summary>
    private static LinearGradientBrush ReelInk() =>
        new()
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Absolute),
            EndPoint = new RelativePoint(0, ReelHeight, RelativeUnit.Absolute),
            SpreadMethod = GradientSpreadMethod.Repeat,
            GradientStops =
            {
                new GradientStop(Avalonia.Media.Color.Parse("#FFF3B5"), 0),
                new GradientStop(Avalonia.Media.Color.Parse("#EEC21E"), 0.55),
                new GradientStop(Avalonia.Media.Color.Parse("#C79A2A"), 1),
            },
        };

    /// <summary>A bar per day of the week, starting where the week starts here; returns the bars to grow.</summary>
    private List<Border> FillWeekBars(UniformGrid host, IReadOnlyList<int> perWeekday, DayOfWeek busiestDay, double tallest)
    {
        var culture = CultureInfo.CurrentCulture;
        host.Children.Clear();
        var bars = new List<Border>();
        var most = Math.Max(1, perWeekday.Max());
        for (var i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)(((int)culture.DateTimeFormat.FirstDayOfWeek + i) % 7);
            var busiest = day == busiestDay;
            var bar = new Border
            {
                Width = 44,
                Height = Math.Max(8, tallest * perWeekday[(int)day] / (double)most),
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = busiest ? Brush("Blue400") : new SolidColorBrush(Colors.White, 0.13),
                RenderTransformOrigin = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            };
            bars.Add(bar);
            host.Children.Add(
                new DockPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            [DockPanel.DockProperty] = Dock.Bottom,
                            Text = culture.DateTimeFormat.GetShortestDayName(day),
                            FontSize = 11,
                            FontWeight = busiest ? FontWeight.Bold : FontWeight.Normal,
                            Foreground = busiest ? Brush("Blue200") : Brush("Neutral500"),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 6, 0, 0),
                        },
                        new StackPanel
                        {
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Spacing = 6,
                            Children =
                            {
                                new TextBlock
                                {
                                    Text = perWeekday[(int)day].ToString("N0"),
                                    FontSize = 12,
                                    FontWeight = FontWeight.Bold,
                                    Foreground = Brush("Blue200"),
                                    HorizontalAlignment = HorizontalAlignment.Center,
                                    IsVisible = busiest,
                                },
                                bar,
                            },
                        },
                    },
                }
            );
        }

        return bars;
    }

    /// <summary>A labelled number in a little box that counts up with the slide.</summary>
    private RewindCounter AddTile(Panel tiles, string label, double value, string suffix = "")
    {
        var counter = new RewindCounter
        {
            Value = value,
            Suffix = suffix,
            FontSize = 32,
            FontWeight = FontWeight.Black,
            Foreground = Brush("Neutral50"),
        };
        tiles.Children.Add(
            new Border
            {
                Classes = { "Tile" },
                Padding = new Thickness(16, 14),
                Margin = new Thickness(0, 0, 10, 10),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = label,
                            FontSize = 13,
                            Foreground = Brush("Neutral400"),
                        },
                        counter,
                    },
                },
            }
        );
        return counter;
    }

    private void AddFinale(RewindRecap recap)
    {
        FinaleTitle.Text = t("rewind.finale.title", new { year = recap.Year + 1 });
        _slides.Add(new(FinaleSlide, "Brand", ["editor/save"]));
    }

    #endregion

    #region Playing

    private void Show(int index)
    {
        if (index < 0 || index >= _slides.Count)
            return;

        var changed = index != _current;
        _current = index;
        _slideAnimations?.Cancel();
        _slideAnimations = new CancellationTokenSource();
        var token = _slideAnimations.Token;
        var slide = _slides[index];

        foreach (var other in _slides)
            other.Panel.Classes.Set("Shown", other == slide);
        ApplyAccent(slide.Accent);
        if (changed && _animate)
            Sweep(slide.Accent);

        if (_animate)
            slide.Play?.Invoke(token);
        UpdateHint();
        UpdateSegments();

        if (slide.MiiReaction.Length > 0)
            _ = ReactAsync(slide.MiiReaction, token);
    }

    private async Task ReactAsync(string[] folders, CancellationToken token)
    {
        try
        {
            await Task.Delay(ReactionDelay, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        StageMii.Play(folders);
    }

    private void Next()
    {
        if (_current < _slides.Count - 1)
            Show(_current + 1);
    }

    private void Previous() => Show(Math.Max(0, _current - 1));

    private void UpdateSegments()
    {
        for (var i = 0; i < _segmentFills.Count; i++)
        {
            if (_segmentFills[i].RenderTransform is ScaleTransform scale)
                scale.ScaleX = i <= _current ? 1 : 0;
        }
    }

    private void UpdateHint()
    {
        Hint.IsVisible = _current < _slides.Count - 1;
        HintText.Text = $"{t("rewind.hint.next")}  ·  {t("rewind.hint.keys")}";
    }

    #endregion

    #region Looks

    private static string SecondAccent(string accent) =>
        accent switch
        {
            "Brand" => "Blue",
            "Warning" => "Brand",
            "Danger" => "Blue",
            _ => "Brand",
        };

    /// <summary>The light behind the slide crossfades to the slide's colours.</summary>
    private void ApplyAccent(string accent)
    {
        var (topIn, topOut) = _glowFlip ? (GlowTopA, GlowTopB) : (GlowTopB, GlowTopA);
        var (bottomIn, bottomOut) = _glowFlip ? (GlowBottomA, GlowBottomB) : (GlowBottomB, GlowBottomA);
        _glowFlip = !_glowFlip;
        topIn.Background = Light(Color($"{accent}400"), 0x55);
        bottomIn.Background = Light(Color($"{SecondAccent(accent)}500"), 0x3A);
        topIn.Opacity = bottomIn.Opacity = 1;
        topOut.Opacity = bottomOut.Opacity = 0;
        MiiFloor.Background = Light(Color($"{accent}300"), 0x70);
    }

    /// <summary>Three wheel trails in the new colours race across behind the slide, like the home screen's.</summary>
    private async void Sweep(string accent)
    {
        _sweep?.Cancel();
        var sweep = new CancellationTokenSource();
        _sweep = sweep;

        WheelTrail[] trails = [SweepTrail1, SweepTrail2, SweepTrail3];
        string[] shades = ["400", "600", "200"];
        string[] wheels = ["700", "800", "600"];
        var runs = new List<Task>();
        for (var i = 0; i < trails.Length; i++)
        {
            var trail = trails[i];
            trail.Background = Brush(accent + shades[i]);
            trail.Foreground = Brush(accent + wheels[i]);
            trail.IsVisible = true;
            var animation = new Animation
            {
                Duration = TimeSpan.FromSeconds(1.05),
                Delay = TimeSpan.FromMilliseconds(70 * i),
                Easing = new SineEaseInOut(),
                FillMode = FillMode.Both,
                Children =
                {
                    new KeyFrame
                    {
                        Cue = new Cue(0),
                        Setters =
                        {
                            new Setter(WheelTrail.ExtendedHeightProperty, 1100d),
                            new Setter(WheelTrail.WheelRotationProperty, 0d),
                        },
                    },
                    new KeyFrame
                    {
                        Cue = new Cue(1),
                        Setters =
                        {
                            new Setter(WheelTrail.ExtendedHeightProperty, -2300d),
                            new Setter(WheelTrail.WheelRotationProperty, 720d),
                        },
                    },
                },
            };
            runs.Add(animation.RunAsync(trail, sweep.Token));
        }

        try
        {
            await Task.WhenAll(runs);
        }
        catch (OperationCanceledException) { }

        if (_sweep != sweep)
            return;
        foreach (var trail in trails)
            trail.IsVisible = false;
    }

    private void Count(RewindCounter counter, TimeSpan duration, TimeSpan delay, CancellationToken token) =>
        _ = RewindMotion.PlayAsync(counter, RewindCounter.ProgressProperty, duration, delay, token, new QuarticEaseOut());

    private static void Reveal(
        Animatable target,
        AvaloniaProperty<double> property,
        TimeSpan duration,
        TimeSpan delay,
        CancellationToken token
    ) => _ = RewindMotion.PlayAsync(target, property, duration, delay, token, new CubicEaseInOut());

    /// <summary>A bar grows up from the bottom.</summary>
    private static void Grow(Control bar, TimeSpan delay, CancellationToken token) =>
        _ = new Animation
        {
            Duration = TimeSpan.FromSeconds(0.7),
            Delay = delay,
            Easing = new BackEaseOut(),
            FillMode = FillMode.Both,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(ScaleTransform.ScaleYProperty, 0d) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(ScaleTransform.ScaleYProperty, 1d) } },
            },
        }.RunAsync(bar, token);

    /// <summary>A light pops on.</summary>
    private static void Pop(Control light, TimeSpan delay, CancellationToken token) =>
        _ = new Animation
        {
            Duration = TimeSpan.FromSeconds(0.45),
            Delay = delay,
            Easing = new BackEaseOut(),
            FillMode = FillMode.Both,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0),
                    Setters =
                    {
                        new Setter(OpacityProperty, 0d),
                        new Setter(ScaleTransform.ScaleXProperty, 0d),
                        new Setter(ScaleTransform.ScaleYProperty, 0d),
                    },
                },
                new KeyFrame
                {
                    Cue = new Cue(1),
                    Setters =
                    {
                        new Setter(OpacityProperty, 1d),
                        new Setter(ScaleTransform.ScaleXProperty, 1d),
                        new Setter(ScaleTransform.ScaleYProperty, 1d),
                    },
                },
            },
        }.RunAsync(light, token);

    /// <summary>A slot machine reel spins and settles on its number.</summary>
    private static void Roll(Control strip, double stop, TimeSpan duration, TimeSpan delay, CancellationToken token) =>
        _ = new Animation
        {
            Duration = duration,
            Delay = delay,
            Easing = new CubicEaseOut(),
            FillMode = FillMode.Both,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(TranslateTransform.YProperty, 0d) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(TranslateTransform.YProperty, stop) } },
            },
        }.RunAsync(strip, token);

    /// <summary>Slides in from the left.</summary>
    private static void Enter(Control target, TimeSpan delay, CancellationToken token) =>
        _ = new Animation
        {
            Duration = TimeSpan.FromSeconds(0.55),
            Delay = delay,
            Easing = new QuinticEaseOut(),
            FillMode = FillMode.Both,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0),
                    Setters = { new Setter(OpacityProperty, 0d), new Setter(TranslateTransform.XProperty, -34d) },
                },
                new KeyFrame
                {
                    Cue = new Cue(1),
                    Setters = { new Setter(OpacityProperty, 1d), new Setter(TranslateTransform.XProperty, 0d) },
                },
            },
        }.RunAsync(target, token);

    private static RadialGradientBrush Light(Color color, byte alpha) =>
        new()
        {
            GradientStops =
            {
                new GradientStop(Avalonia.Media.Color.FromArgb(alpha, color.R, color.G, color.B), 0),
                new GradientStop(Avalonia.Media.Color.FromArgb((byte)(alpha / 3), color.R, color.G, color.B), 0.45),
                new GradientStop(Avalonia.Media.Color.FromArgb(0, color.R, color.G, color.B), 1),
            },
        };

    private Color Color(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is Color color ? color : Colors.White;

    private SolidColorBrush Brush(string key) => new(Color(key));

    #endregion

    #region Input

    private void Root_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        Focus();
        if (e.InitialPressMouseButton != MouseButton.Left || _current < 0 || !SlideHost.IsVisible)
            return;
        if (e.GetPosition(Root).X < Root.Bounds.Width * BackZone)
            Previous();
        else
            Next();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_current < 0)
        {
            if (e.Key == Key.Escape)
                Close();
            return;
        }

        switch (e.Key)
        {
            case Key.Right
            or Key.PageDown
            or Key.Enter
            or Key.Space:
                Next();
                break;
            case Key.Left
            or Key.PageUp:
                Previous();
                break;
            case Key.Escape:
                Close();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void Close_OnClick(object? sender, RoutedEventArgs e) => Close();

    private void Close() => _navigation.NavigateTo(_request.ReturnTo);

    private void WatchAgain_OnClick(object? sender, RoutedEventArgs e)
    {
        Show(0);
        StageMii.Play("editor/enter");
    }

    private async void SaveCard_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_recap is not { } recap)
            return;

        var name = string.Concat(recap.PlayerName.Split(System.IO.Path.GetInvalidFileNameChars())).Trim();
        var path = await _files.SaveFileAsync(
            t("rewind.save.title"),
            [new FilePickerFileType("PNG") { Patterns = ["*.png"] }],
            string.IsNullOrEmpty(name) ? $"Rewind {recap.Year}.png" : $"Rewind {recap.Year} - {name}.png"
        );
        if (path is null)
            return;

        try
        {
            // 1080 x 1350: the card at 2.5x.
            var size = new Size(ExportCard.Width, ExportCard.Height);
            using var bitmap = new RenderTargetBitmap(new PixelSize(1080, 1350), new Vector(96 * 2.5, 96 * 2.5));
            ExportCard.Measure(size);
            ExportCard.Arrange(new Rect(size));
            bitmap.Render(ExportCard);
            bitmap.Save(path, PngBitmapEncoderOptions.Default);
            ViewUtils.ShowSnackbar(t("rewind.save.saved"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ViewUtils.ShowSnackbar(t("rewind.save.failed"), ViewUtils.SnackbarType.Danger);
        }
    }

    #endregion
}
