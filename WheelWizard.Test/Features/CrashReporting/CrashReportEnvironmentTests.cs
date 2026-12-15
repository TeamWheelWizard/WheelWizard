using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.CrashReporting;
using WheelWizard.CustomDistributions;
using WheelWizard.DiscImages;
using WheelWizard.DiscImages.Domain;
using WheelWizard.Dolphin.Paths;
using WheelWizard.DolphinInstaller;
using WheelWizard.Models.Mods;
using WheelWizard.Mods;
using WheelWizard.Recomp;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared;
using WheelWizard.Shared.Binary;
using WheelWizard.Shared.Platform;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;
using WheelWizard.WiiManagement.MiiManagement;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;

namespace WheelWizard.Test.Features.CrashReporting;

public class CrashReportEnvironmentTests
{
    private const string RrFolder = "/rr/RetroRewind6";
    private const string SaveFolder = "/rr/riivolution/save/RetroWFC";

    [Fact]
    public void InstallId_IsKeptBetweenReports()
    {
        var fixture = new Fixture();

        var first = Line(fixture.Describe(), "id: ");
        var second = Line(fixture.Describe(), "id: ");

        Assert.Equal(32, first.Length);
        Assert.Equal(first, second);
        Assert.NotEqual(first, Line(new Fixture().Describe(), "id: "));
    }

    [Fact]
    public void RetroRewind_ListsVersionHashesAndFolderCounts()
    {
        var fixture = new Fixture();
        fixture.Fs.File.WriteAllText($"{RrFolder}/version.txt", "6.6.1\n");
        fixture.Fs.Directory.CreateDirectory($"{RrFolder}/Binaries");
        fixture.Fs.File.WriteAllText($"{RrFolder}/Binaries/Code.pul", "code");
        fixture.Fs.Directory.CreateDirectory($"{RrFolder}/Tracks/Sub");
        fixture.Fs.File.WriteAllText($"{RrFolder}/Tracks/a.szs", "12345");
        fixture.Fs.File.WriteAllText($"{RrFolder}/Tracks/Sub/b.szs", "123");
        fixture.Fs.Directory.CreateDirectory($"{RrFolder}/Patches");
        fixture.Fs.File.WriteAllText($"{RrFolder}/Patches/kart.szs", "x");

        var text = fixture.Describe();

        Assert.Contains("version: 6.6.1\n", text);
        var hash = Convert.ToHexString(SHA256.HashData("code"u8)).ToLowerInvariant();
        Assert.Contains($"Binaries/Code.pul: 4 bytes, sha256 {hash}\n", text);
        Assert.Contains("folder Tracks: 2 files, 8 bytes\n", text);
        Assert.DoesNotContain("folder Patches", text);
    }

    [Fact]
    public void RetroRewind_UsesTheFolderTheGameRanFrom()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/custom");
        fixture.Fs.File.WriteAllText("/custom/version.txt", "6.7.0");

