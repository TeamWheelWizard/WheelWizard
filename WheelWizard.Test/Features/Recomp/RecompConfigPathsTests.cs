using Microsoft.Extensions.Logging;
using Testably.Abstractions.Testing;
using WheelWizard.CustomDistributions;
using WheelWizard.Dolphin.Discovery;
using WheelWizard.Recomp;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;

namespace WheelWizard.Test.Features.Recomp;

public class RecompConfigPathsTests
{
    [Fact]
    public void ApplyPaths_WritesTheCurrentRetroRewindAndNandFolders()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/data/RetroRewind/RetroRewind6");
        fixture.Fs.Directory.CreateDirectory("/dolphin/Wii");
        fixture.UseDolphinData.Set(true, skipSave: true);

        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);

        Assert.Equal("/data/RetroRewind/RetroRewind6", fixture.RetroRewindRoot.Get());
        Assert.Equal("/dolphin/Wii", fixture.NandRoot.Get());
    }

    [Fact]
    public void ApplyPaths_FollowsAMovedRetroRewind_AndKeepsTheSetupValueWhenNothingIsInstalled()
    {
        var fixture = new Fixture();
        fixture.RetroRewindRoot.Set("/old/Load/Riivolution/WheelWizard/RetroRewind6", skipSave: true);

        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        Assert.Equal("/old/Load/Riivolution/WheelWizard/RetroRewind6", fixture.RetroRewindRoot.Get());

        fixture.Fs.Directory.CreateDirectory("/data/RetroRewind/RetroRewind6");
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        Assert.Equal("/data/RetroRewind/RetroRewind6", fixture.RetroRewindRoot.Get());
    }

    [Fact]
    public void ApplyPaths_KeepsAFilesystemRootNand_AndDropsOnlyTrailingSeparators()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/data/RetroRewind/RetroRewind6");
        fixture.UseDolphinData.Set(true, skipSave: true);
        fixture.NandOverride.Set("/", skipSave: true);

        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        Assert.Equal("/", fixture.NandRoot.Get());

        fixture.Fs.Directory.CreateDirectory("/nand");
        fixture.NandOverride.Set("/nand/", skipSave: true);
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        Assert.Equal("/nand", fixture.NandRoot.Get());
    }

    [Fact]
    public void ApplyPaths_KeepsAHandEditedNandRoot_UntilTheSharingChoiceChanges()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/dolphin/Wii");
        fixture.UseDolphinData.Set(true, skipSave: true);
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        Assert.Equal("/dolphin/Wii", fixture.NandRoot.Get());

        // Someone points Config.toml at another NAND by hand; launches and updates leave it alone.
        fixture.NandRoot.Set("/my/own/nand", skipSave: true);
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        Assert.Equal("/my/own/nand", fixture.NandRoot.Get());
        fixture.RecompSettings.DidNotReceive().RemoveTomlSetting(Arg.Any<string>(), "paths", "nand_root");

        // Turning sharing off in Wheel Wizard is a real change, so Wheel Wizard's answer is written again.
        fixture.UseDolphinData.Set(false, skipSave: true);
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        Assert.Equal("", fixture.NandRoot.Get());
        fixture.RecompSettings.Received(1).RemoveTomlSetting(fixture.ConfigPath, "paths", "nand_root");
    }

    [Fact]
    public void ApplyPaths_RewritesAKeyThatARecreatedConfigLost()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/dolphin/Wii");
        fixture.UseDolphinData.Set(true, skipSave: true);
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);

        fixture.NandRoot.Set("", skipSave: true);
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);

        Assert.Equal("/dolphin/Wii", fixture.NandRoot.Get());
    }

    [Fact]
    public void ApplyPaths_ReplacesItsOwnStaleRetroRewindRoot_ButKeepsAHandEditedOne()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/data/RetroRewind/RetroRewind6");
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);

        // A hand edit is kept while Wheel Wizard's Retro Rewind stays where it is.
        fixture.RetroRewindRoot.Set("/elsewhere/RetroRewind6", skipSave: true);
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        Assert.Equal("/elsewhere/RetroRewind6", fixture.RetroRewindRoot.Get());

        // Retro Rewind moves (a relocated data folder): the root follows it.
        fixture.Fs.Directory.CreateDirectory("/moved/RetroRewind/RetroRewind6");
        fixture.Distribution.RetroRewindFolderPath.Returns("/moved/RetroRewind/RetroRewind6");
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        Assert.Equal("/moved/RetroRewind/RetroRewind6", fixture.RetroRewindRoot.Get());
    }

    [Fact]
    public void ApplyPaths_FirstRun_TakesOverWhatAnOlderWheelWizardWrote()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/dolphin/Wii");
        fixture.UseDolphinData.Set(true, skipSave: true);
        fixture.NandRoot.Set("/older/wheelwizard/value", skipSave: true);

        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);

        Assert.Equal("/dolphin/Wii", fixture.NandRoot.Get());
        Assert.Equal("/dolphin/Wii", fixture.AppliedNandRoot.Get());
        Assert.True(fixture.NandRootApplied.Get());
    }

    [Fact]
    public void CopyNand_KeepsTheEarlierCopy_AsATimestampedBackup()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/dolphin/Wii/title");
        fixture.Fs.File.WriteAllText("/dolphin/Wii/title/rksys.dat", "dolphin");
        fixture.Fs.Directory.CreateDirectory("/data/Recomp/Nand/title");
        fixture.Fs.File.WriteAllText("/data/Recomp/Nand/title/rksys.dat", "wiicompiled progress");

        Assert.True(fixture.Service.CopyNandForRecomp().IsSuccess);

        Assert.Equal("dolphin", fixture.Fs.File.ReadAllText("/data/Recomp/Nand/title/rksys.dat"));
        var backup = Assert.Single(fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.backup-*"));
        Assert.Equal("wiicompiled progress", fixture.Fs.File.ReadAllText($"{backup}/title/rksys.dat"));

        // A second copy in the same second never replaces the first backup.
        Assert.True(fixture.Service.CopyNandForRecomp().IsSuccess);
        Assert.Contains(
            fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.backup-*"),
            folder => fixture.Fs.File.ReadAllText($"{folder}/title/rksys.dat") == "wiicompiled progress"
        );
    }

    [Fact]
    public void CopyNand_ThatFails_PutsTheEarlierCopyBack()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/dolphin/Wii/title");
        fixture.Fs.File.WriteAllText("/dolphin/Wii/title/rksys.dat", "dolphin");
        fixture.Fs.Directory.CreateDirectory("/data/Recomp/Nand/title");
        fixture.Fs.File.WriteAllText("/data/Recomp/Nand/title/rksys.dat", "wiicompiled progress");
        using (
            fixture.Fs.Intercept.Event(
                _ => throw new IOException("The disk is full."),
                change =>
                    change.ChangeType == WatcherChangeTypes.Changed
                    && change.FileSystemType == FileSystemTypes.File
                    && change.Path.StartsWith("/data/Recomp/Nand.staging-", StringComparison.Ordinal)
            )
        )
        {
            Assert.True(fixture.Service.CopyNandForRecomp().IsFailure);
        }

        Assert.Equal("wiicompiled progress", fixture.Fs.File.ReadAllText("/data/Recomp/Nand/title/rksys.dat"));
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.backup-*"));
    }

    [Fact]
    public void CopyNand_ThatFails_SaysWhyAndLogsTheCause()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/dolphin/Wii/title");
        fixture.Fs.File.WriteAllText("/dolphin/Wii/title/rksys.dat", "dolphin");
        var cause = new IOException("The process cannot access the file because it is being used by another process.");
        WheelWizard.Shared.OperationResult result;
        using (
            fixture.Fs.Intercept.Event(
                _ => throw cause,
                change =>
                    change.FileSystemType == FileSystemTypes.File
                    && change.Path.StartsWith("/data/Recomp/Nand.staging-", StringComparison.Ordinal)
            )
        )
        {
            result = fixture.Service.CopyNandForRecomp();
        }

        Assert.True(result.IsFailure);
        Assert.Equal($"Wheel Wizard could not copy the Dolphin Wii data folder: {cause.Message}", result.Error.Message);
        Assert.Contains(
            fixture.Logger.ReceivedCalls(),
            call =>
                call.GetMethodInfo().Name == nameof(ILogger.Log)
                && call.GetArguments()[0] is LogLevel.Error
                && ReferenceEquals(call.GetArguments()[3], cause)
        );
    }

    [Theory]
    [InlineData("/data")]
    [InlineData("/data/Recomp")]
    [InlineData("/data/Recomp/Nand")]
    [InlineData("/data/Recomp/Nand/Wii")]
    public void CopyNand_RefusesAWiiFolderThatOverlapsTheCopy(string nandRoot)
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory(nandRoot + "/title");
        fixture.Fs.File.WriteAllText(nandRoot + "/title/rksys.dat", "dolphin");
        fixture.NandOverride.Set(nandRoot, skipSave: true);

        var result = fixture.Service.CopyNandForRecomp();

        Assert.True(result.IsFailure);
        Assert.Equal(
            "Wheel Wizard could not copy the Dolphin Wii data folder because it overlaps the folder WiiCompiled keeps its copy in.",
            result.Error.Message
        );
        Assert.Equal("dolphin", fixture.Fs.File.ReadAllText(nandRoot + "/title/rksys.dat"));
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.backup-*"));
    }

    [Fact]
    public void CopyNand_RefusesAWiiFolderLinkedToTheCopy()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/data/Recomp/Nand/title");
        fixture.Fs.File.WriteAllText("/data/Recomp/Nand/title/rksys.dat", "wiicompiled progress");
        fixture.Fs.Directory.CreateDirectory("/dolphin");
        fixture.Fs.Directory.CreateSymbolicLink("/dolphin/Wii", "/data/Recomp/Nand");
        fixture.NandOverride.Set("/dolphin/Wii", skipSave: true);

        var result = fixture.Service.CopyNandForRecomp();

        Assert.True(result.IsFailure);
        Assert.Equal("wiicompiled progress", fixture.Fs.File.ReadAllText("/data/Recomp/Nand/title/rksys.dat"));
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.backup-*"));
    }

    [Fact]
    public void CopyNand_RefusesACopyFolderReachedThroughALinkedParent()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/elsewhere");
        fixture.Fs.Directory.Move("/data/Recomp", "/elsewhere/Recomp");
        fixture.Fs.Directory.CreateSymbolicLink("/data/Recomp", "/elsewhere/Recomp");
        fixture.Fs.Directory.CreateDirectory("/elsewhere/Recomp/Nand/title");
        fixture.Fs.File.WriteAllText("/elsewhere/Recomp/Nand/title/rksys.dat", "wiicompiled progress");
        fixture.NandOverride.Set("/elsewhere/Recomp/Nand", skipSave: true);

        var result = fixture.Service.CopyNandForRecomp();

        Assert.True(result.IsFailure);
        Assert.Equal("wiicompiled progress", fixture.Fs.File.ReadAllText("/elsewhere/Recomp/Nand/title/rksys.dat"));
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/elsewhere/Recomp", "Nand.backup-*"));
    }

    [Fact]
    public void CopyNand_RefusesAMissingCopyFolderLinkedIntoTheWiiFolder()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/real/Wii/title");
        fixture.Fs.File.WriteAllText("/real/Wii/title/rksys.dat", "dolphin");
        fixture.Fs.Directory.Move("/data/Recomp", "/real/Wii/Recomp");
        fixture.Fs.Directory.CreateSymbolicLink("/data/Recomp", "/real/Wii/Recomp");
        fixture.NandOverride.Set("/real/Wii", skipSave: true);

        var result = fixture.Service.CopyNandForRecomp();

        Assert.True(result.IsFailure);
        Assert.False(fixture.Fs.Directory.Exists("/real/Wii/Recomp/Nand"));
        Assert.Equal("dolphin", fixture.Fs.File.ReadAllText("/real/Wii/title/rksys.dat"));
    }

    [Fact]
    public void CopyNand_ThatCannotMoveTheEarlierCopyAside_LeavesItAlone()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/dolphin/Wii/title");
        fixture.Fs.File.WriteAllText("/dolphin/Wii/title/rksys.dat", "dolphin");
        fixture.Fs.Directory.CreateDirectory("/data/Recomp/Nand/title");
        fixture.Fs.File.WriteAllText("/data/Recomp/Nand/title/rksys.dat", "wiicompiled progress");
        using (
            fixture.Fs.Intercept.Event(
                _ => throw new IOException("The file is in use."),
                change => change.ChangeType == WatcherChangeTypes.Renamed && change.FileSystemType == FileSystemTypes.Directory
            )
        )
        {
            Assert.True(fixture.Service.CopyNandForRecomp().IsFailure);
        }

        Assert.Equal("wiicompiled progress", fixture.Fs.File.ReadAllText("/data/Recomp/Nand/title/rksys.dat"));
    }

    [Fact]
    public void NandChoice_IsRemembered_AndInferredFromExistingWiiCompiledData()
    {
        var fixture = new Fixture(withConfig: false);
        Assert.False(fixture.Service.HasNandChoice);

        fixture.Service.SetSharingEnabled(false);
        Assert.True(fixture.Service.HasNandChoice);

        fixture.Service.ForgetNandChoice();
        Assert.False(fixture.Service.HasNandChoice);

        // A setup from before the choice was remembered: WiiCompiled's own NAND is there.
        fixture.Fs.Directory.CreateDirectory("/data/Recomp/UserData/NAND");
        Assert.True(fixture.Service.HasNandChoice);
    }

    [Fact]
    public void NandChoices_ShareCopyAndPrivate_SetTheMatchingFlags()
    {
        var data = Substitute.For<IRecompDolphinDataService>();
        data.CopyNandForRecomp().Returns(Ok());

        data.ApplyNandChoice(RecompNandChoice.Share);
        data.Received(1).SetSharingEnabled(true);

        data.ApplyNandChoice(RecompNandChoice.Copy);
        Received.InOrder(() =>
        {
            data.CopyNandForRecomp();
            data.SetCopyEnabled(true);
            data.SetSharingEnabled(false);
        });

        data.CopyNandForRecomp().Returns(Fail("disk full"));
        data.ClearReceivedCalls();
        Assert.True(data.ApplyNandChoice(RecompNandChoice.Copy).IsFailure);
        data.DidNotReceive().SetCopyEnabled(Arg.Any<bool>());
    }

    private const string SettingsFile = "/title/00000001/00000002/data/setting.txt";
    private const string Clone = "/data/Recomp/Nand";
    private const string Shared = "/dolphin/Wii";

    private static Fixture WithSettings(string root, byte[] bytes)
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory(root + "/title/00000001/00000002/data");
        fixture.Fs.File.WriteAllBytes(root + SettingsFile, bytes);
        fixture.Fs.File.WriteAllText(root + "/rksys.dat", "save");
        fixture.Fs.File.WriteAllText(root + "/RFL_DB.dat", "miis");
        fixture.Service.SetSharingEnabled(root == Shared);
        fixture.Service.SetCopyEnabled(root == Clone);
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        return fixture;
    }

    [Theory]
    [InlineData(Shared)]
    [InlineData(Clone)]
    public void RepairNand_OnlySetsAsideBlankSettingsInTheCopy(string root)
    {
        var fixture = WithSettings(root, new byte[256]);
        if (root == Shared)
        {
            fixture.Fs.Directory.CreateDirectory(Clone);
            fixture.Fs.File.WriteAllText(Clone + "/rksys.dat", "older save");
        }

        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());
        Assert.True(fixture.Service.RepairNand(repair, null).IsSuccess);

        Assert.True(fixture.Service.CopyEnabled);
        Assert.False(fixture.Service.IsSharingEnabled);
        Assert.Equal(Clone, fixture.NandRoot.Get());
        Assert.Equal("save", fixture.Fs.File.ReadAllText(Clone + "/rksys.dat"));
        Assert.Equal("miis", fixture.Fs.File.ReadAllText(Clone + "/RFL_DB.dat"));
        Assert.False(fixture.Fs.File.Exists(Clone + SettingsFile));
        var backup = Assert.Single(fixture.Fs.Directory.GetFiles(Clone, "setting.txt.backup-*", SearchOption.AllDirectories));
        Assert.Equal(new byte[256], fixture.Fs.File.ReadAllBytes(backup));
        Assert.Null(fixture.Service.CheckNandForRepair());
        if (root == Shared)
        {
            Assert.Equal(new byte[256], fixture.Fs.File.ReadAllBytes(Shared + SettingsFile));
            var previous = Assert.Single(fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.backup-*"));
            Assert.Equal("older save", fixture.Fs.File.ReadAllText(previous + "/rksys.dat"));
        }
    }

    private static byte[] Settings(string serial)
    {
        var bytes = new byte[256];
        var text = $"AREA=USA\r\nCODE=LU\r\nSERNO={serial}\r\nGAME=US\r\n";
        for (var i = 0; i < text.Length; i++)
            bytes[i] = (byte)(text[i] ^ System.Numerics.BitOperations.RotateLeft(0x73B5DBFAu, i));
        return bytes;
    }

    [Theory]
    [InlineData(Shared)]
    [InlineData(Clone)]
    public void RepairNand_RestoresBackupWithoutShorteningSerial(string root)
    {
        var original = Settings("1234567890");
        var fixture = WithSettings(root, original);
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());
        Assert.False(repair.CanRegenerate);
        Assert.True(fixture.Service.RepairNand(repair, null).IsFailure);
        Assert.Equal(original, fixture.Fs.File.ReadAllBytes(root + SettingsFile));

        var valid = Settings("012345678");
        fixture.Fs.File.WriteAllBytes("/backup", valid);
        var result = fixture.Service.RepairNand(repair, "/backup");
        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(valid, fixture.Fs.File.ReadAllBytes(Clone + SettingsFile));
        Assert.Equal(valid, fixture.Fs.File.ReadAllBytes("/backup"));
        var backup = Assert.Single(fixture.Fs.Directory.GetFiles(Clone, "setting.txt.backup-*", SearchOption.AllDirectories));
        Assert.Equal(original, fixture.Fs.File.ReadAllBytes(backup));
        Assert.Null(fixture.Service.CheckNandForRepair());
        if (root == Shared)
            Assert.Equal(original, fixture.Fs.File.ReadAllBytes(Shared + SettingsFile));
    }

    [Fact]
    public void RepairNand_RefusesInvalidBackupsAndChangedSettings()
    {
        var fixture = WithSettings(Shared, new byte[256]);
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());
        foreach (
            var bytes in new[]
            {
                new byte[255],
                new byte[256],
                new byte[257],
                Settings("000000000"),
                Settings("12A"),
                Settings("1234567890"),
            }
        )
        {
            fixture.Fs.File.WriteAllBytes("/backup", bytes);
            Assert.True(fixture.Service.RepairNand(repair, "/backup").IsFailure);
        }
        fixture.Fs.File.WriteAllBytes(Shared + SettingsFile, Settings("123456789"));
        Assert.True(fixture.Service.RepairNand(repair, null).IsFailure);
        Assert.True(fixture.Service.IsSharingEnabled);
        Assert.False(fixture.Fs.Directory.Exists(Clone));
    }

    [Fact]
    public void RepairNand_SkipsUnrelatedFilesAndCustomRoots()
    {
        var fixture = WithSettings(Clone, new byte[256]);
        fixture.NandRoot.Set("/custom", skipSave: true);
        Assert.Null(fixture.Service.CheckNandForRepair());
        fixture.NandRoot.Set(Clone, skipSave: true);
        foreach (var bytes in new[] { new byte[255], new byte[257], Settings("123456789"), Settings("000000000"), Settings("12A") })
        {
            fixture.Fs.File.WriteAllBytes(Clone + SettingsFile, bytes);
            Assert.Null(fixture.Service.CheckNandForRepair());
        }
    }

    [Fact]
    public void RepairNand_RefusesLinkedSettingsAndPreservesDolphin()
    {
        var fixture = WithSettings(Clone, new byte[256]);
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());
        fixture.Fs.Directory.CreateDirectory(Shared);
        fixture.Fs.Directory.Move(Clone + "/title", Shared + "/title");
        fixture.Fs.Directory.CreateSymbolicLink(Clone + "/title", Shared + "/title");

        Assert.True(fixture.Service.RepairNand(repair, null).IsFailure);
        Assert.Equal(new byte[256], fixture.Fs.File.ReadAllBytes(Shared + SettingsFile));
    }

    [Fact]
    public void RepairNand_AllowsUnrelatedDolphinLinksWhenRepairingOnlyTheCopy()
    {
        var fixture = WithSettings(Clone, new byte[256]);
        fixture.Fs.Directory.CreateDirectory(Shared);
        fixture.Fs.Directory.CreateDirectory("/other");
        fixture.Fs.File.WriteAllText("/other/miis", "original");
        fixture.Fs.Directory.CreateSymbolicLink(Shared + "/shared2", "/other");
        fixture.Fs.Directory.CreateSymbolicLink("/other/back", Shared);
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());

        var result = fixture.Service.RepairNand(repair, null);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("original", fixture.Fs.File.ReadAllText("/other/miis"));
        Assert.False(fixture.Fs.File.Exists(Clone + SettingsFile));
    }

    [Fact]
    public void CopyNand_RefusesMovingTheTargetOfDolphinsMiiLink()
    {
        var fixture = WithSettings(Shared, new byte[256]);
        fixture.Fs.Directory.CreateDirectory(Clone + "/StoredMiis");
        fixture.Fs.File.WriteAllText(Clone + "/StoredMiis/RFL_DB.dat", "miis");
        fixture.Fs.Directory.CreateDirectory(Shared + "/shared2/menu");
        fixture.Fs.Directory.CreateSymbolicLink(Shared + "/shared2/menu/Face", Clone + "/StoredMiis");

        Assert.True(fixture.Service.CopyNandForRecomp().IsFailure);
        Assert.Equal("miis", fixture.Fs.File.ReadAllText(Clone + "/StoredMiis/RFL_DB.dat"));
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.backup-*"));
    }

    [Fact]
    public void RepairNand_AllowsDolphinMiisLinkedIntoTheCopy()
    {
        var fixture = WithSettings(Clone, new byte[256]);
        const string face = "/shared2/menu/Face";
        fixture.Fs.Directory.CreateDirectory(Clone + face);
        fixture.Fs.File.WriteAllText(Clone + face + "/RFL_DB.dat", "miis");
        fixture.Fs.Directory.CreateDirectory(Shared + "/shared2/menu");
        fixture.Fs.Directory.CreateSymbolicLink(Shared + face, Clone + face);
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());

        var result = fixture.Service.RepairNand(repair, null);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("miis", fixture.Fs.File.ReadAllText(Clone + face + "/RFL_DB.dat"));
        Assert.False(fixture.Fs.File.Exists(Clone + SettingsFile));
    }

    [Fact]
    public void RepairNand_RefusesNestedLinksBackToThePrivateSettings()
    {
        var fixture = WithSettings(Clone, new byte[256]);
        fixture.Fs.Directory.CreateDirectory(Shared);
        fixture.Fs.Directory.CreateDirectory("/other");
        fixture.Fs.Directory.CreateSymbolicLink(Shared + "/title", "/other");
        fixture.Fs.Directory.CreateSymbolicLink("/other/00000001", Clone + "/title/00000001");
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());

        Assert.True(fixture.Service.RepairNand(repair, null).IsFailure);
        Assert.Equal(new byte[256], fixture.Fs.File.ReadAllBytes(Clone + SettingsFile));
    }

    [Fact]
    public void RepairNand_LeavesThePreviousCopyInPlaceUntilTheReplacementIsReady()
    {
        var fixture = WithSettings(Shared, new byte[256]);
        fixture.Service.SetCopyEnabled(true);
        fixture.Fs.Directory.CreateDirectory(Clone);
        fixture.Fs.File.WriteAllText(Clone + "/rksys.dat", "previous");
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());
        string? activeSave = null;
        using (
            fixture.Fs.Intercept.Event(
                _ =>
                {
                    activeSave = fixture.Fs.File.ReadAllText(Clone + "/rksys.dat");
                    throw new IOException("interrupted");
                },
                change => change.FileSystemType == FileSystemTypes.File && change.ChangeType == WatcherChangeTypes.Renamed
            )
        )
        {
            Assert.True(fixture.Service.RepairNand(repair, null).IsFailure);
        }

        Assert.Equal("previous", activeSave);
        Assert.Equal("previous", fixture.Fs.File.ReadAllText(Clone + "/rksys.dat"));
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.staging-*"));
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.backup-*"));
    }

    [Fact]
    public void RepairNand_FailedPublishRestoresPreviousCopy()
    {
        var fixture = WithSettings(Shared, new byte[256]);
        fixture.Fs.Directory.CreateDirectory(Clone);
        fixture.Fs.File.WriteAllText(Clone + "/rksys.dat", "previous");
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());
        var moves = 0;
        using (
            fixture.Fs.Intercept.Event(
                _ =>
                {
                    if (++moves == 2)
                        throw new IOException("locked");
                },
                change => change.FileSystemType == FileSystemTypes.Directory && change.ChangeType == WatcherChangeTypes.Renamed
            )
        )
        {
            Assert.True(fixture.Service.RepairNand(repair, null).IsFailure);
        }
        Assert.True(fixture.Service.IsSharingEnabled);
        Assert.Equal("previous", fixture.Fs.File.ReadAllText(Clone + "/rksys.dat"));
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.staging-*"));
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.backup-*"));
    }

    [Fact]
    public void InterruptedSwap_LeavesWiiDataToolsOnTheSharedNandUntilTheCopyIsRestored()
    {
        var fixture = WithSettings(Shared, new byte[256]);
        fixture.Service.SetCopyEnabled(true);
        var backup = Clone + ".backup-20261226-000000";
        fixture.Fs.Directory.CreateDirectory(backup);

        Assert.True(fixture.Service.SwitchToPrivateNand().IsFailure);
        Assert.True(fixture.Service.IsSharingEnabled);
        Assert.Equal(Shared, fixture.Service.NandFolderPath);
        Assert.Equal(Shared, fixture.NandRoot.Get());

        fixture.Fs.Directory.Move(backup, Clone);
        Assert.True(fixture.Service.SwitchToPrivateNand().IsSuccess);
        Assert.False(fixture.Service.IsSharingEnabled);
        Assert.Equal(Clone, fixture.Service.NandFolderPath);
        Assert.Equal(Clone, fixture.NandRoot.Get());
    }

    [Fact]
    public void SwitchToPrivateNand_WithoutACopyUsesTheRuntimeNand()
    {
        var fixture = WithSettings(Shared, new byte[256]);
        fixture.Fs.Directory.CreateDirectory(Clone + ".backup-20261226-000000");

        Assert.True(fixture.Service.SwitchToPrivateNand().IsSuccess);
        Assert.False(fixture.Service.IsSharingEnabled);
        Assert.Null(fixture.Service.NandFolderPath);
        Assert.Equal("", fixture.NandRoot.Get());
    }

    [Fact]
    public void InterruptedSwap_DoesNotSwitchToAnEmptyNandWhenSharingIsDisabled()
    {
        var fixture = WithSettings(Shared, new byte[256]);
        fixture.Service.SetCopyEnabled(true);
        var backup = Clone + ".backup-20261226-000000";
        fixture.Fs.Directory.CreateDirectory(backup);
        fixture.Fs.File.WriteAllText(backup + "/rksys.dat", "previous");
        fixture.Fs.Directory.CreateDirectory(Clone + ".staging-test");
        fixture.Service.SetSharingEnabled(false);

        Assert.True(fixture.Service.ApplySelectedNand().IsFailure);
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsFailure);
        fixture.RecompSettings.DidNotReceive().RemoveTomlSetting(fixture.ConfigPath, "paths", "nand_root");
        Assert.Equal(Shared, fixture.NandRoot.Get());

        fixture.Fs.Directory.Move(backup, Clone);
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        Assert.Equal(Clone, fixture.NandRoot.Get());
    }

    [Fact]
    public void RepairNand_ReportsSelectedCopyWhenConfigWriteFailsAndRetriesOnLaunch()
    {
        var fixture = WithSettings(Shared, new byte[256]);
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());
        fixture.NandRoot.SetValidation(path => path != Clone);

        var result = fixture.Service.RepairNand(repair, null);

        Assert.True(result.IsFailure);
        Assert.Contains("selected", result.Error.Message);
        Assert.True(fixture.Service.CopyEnabled);
        Assert.False(fixture.Service.IsSharingEnabled);
        fixture.NandRoot.SetValidation(_ => true);
        Assert.True(fixture.Service.ApplyPathsToRecompConfig().IsSuccess);
        Assert.Equal(Clone, fixture.NandRoot.Get());
        Assert.Null(fixture.Service.CheckNandForRepair());
    }

    [Fact]
    public void RepairNand_FailedSettingsWriteLeavesOnlyTheOriginal()
    {
        var fixture = WithSettings(Clone, new byte[256]);
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());
        fixture.Fs.File.WriteAllBytes("/backup", Settings("123456789"));
        using (
            fixture.Fs.Intercept.Event(
                _ => throw new IOException("disk full"),
                change =>
                    change.ChangeType == WatcherChangeTypes.Changed
                    && change.Path.StartsWith(Clone + SettingsFile + ".", StringComparison.Ordinal)
            )
        )
        {
            Assert.True(fixture.Service.RepairNand(repair, "/backup").IsFailure);
        }

        Assert.Equal(new byte[256], fixture.Fs.File.ReadAllBytes(Clone + SettingsFile));
        Assert.Single(fixture.Fs.Directory.GetFiles(Clone, "setting.txt*", SearchOption.AllDirectories));
    }

    [Fact]
    public void RepairNand_FailedPreferenceSaveRestoresFlagsAndPreviousCopy()
    {
        var fixture = WithSettings(Shared, new byte[256]);
        fixture.Fs.Directory.CreateDirectory(Clone);
        fixture.Fs.File.WriteAllText(Clone + "/rksys.dat", "previous");
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());
        fixture.UseDolphinData.SetValidation(value => value);

        Assert.True(fixture.Service.RepairNand(repair, null).IsFailure);

        Assert.True(fixture.Service.IsSharingEnabled);
        Assert.False(fixture.Service.CopyEnabled);
        Assert.Equal(Shared, fixture.NandRoot.Get());
        Assert.Equal("previous", fixture.Fs.File.ReadAllText(Clone + "/rksys.dat"));
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.backup-*"));
    }

    [Fact]
    public void RepairNand_RefusesDolphinTitleLinkedIntoCopy()
    {
        var fixture = WithSettings(Clone, new byte[256]);
        fixture.Fs.Directory.CreateDirectory(Shared);
        fixture.Fs.Directory.CreateSymbolicLink(Shared + "/title", Clone + "/title");
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());

        Assert.True(fixture.Service.RepairNand(repair, null).IsFailure);
        Assert.Equal(new byte[256], fixture.Fs.File.ReadAllBytes(Clone + SettingsFile));
    }

    [Fact]
    public void RepairNand_RefusesDolphinMiisLinkedIntoPreviousCopy()
    {
        var fixture = WithSettings(Shared, new byte[256]);
        const string face = "/shared2/menu/Face";
        fixture.Fs.Directory.CreateDirectory(Clone + face);
        fixture.Fs.File.WriteAllText(Clone + face + "/RFL_DB.dat", "miis");
        fixture.Fs.Directory.CreateDirectory(Shared + "/shared2/menu");
        fixture.Fs.Directory.CreateSymbolicLink(Shared + face, Clone + face);
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());

        Assert.True(fixture.Service.RepairNand(repair, null).IsFailure);
        Assert.Equal("miis", fixture.Fs.File.ReadAllText(Clone + face + "/RFL_DB.dat"));
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/data/Recomp", "Nand.backup-*"));
        Assert.True(fixture.Service.IsSharingEnabled);
    }

    [Fact]
    public void RepairNand_FailedCloneKeepsSharingAndRestoresPreviousCopy()
    {
        var fixture = WithSettings(Shared, new byte[256]);
        fixture.Fs.Directory.CreateDirectory(Clone);
        fixture.Fs.File.WriteAllText(Clone + "/rksys.dat", "previous");
        var repair = Assert.IsType<NandRepair>(fixture.Service.CheckNandForRepair());

        using (
            fixture.Fs.Intercept.Event(
                _ => throw new IOException("locked"),
                change => change.ChangeType == WatcherChangeTypes.Renamed && change.FileSystemType == FileSystemTypes.File
            )
        )
        {
            Assert.True(fixture.Service.RepairNand(repair, null).IsFailure);
        }

        Assert.True(fixture.Service.IsSharingEnabled);
        Assert.Equal(Shared, fixture.NandRoot.Get());
        Assert.Equal("previous", fixture.Fs.File.ReadAllText(Clone + "/rksys.dat"));
        Assert.Equal(new byte[256], fixture.Fs.File.ReadAllBytes(Shared + SettingsFile));
    }

    private sealed class Fixture
    {
        public string ConfigPath => "/data/Recomp/UserData/Config.toml";
        public MockFileSystem Fs { get; } = new(options => options.SimulatingOperatingSystem(SimulationMode.Linux));
        public WhWzSetting<string> NandRoot { get; } = new("nand_root", "");
        public WhWzSetting<string> RetroRewindRoot { get; } = new("retro_rewind_root", "");
        public WhWzSetting<bool> UseDolphinData { get; } = new("UseDolphinData", false);
        public WhWzSetting<string> NandOverride { get; } = new("NandRootPath", "");
        public WhWzSetting<string> AppliedNandRoot { get; } = new("RecompAppliedNandRoot", "");
        public WhWzSetting<bool> NandRootApplied { get; } = new("RecompNandRootApplied", false);
        public IRecompSettingManager RecompSettings { get; } = Substitute.For<IRecompSettingManager>();
        public ICustomDistributionPaths Distribution { get; } = Substitute.For<ICustomDistributionPaths>();
        public ILogger<RecompDolphinDataService> Logger { get; } = Substitute.For<ILogger<RecompDolphinDataService>>();
        public RecompDolphinDataService Service { get; }

        public Fixture(bool withConfig = true)
        {
            var settings = Substitute.For<ISettingsManager>();
            var userFolder = new WhWzSetting<string>("UserFolderPath", "/dolphin");
            var copy = new WhWzSetting<bool>("CopyNand", false);
            settings.RECOMP_NAND_ROOT.Returns(NandRoot);
            settings.RECOMP_RETRO_REWIND_ROOT.Returns(RetroRewindRoot);
            settings.RECOMP_USE_DOLPHIN_DATA.Returns(UseDolphinData);
            settings.RECOMP_COPY_DOLPHIN_NAND.Returns(copy);
            settings.RECOMP_NAND_CHOICE_MADE.Returns(new WhWzSetting<bool>("RecompNandChoiceMade", false));
            settings.RECOMP_APPLIED_NAND_ROOT.Returns(AppliedNandRoot);
            settings.RECOMP_NAND_ROOT_APPLIED.Returns(NandRootApplied);
            settings.RECOMP_APPLIED_RETRO_REWIND_ROOT.Returns(new WhWzSetting<string>("RecompAppliedRetroRewindRoot", ""));
            settings.USER_FOLDER_PATH.Returns(userFolder);
            settings.DOLPHIN_LOCATION.Returns(new WhWzSetting<string>("DolphinLocation", ""));
            settings.NAND_ROOT_PATH.Returns(NandOverride);
            settings.Get(Arg.Any<Setting<string>>()).Returns(call => call.Arg<Setting<string>>().Get());
            settings.Get(Arg.Any<Setting<bool>>()).Returns(call => call.Arg<Setting<bool>>().Get());
            settings
                .Set(Arg.Any<Setting<string>>(), Arg.Any<string>(), Arg.Any<bool>())
                .Returns(call => call.Arg<Setting<string>>().Set(call.ArgAt<string>(1), skipSave: true));
            settings
                .Set(Arg.Any<Setting<bool>>(), Arg.Any<bool>(), Arg.Any<bool>())
                .Returns(call => call.Arg<Setting<bool>>().Set(call.ArgAt<bool>(1), skipSave: true));

            var paths = Substitute.For<IRecompPaths>();
            paths.ConfigFilePath.Returns(ConfigPath);
            paths.NandCopyFolderPath.Returns("/data/Recomp/Nand");
            paths.PrivateNandFolderPath.Returns("/data/Recomp/UserData/NAND");
            if (withConfig)
            {
                Fs.Directory.CreateDirectory("/data/Recomp/UserData");
                Fs.File.WriteAllText(ConfigPath, "[paths]\n");
            }

            Distribution.RetroRewindFolderPath.Returns("/data/RetroRewind/RetroRewind6");

            Service = new RecompDolphinDataService(
                settings,
                RecompSettings,
                Fs,
                Substitute.For<IDolphinDiscoveryService>(),
                paths,
                Distribution,
                System.TimeProvider.System,
                Logger
            );
        }
    }
}
