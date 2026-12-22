using Avalonia.Controls;
using Avalonia.Media.Imaging;
using WheelWizard.RewindWrapped.Domain;

namespace WheelWizard.RewindWrapped.Views;

public sealed record RewindCardTile(string Label, string Value);

/// <summary>The card a Rewind ends on: who you are and your year's best numbers, made to be saved and shared.</summary>
public partial class RewindShareCard : UserControl
{
    private const int MaxTiles = 6;

    public RewindShareCard()
    {
        InitializeComponent();
    }

    public void Fill(RewindRecap recap, Bitmap? miiPicture)
    {
        TitleText.Text = $"REWIND {recap.Year}";
        NameText.Text = recap.PlayerName;
        FriendCodeText.Text = recap.FriendCode;
        MiiPicture.Source = miiPicture;

        var vr = recap.Season?.EndVr;
        VrRow.IsVisible = vr is not null;
        VrText.Text = vr?.ToString("N0");
        RankPill.IsVisible = recap.LeaderboardRank is not null;
        RankText.Text = recap.LeaderboardRank is { } rank ? $"#{rank:N0}" : null;
        RangeText.Text = recap.Season is { } season ? $"{season.From:d MMM} – {season.To:d MMM yyyy}" : recap.Year.ToString();
        Tiles.ItemsSource = TilesFor(recap).Take(MaxTiles).ToList();
    }

    private static IEnumerable<RewindCardTile> TilesFor(RewindRecap recap)
    {
        if (recap.Season is { } season)
        {
            yield return new(t("rewind.card.online_races"), season.Races.ToString("N0"));
            yield return new(t("rewind.card.vr_won"), $"+{season.VrGained:N0}");
            yield return new(t("rewind.card.peak_vr"), season.PeakVr.ToString("N0"));
            yield return new(t("rewind.card.best_day"), $"{season.BestDay.VrChange:+#,0;-#,0;0} · {season.BestDay.Date:d MMM}");
        }

        if (recap.Lifetime is { } lifetime)
        {
            if (lifetime.Character is { } character)
                yield return new(t("rewind.card.main"), RewindNames.Character(character.Value));
            if (recap.Season is null)
            {
                yield return new(t("rewind.card.races"), lifetime.Races.ToString("N0"));
                yield return new(t("rewind.card.wins"), lifetime.FirstPlaces.ToString("N0"));
            }
        }

        if (recap.Season is { } rhythmSeason)
            yield return new(t("rewind.card.rhythm"), RewindNames.Rhythm(rhythmSeason.Rhythm));
        if (recap.Lifetime is { Vehicle: { } vehicle })
            yield return new(t("rewind.card.ride"), RewindNames.Vehicle(vehicle.Value));
    }
}