        Assert.Contains("version: 6.7.0\n", fixture.Environment.Describe(CrashReportSource.WiiCompiled, "/custom"));
    }

    [Fact]
    public void Licenses_SayWhichMiiIsMissing()
    {
        var fixture = new Fixture();
        fixture.Repository.HasValidChecksum().Returns(true);
        fixture.Miis.GetByAvatarId(0x80000001).Returns(new Mii());
        fixture.Miis.GetByAvatarId(0x80000002).Returns((OperationResult<Mii>)Fail("Mii block not found"));
        var save = Rksys((0, 0x80000001), (1, 0x80000002), (3, 0));
        fixture.Fs.Directory.CreateDirectory($"{SaveFolder}/RMCP");
        fixture.Fs.File.WriteAllBytes($"{SaveFolder}/RMCP/rksys.dat", save);

        var text = fixture.Describe();

        Assert.Contains("Mii database: checksum ok\n", text);
        Assert.Contains("save RMCP: checksum ok\n", text);
        Assert.Contains("  license 1: Mii found, save VR 0 BR 0, no RRRating.pul\n", text);
        Assert.Contains("  license 2: Mii NOT found (Mii block not found), save VR 0 BR 0, no RRRating.pul\n", text);
        Assert.Contains("  license 3: empty\n", text);
        Assert.Contains("  license 4: no Mii set, save VR 0 BR 0, no RRRating.pul\n", text);
    }

    [Fact]
    public void Licenses_CompareTheSaveVrWithTheRatingFileInTheGameNand()
    {
        var fixture = new Fixture();
        var save = Rksys((0, 0), (1, 0));
        BigEndianBinary.WriteUInt16BigEndian(save, 8 + 0xB0, 123);
        BigEndianBinary.WriteUInt32BigEndian(save, 8 + 0x5C, 0x1234);
        BigEndianBinary.WriteUInt32BigEndian(save, 8 + 0x8CC0 + 0x5C, 0x5678);
        BigEndianBinary.WriteUInt32BigEndian(save, 0x27FFC, Crc.ComputeCrc32(save, 0, 0x27FFC));
        fixture.Fs.Directory.CreateDirectory($"{SaveFolder}/RMCP");
        fixture.Fs.File.WriteAllBytes($"{SaveFolder}/RMCP/rksys.dat", save);
        fixture.Fs.Directory.CreateDirectory("/game-nand/shared2/Pulsar/RRRating");
        fixture.Fs.File.WriteAllBytes("/game-nand/shared2/Pulsar/RRRating/RRRating.pul", RatingFile((0x1234, 9870, 5000)));

        var text = fixture.Describe();

        Assert.Contains("  license 1: no Mii set, save VR 123 BR 0, RRRating.pul VR 9870 BR 5000\n", text);
        Assert.Contains("  license 2: no Mii set, save VR 0 BR 0, not in RRRating.pul\n", text);
    }

    [Fact]
    public void Storage_SaysWhereTheGameReadsAndWhetherDolphinsCopyMatches()
    {
        var fixture = new Fixture();
        fixture.GameNand.Current.Returns(new GameNand("/game-nand", GameNandKind.WiiCompiledPrivate));
        foreach (var nand in new[] { "/game-nand", "/dolphin/Wii" })
        {
            fixture.Fs.Directory.CreateDirectory($"{nand}/shared2/menu/FaceLib");
            fixture.Fs.Directory.CreateDirectory($"{nand}/shared2/Pulsar/RRRating");
            fixture.Fs.File.WriteAllText($"{nand}/shared2/menu/FaceLib/RFL_DB.dat", "miis");
        }
        fixture.Fs.File.WriteAllText("/game-nand/shared2/Pulsar/RRRating/RRRating.pul", "new");
        fixture.Fs.File.WriteAllText("/dolphin/Wii/shared2/Pulsar/RRRating/RRRating.pul", "old");

        var text = fixture.Describe();

        Assert.Contains("[storage]\ngame NAND: WiiCompiled's private NAND\n", text);
        Assert.Matches("Mii database: sha256 [0-9a-f]{16}, Dolphin's NAND same\n", text);
        Assert.Matches("RRRating.pul: sha256 [0-9a-f]{16}, Dolphin's NAND differs\n", text);
        Assert.Contains("RRFriend.pul: missing, Dolphin's NAND has none\n", text);
    }

    [Fact]
    public void Paths_WithForwardSlashesOnWindows_AreSentWithoutTheHomeFolder()
    {
        var fixture = new Fixture(windows: true);
        fixture.GameNand.Current.Returns(new GameNand("c:/users/alice/Wii", GameNandKind.Dolphin));

        var text = fixture.Describe();

        Assert.Contains("game NAND: ~/Wii\n", text);
        Assert.DoesNotContain("alice", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Paths_AreSentWithoutTheHomeFolder()
    {
        var fixture = new Fixture();
        fixture.GameNand.Current.Returns(new GameNand("/home/test/.local/share/WiiCompiled/NAND", GameNandKind.WiiCompiledPrivate));

        var text = fixture.Describe();

        Assert.Contains("[paths]\nmode: dolphin\nWheel Wizard data: /whwz\nRetro Rewind: /rr/RetroRewind6\n", text);
        Assert.Contains("game NAND: ~/.local/share/WiiCompiled/NAND\n", text);
        Assert.Contains("Dolphin NAND: /dolphin/Wii\n", text);
        Assert.DoesNotContain("/home/test", text);
    }

    [Fact]
    public void Licenses_FlagABrokenSaveChecksum()
    {
        var fixture = new Fixture();
        var save = Rksys();
        save[0x100] ^= 0xFF;
        fixture.Fs.Directory.CreateDirectory($"{SaveFolder}/RMCE");
        fixture.Fs.File.WriteAllBytes($"{SaveFolder}/RMCE/rksys.dat", save);

        var text = fixture.Describe();

        Assert.Contains("Mii database: missing\n", text);
        Assert.Contains("save RMCE: checksum BAD\n", text);
    }

    [Fact]
    public void Mods_ListsEnabledModsByPriority()
    {
        var fixture = new Fixture();
        fixture.Mods.Add(
            new Mod
            {
                Title = "Later",
                IsEnabled = true,
                Priority = 2,
                ModID = 77,
            }
        );
        fixture.Mods.Add(
            new Mod
            {
                Title = "Off",
                IsEnabled = false,
                Priority = 0,
            }
        );
        fixture.Mods.Add(
            new Mod
            {
                Title = "First\nline",
                IsEnabled = true,
                Priority = 1,
            }
        );

        var text = fixture.Describe();

        Assert.Contains("2 of 3 enabled\npriority 1: First line\npriority 2: Later (GameBanana 77)\n", text);
        Assert.DoesNotContain("Off", text);
    }

    [Fact]
    public void GameFile_DescribesTheDisc()
    {
        var fixture = new Fixture();
        fixture.Fs.File.WriteAllText("/game.wbfs", "disc");
        fixture
            .Discs.ReadInfo("/game.wbfs")
            .Returns((OperationResult<DiscImageInfo>)new DiscImageInfo("RMCP01", "MARIO KART Wii", 1, DiscImageFormat.Wbfs));

        var text = fixture.Describe();

        Assert.Contains("size: 4 bytes\nformat: Wbfs\ngame id: RMCP01, revision 1\ninternal name: MARIO KART Wii\n", text);
    }

    [Fact]
    public void Dolphin_ListsVersionAndSettings_OnlyForDolphinCrashes()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/dolphin-user/Config");
        fixture.Fs.File.WriteAllText(
            "/dolphin-user/Config/Dolphin.ini",
            "[General]\nNANDRootPath = /secret\n[Core]\nCPUCore = 1\nMMU = True\nGFXBackend = Vulkan\n[Interface]\nUsePanicHandlers = False\n"
        );

        var text = fixture.Environment.Describe(CrashReportSource.Dolphin);

        Assert.Contains("[dolphin]\nversion: 2606a (Supported)\nflatpak: no, wheel wizard flatpak: no\n", text);
        Assert.Contains("CPUCore: 1\nMMU: True\nCPUThread: default\nGFXBackend: Vulkan\n", text);
        Assert.Contains("UsePanicHandlers: False\n", text);
        Assert.DoesNotContain("/secret", text);
        Assert.DoesNotContain("[dolphin]", fixture.Environment.Describe(CrashReportSource.WiiCompiled));
    }

    [Fact]
    public void OneUnreadablePart_DoesNotHideTheOthers()
    {
        var fixture = new Fixture();
        fixture.ModManager.Mods.Returns(_ => throw new InvalidOperationException("busy"));
        fixture.Fs.File.WriteAllText($"{RrFolder}/version.txt", "6.6.1");

        var text = fixture.Describe();

        Assert.Contains("[mods]\ncould not be read: InvalidOperationException\n", text);
        Assert.Contains("version: 6.6.1\n", text);
    }

    private static string Line(string text, string prefix) =>
        text.Split('\n').First(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];

    private static byte[] Rksys(params (int Slot, uint AvatarId)[] licenses)
    {
        var data = new byte[0x2BC000];
        "RKSD0006"u8.CopyTo(data);
        foreach (var (slot, avatarId) in licenses)
        {
            var offset = 8 + slot * 0x8CC0;
            "RKPD"u8.CopyTo(data.AsSpan(offset));
            BigEndianBinary.WriteUInt32BigEndian(data, offset + 0x28, avatarId);
        }
        BigEndianBinary.WriteUInt32BigEndian(data, 0x27FFC, Crc.ComputeCrc32(data, 0, 0x27FFC));
        return data;
    }

    private static byte[] RatingFile(params (uint ProfileId, uint Vr, uint Br)[] entries)
    {
        var data = new byte[8 + 12 * 100];
        BigEndianBinary.WriteUInt32BigEndian(data, 0, 0x52525254);
        BigEndianBinary.WriteUInt16BigEndian(data, 4, 2);
        BigEndianBinary.WriteUInt16BigEndian(data, 6, 100);
        for (var i = 0; i < entries.Length; i++)
        {
            BigEndianBinary.WriteUInt32BigEndian(data, 8 + i * 12, entries[i].ProfileId);
            BigEndianBinary.WriteUInt32BigEndian(data, 8 + i * 12 + 4, entries[i].Vr);
            BigEndianBinary.WriteUInt32BigEndian(data, 8 + i * 12 + 8, entries[i].Br);
        }
        return data;
    }

    private sealed class Fixture
    {
        public IGameNandLocator GameNand { get; } = Substitute.For<IGameNandLocator>();
        public MockFileSystem Fs { get; } = new(options => options.SimulatingOperatingSystem(SimulationMode.Linux));
        public IDiscImageService Discs { get; } = Substitute.For<IDiscImageService>();
        public IMiiDbService Miis { get; } = Substitute.For<IMiiDbService>();
        public IMiiRepositoryService Repository { get; } = Substitute.For<IMiiRepositoryService>();
        public IModManager ModManager { get; } = Substitute.For<IModManager>();
        public ObservableCollection<Mod> Mods { get; } = [];
        public CrashReportEnvironment Environment { get; }

        public Fixture(bool windows = false)
        {
            Fs.Directory.CreateDirectory(RrFolder);
            var applicationData = Substitute.For<IApplicationDataLocation>();
            applicationData.DirectoryPath.Returns("/whwz");
            var distribution = Substitute.For<ICustomDistributionPaths>();
            distribution.RetroRewindFolderPath.Returns(RrFolder);
            distribution.SaveFolderPath.Returns(SaveFolder);
            distribution.XmlFilePath.Returns("/rr/riivolution/RetroRewind6.xml");
            var gamePath = new WhWzSetting<string>("GamePath", "/game.wbfs");
            var settings = Substitute.For<ISettingsManager>();
            settings.GAME_LOCATION.Returns(gamePath);
            settings.Get<string>(gamePath).Returns("/game.wbfs");
            Discs.ReadInfo(Arg.Any<string>()).Returns((OperationResult<DiscImageInfo>)Fail("not a disc"));
            Repository.HasValidChecksum().Returns((bool?)null);
            ModManager.Mods.Returns(Mods);
            var runtime = Substitute.For<IRuntimeEnvironment>();
            runtime.IsLinux.Returns(!windows);
            runtime.IsWindows.Returns(windows);
            runtime.GetFolderPath(System.Environment.SpecialFolder.UserProfile).Returns(windows ? @"C:\Users\Alice" : "/home/test");
            var dolphinPaths = Substitute.For<IDolphinPaths>();
            dolphinPaths.ExecutablePath.Returns("/usr/bin/dolphin-emu");
            dolphinPaths.ConfigFolderPath.Returns("/dolphin-user/Config");
            dolphinPaths.Layout.Returns(new DolphinPathLayout(Fs.Path, runtime, false, "/usr/bin/dolphin-emu", "/dolphin-user"));
            var versions = Substitute.For<IDolphinVersionService>();
            versions.CheckConfiguredDolphin().Returns((DolphinVersionStatus.Supported, "2606a"));
            dolphinPaths.WiiFolderPath.Returns("/dolphin/Wii");
            GameNand.Current.Returns(new GameNand("/game-nand", GameNandKind.Dolphin));
            Environment = new(
                Fs,
                applicationData,
                distribution,
                settings,
                Discs,
                Miis,
                Repository,
                ModManager,
                dolphinPaths,
                versions,
                GameNand,
                new RrRatingReader(),
                Substitute.For<IRecompPaths>(),
                runtime,
                NullLogger<CrashReportEnvironment>.Instance
            );
        }

        public string Describe() => Environment.Describe(CrashReportSource.WiiCompiled);
    }
}
