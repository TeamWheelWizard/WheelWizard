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
                    && change.Path.StartsWith("/data/Recomp/Nand/", StringComparison.Ordinal)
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
                    change.FileSystemType == FileSystemTypes.File && change.Path.StartsWith("/data/Recomp/Nand/", StringComparison.Ordinal)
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
