using System.IO.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using WheelWizard.CustomDistributions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.RrRooms;
using WheelWizard.Settings;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Polling;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;
using WheelWizard.WiiManagement.GameLicense.Domain;
using WheelWizard.WiiManagement.MiiManagement;

namespace WheelWizard.Test.Features.RrRooms;

public class RoomPresenceTests
{
    [Fact]
    public void PresenceReplacement_DoesNotRetainPlayersOrShareOwners()
    {
        var presence = new RoomPresence();
        var other = new RoomPresence();
        presence.Replace(["1111-2222-3333", "1111-2222-3333", ""]);
        Assert.True(presence.IsOnline("1111-2222-3333"));
        Assert.False(other.IsOnline("1111-2222-3333"));
        Assert.False(presence.IsOnline(""));
        presence.Replace([]);
        Assert.False(presence.IsOnline("1111-2222-3333"));
    }

    [Fact]
    public void Refresh_UpdatesBothLicenseAndFriends_AndOnlyNotifiesChanges()
    {
        var presence = new RoomPresence();
        var service = new GameLicenseSingletonService(
            Substitute.For<IMiiDbService>(),
            Substitute.For<IFileSystem>(),
            Substitute.For<IRrBadgeSingletonService>(),
            Substitute.For<IRrRatingReader>(),
            Substitute.For<ISettingsManager>(),
            Substitute.For<ISaveRegionService>(),
            Substitute.For<IDolphinPaths>(),
            Substitute.For<IGameNandLocator>(),
            Substitute.For<ICustomDistributionPaths>(),
            presence,
            Substitute.For<IProcessLauncher>(),
            Substitute.For<IRuntimeEnvironment>(),
            Substitute.For<IUnixProcessService>(),
            Substitute.For<IPollingScheduler>(),
            TimeProvider.System,
            NullLogger<GameLicenseSingletonService>.Instance
        );
        var user = new LicenseProfile
        {
            FriendCode = "user",
            Vr = 5000,
            Br = 5000,
            RegionId = 0,
            Mii = null,
            TotalRaceCount = 0,
            TotalWinCount = 0,
        };
        var friend = new FriendProfile
        {
            FriendCode = "friend",
            Vr = 5000,
            Br = 5000,
            RegionId = 0,
            Mii = null,
            Wins = 0,
            Losses = 0,
            CountryCode = 0,
        };
        user.Friends.Add(friend);
        service.LicenseCollection.Users.Add(user);
        var notifications = 0;
        user.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(user.IsOnline))
                notifications++;
        };
        friend.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(friend.IsOnline))
                notifications++;
        };

        presence.Replace(["user", "friend"]);
        service.RefreshOnlineStatus();
        service.RefreshOnlineStatus();

        Assert.True(user.IsOnline);
        Assert.True(friend.IsOnline);
        Assert.Equal(2, notifications);

        presence.Replace([]);
        service.RefreshOnlineStatus();
        Assert.False(user.IsOnline);
        Assert.False(friend.IsOnline);
        Assert.Equal(4, notifications);
    }

    [Fact]
    public async Task FailedRoomRefresh_ClearsPresenceBeforeRefreshingProfiles()
    {
        var presence = new RoomPresence();
        var rooms = Substitute.For<IRrRoomsSingletonService>();
        var leaderboard = Substitute.For<IRrLeaderboardSingletonService>();
        leaderboard.GetTopPlayersAsync(50).Returns(Ok(new List<RwfcLeaderboardEntry>()));
        var licenses = Substitute.For<IGameLicenseSingletonService>();
        licenses.ActiveCurrentFriends.Returns([]);
        var service = new TestRooms(Substitute.For<IRrBadgeSingletonService>(), rooms, leaderboard, licenses, presence);
        rooms
            .GetRoomsAsync()
            .Returns(
                Ok(
                    new List<RwfcRoomStatusRoom>
                    {
                        new()
                        {
                            Id = "room",
                            Type = "public",
                            Created = DateTime.UtcNow,
                            Players = [new() { Pid = "1", FriendCode = "1111-2222-3333" }],
                        },
                    }
                )
            );

        await service.Refresh();
        Assert.Equal(1, service.PlayerCount);
        Assert.True(presence.IsOnline("1111-2222-3333"));
        licenses.ClearReceivedCalls();
        licenses.When(owner => owner.RefreshOnlineStatus()).Do(_ => Assert.False(presence.IsOnline("1111-2222-3333")));
        rooms.GetRoomsAsync().Returns((WheelWizard.Shared.OperationResult<List<RwfcRoomStatusRoom>>)Fail("unavailable"));

        await service.Refresh();

        Assert.Empty(service.CurrentRooms);
        licenses.Received(1).RefreshOnlineStatus();
    }

    private sealed class TestRooms(
        IRrBadgeSingletonService data,
        IRrRoomsSingletonService rooms,
        IRrLeaderboardSingletonService leaderboard,
        IGameLicenseSingletonService licenses,
        IRoomPresence presence
    )
        : LiveRoomsService(
            data,
            rooms,
            leaderboard,
            licenses,
            presence,
            Substitute.For<IPollingScheduler>(),
            TimeProvider.System,
            NullLogger<LiveRoomsService>.Instance
        )
    {
        public Task Refresh() => ExecuteTaskAsync(CancellationToken.None);
    }
}
