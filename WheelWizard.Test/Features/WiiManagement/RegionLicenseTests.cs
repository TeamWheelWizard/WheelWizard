using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.CustomDistributions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.RrRooms;
using WheelWizard.Settings;
using WheelWizard.Shared.Binary;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Polling;
using WheelWizard.Shared.Processes;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;
using WheelWizard.WiiManagement.MiiManagement;

namespace WheelWizard.Test.Features.WiiManagement;

public class RegionLicenseTests
{
    [Fact]
    public void RegionSummaries_KeepSparseSlotIndexes_AndDoNotChangeActiveData()
    {
        var (service, fs, settings) = Create();
        AddSave(fs, MarioKartWiiEnums.Regions.Europe, 0, 3);
        AddSave(fs, MarioKartWiiEnums.Regions.Japan, 2);
        var users = service.LicenseCollection.Users;
        var profiles = service.GetRegionLicenses();
        Assert.Equal(3, profiles.Count);
        Assert.Equal(new[] { 0, 3 }, profiles.Where(p => p.Region == MarioKartWiiEnums.Regions.Europe).Select(p => p.Slot));
        Assert.Equal("Slot 3", profiles.Single(p => p.Region == MarioKartWiiEnums.Regions.Japan).Name);
        Assert.Same(users, service.LicenseCollection.Users);
        Assert.Empty(users);
        Assert.DoesNotContain(settings.ReceivedCalls(), call => call.GetMethodInfo().Name == "Set");
    }

    [Fact]
    public void RegionSummaries_IncludeAtMostFourProfilesPerRegion()
    {
        var (service, fs, _) = Create();
        foreach (var region in Enum.GetValues<MarioKartWiiEnums.Regions>().Where(r => r != MarioKartWiiEnums.Regions.None))
            AddSave(fs, region, 0, 1, 2, 3);
        Assert.Equal(16, service.GetRegionLicenses().Count);
    }

    [Fact]
    public void RegionSummaries_IgnoreTruncatedAndEmptySaves()
    {
        var (service, fs, _) = Create();
        AddSave(fs, MarioKartWiiEnums.Regions.Europe);
        fs.Directory.CreateDirectory("/saves/RMCJ");
        fs.File.WriteAllText("/saves/RMCJ/rksys.dat", "RKSD0006");
        Assert.Empty(service.GetRegionLicenses());
    }

    [Theory]
    [InlineData(1208)]
    [InlineData(1216)] // Includes the pending race marker.
    public void LoadLicense_PrefersCurrentRatingsAfterMigration(int fileSize)
    {
        var (service, fs, _) = Create();
        AddSave(fs, MarioKartWiiEnums.Regions.Europe, 0);
        var legacy = new byte[1608];
        Convert.FromHexString("5252525400010064000000014248000042C8000000000001").CopyTo(legacy, 0);
        fs.Directory.CreateDirectory("/nand/shared2/Pulsar/RetroRewind6");
        fs.File.WriteAllBytes("/nand/shared2/Pulsar/RetroRewind6/RRRating.pul", legacy);
        Assert.True(service.LoadLicense().IsSuccess);
        Assert.Equal((5000u, 10000u), (service.GetUserData(0).Vr, service.GetUserData(0).Br));

        var current = new byte[fileSize];
        Convert.FromHexString("5252525400020064").CopyTo(current, 0);
        BigEndianBinary.WriteUInt32BigEndian(current, 1196, 1);
        BigEndianBinary.WriteUInt32BigEndian(current, 1200, 25862);
        BigEndianBinary.WriteUInt32BigEndian(current, 1204, 75001);
        fs.Directory.CreateDirectory("/nand/shared2/Pulsar/RRRating");
        fs.File.WriteAllBytes("/nand/shared2/Pulsar/RRRating/RRRating.pul", current);
        Assert.True(service.LoadLicense().IsSuccess);
        Assert.Equal((25862u, 75001u), (service.GetUserData(0).Vr, service.GetUserData(0).Br));
    }

    [Theory]
    [InlineData(1207, 2, 100)]
    [InlineData(1608, 3, 100)]
    [InlineData(1208, 2, 99)]
    [InlineData(1208, 1, 100)]
    public void ReadRating_RejectsInvalidLayout(int size, ushort version, ushort capacity)
    {
        var data = new byte[size];
        BigEndianBinary.WriteUInt32BigEndian(data, 0, 0x52525254);
        BigEndianBinary.WriteUInt16BigEndian(data, 4, version);
        BigEndianBinary.WriteUInt16BigEndian(data, 6, capacity);
        BigEndianBinary.WriteUInt32BigEndian(data, 8, 1);
        Assert.Null(new RrRatingReader().ReadRatingFromFile(data, 1));
    }

    private static void AddSave(MockFileSystem fs, MarioKartWiiEnums.Regions region, params int[] slots)
    {
        var data = new byte[0x2BC000];
        Encoding.ASCII.GetBytes("RKSD0006").CopyTo(data, 0);
        foreach (var slot in slots)
        {
            var offset = 8 + slot * 0x8CC0;
            Encoding.ASCII.GetBytes("RKPD").CopyTo(data, offset);
            Encoding.BigEndianUnicode.GetBytes($"Slot {slot + 1}").CopyTo(data, offset + 0x14);
            BigEndianBinary.WriteUInt32BigEndian(data, offset + 0x5C, (uint)(slot + 1));
        }
        var path = $"/saves/{GameRegion.GetGameId(region)}/rksys.dat";
        fs.Directory.CreateDirectory(fs.Path.GetDirectoryName(path)!);
        fs.File.WriteAllBytes(path, data);
    }

    private static (GameLicenseSingletonService, MockFileSystem, ISettingsManager) Create()
    {
        var fs = new MockFileSystem();
        var paths = Substitute.For<ICustomDistributionPaths>();
        paths.SaveFolderPath.Returns("/saves");
        var settings = Substitute.For<ISettingsManager>();
        var miis = Substitute.For<IMiiDbService>();
        miis.GetByAvatarId(Arg.Any<uint>()).Returns(Fail("Missing Mii"));
        var dolphinPaths = Substitute.For<IDolphinPaths>();
        var gameNand = Substitute.For<IGameNandLocator>();
        gameNand.Current.Returns(new GameNand("/nand", GameNandKind.Dolphin));
        var saveRegions = Substitute.For<ISaveRegionService>();
        saveRegions.ResolveActiveRegion("/saves").Returns(MarioKartWiiEnums.Regions.Europe);
        var service = new GameLicenseSingletonService(
            miis,
            fs,
            Substitute.For<IRrBadgeSingletonService>(),
            new RrRatingReader(),
            settings,
            saveRegions,
            dolphinPaths,
            gameNand,
            paths,
            Substitute.For<IRoomPresence>(),
            Substitute.For<IProcessLauncher>(),
            Substitute.For<IRuntimeEnvironment>(),
            Substitute.For<IUnixProcessService>(),
            Substitute.For<IPollingScheduler>(),
            System.TimeProvider.System,
            NullLogger<GameLicenseSingletonService>.Instance
        );
        return (service, fs, settings);
    }
}
