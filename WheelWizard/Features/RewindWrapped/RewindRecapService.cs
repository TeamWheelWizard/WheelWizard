using WheelWizard.RewindWrapped.Domain;
using WheelWizard.RrRooms;
using WheelWizard.Shared.Services;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.RewindWrapped;

public interface IRewindRecapService
{
    /// <summary>The year a Rewind looks back on now: this year, or last year in early January.</summary>
    int CurrentYear { get; }

    /// <summary>Whether the Rewind is in season (December and the first weeks of January), when the app invites you to it.</summary>
    bool IsInSeason { get; }

    Task<RewindRecap> BuildAsync(int licenseIndex, CancellationToken cancellationToken = default);
}

public sealed class RewindRecapService(IGameLicenseSingletonService licenses, IApiCaller<IRwfcApi> rwfc, TimeProvider time)
    : IRewindRecapService
{
    private DateTime LocalNow => TimeZoneInfo.ConvertTime(time.GetUtcNow(), time.LocalTimeZone).DateTime;

    public int CurrentYear => LocalNow is { Month: 1, Day: <= 15 } now ? now.Year - 1 : LocalNow.Year;

    public bool IsInSeason => LocalNow is { Month: 12 } or { Month: 1, Day: <= 15 };

    public async Task<RewindRecap> BuildAsync(int licenseIndex, CancellationToken cancellationToken = default)
    {
        var year = CurrentYear;
        var license = licenses.GetUserData(licenseIndex);
        var friendCode = license.FriendCode;
        var recap = new RewindRecap
        {
            Year = year,
            PlayerName = license.NameOfMii,
            FriendCode = friendCode,
            Mii = license.Mii,
            Lifetime = RewindRecapBuilder.BuildLifetime(license.Statistics),
        };
        if (string.IsNullOrWhiteSpace(friendCode) || friendCode.All(c => c is '0' or '-'))
            return recap;

        // Everything since the 1st of January (history the server doesn't have simply isn't returned).
        var days = (int)Math.Ceiling((LocalNow - new DateTime(year, 1, 1)).TotalDays) + 1;
        var historyTask = rwfc.CallApiAsync(api => api.GetPlayerVrHistoryAsync(friendCode, days));
        var profileTask = rwfc.CallApiAsync(api => api.GetPlayerProfileAsync(friendCode));
        await Task.WhenAll(historyTask, profileTask).WaitAsync(cancellationToken);

        var history = historyTask.Result;
        var profile = profileTask.Result;
        return recap with
        {
            Season = history.IsSuccess ? RewindRecapBuilder.BuildSeason(history.Value.History, year, time.LocalTimeZone) : null,
            SeasonUnavailable = history.IsFailure,
            LeaderboardRank = profile.IsSuccess && profile.Value.Rank > 0 ? profile.Value.Rank : null,
            CurrentVr = profile.IsSuccess ? profile.Value.Vr : null,
        };
    }
}
