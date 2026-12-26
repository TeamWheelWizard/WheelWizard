using WheelWizard.CrashReporting;
using WheelWizard.CustomDistributions;
using WheelWizard.Launching;
using WheelWizard.Models.Enums;
using WheelWizard.Mods;
using WheelWizard.Recomp;
using WheelWizard.Recomp.Domain;
using WheelWizard.Shared;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Test.Features.Recomp;

public class RecompLauncherTests
{
    [Fact]
    public async Task CompletedDistributionUpdate_FinishesPairedRecompEvenWhenCancelRacesCompletion()
    {
        using var fixture = new Fixture();
        fixture.Distribution.GetCurrentStatusAsync(Arg.Any<CancellationToken>()).Returns(Ok(WheelWizardStatus.OutOfDate));
        fixture
            .Distribution.UpdateAsync(Arg.Any<DistributionOperation>())
            .Returns(_ =>
            {
                fixture.Cancellation.Cancel();
                return Ok();
            });

        Assert.True((await fixture.Launcher.Update()).IsSuccess);

        await fixture
            .Install.Received(1)
            .InstallAsync(Arg.Any<IProgress<RecompInstallProgress>>(), Arg.Any<Func<Task<bool>>>(), CancellationToken.None);
        Assert.Contains(fixture.Progress, value => value.CanCancel == false);
        fixture.Nand.Received(1).ApplyPathsToRecompConfig();
    }

    [Fact]
    public async Task CancelledDistributionStatusStopsBeforeSetup()
    {
        using var fixture = new Fixture();
        fixture
            .Distribution.GetCurrentStatusAsync(Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                fixture.Cancellation.Cancel();
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
                return Ok(WheelWizardStatus.OutOfDate);
            });

        var result = await fixture.Launcher.Update();

        Assert.True(result.IsFailure);
        Assert.Equal(MessageTranslation.Warning_RecompOperationCancelled, result.Error.MessageTranslation);
        await fixture.Distribution.Received(1).GetCurrentStatusAsync(fixture.Cancellation.Token);
        await fixture.Distribution.DidNotReceive().UpdateAsync(Arg.Any<DistributionOperation>());
        await fixture
            .Install.DidNotReceive()
            .InstallAsync(Arg.Any<IProgress<RecompInstallProgress>>(), Arg.Any<Func<Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancelledDistributionUpdate_DoesNotStartRecompOrApplyConfiguration()
    {
        using var fixture = new Fixture();
        fixture.Distribution.GetCurrentStatusAsync(Arg.Any<CancellationToken>()).Returns(Ok(WheelWizardStatus.OutOfDate));
        fixture
            .Distribution.UpdateAsync(Arg.Any<DistributionOperation>())
            .Returns(_ =>
            {
                fixture.Cancellation.Cancel();
                return Fail("cancelled");
            });

        Assert.True((await fixture.Launcher.Update()).IsFailure);

        await fixture
            .Install.DidNotReceive()
            .InstallAsync(Arg.Any<IProgress<RecompInstallProgress>>(), Arg.Any<Func<Task<bool>>>(), Arg.Any<CancellationToken>());
        fixture.Nand.DidNotReceive().ApplyPathsToRecompConfig();
    }

    [Fact]
    public async Task CurrentDistribution_KeepsRecompSetupCancellable_AndForwardsOfflineChoice()
    {
        using var fixture = new Fixture();
        fixture.Presentation.ConfirmOfflineInstallAsync().Returns(false);
        fixture
            .Install.InstallAsync(Arg.Any<IProgress<RecompInstallProgress>>(), Arg.Any<Func<Task<bool>>>(), fixture.Cancellation.Token)
            .Returns(async call =>
            {
                Assert.False(await call.Arg<Func<Task<bool>>>()());
                fixture.Cancellation.Cancel();
                return (OperationResult)Fail("cancelled");
            });

        Assert.True((await fixture.Launcher.Update()).IsFailure);

        await fixture.Presentation.Received(1).ConfirmOfflineInstallAsync();
        Assert.Contains(fixture.Progress, value => value.CanCancel == true);
    }

    [Fact]
    public async Task FailedNandCopy_DoesNotSwitchSettingsOrStartInstallation()
    {
        using var fixture = new Fixture();
        fixture.Nand.SourceNandFolderPath.Returns("dolphin/Wii");
        fixture.Presentation.ConfirmUseDolphinDataAsync().Returns(true);
        fixture.Presentation.ConfirmCopyDolphinDataAsync().Returns(true);
        fixture.Nand.CopyNandForRecomp().Returns(Fail("disk full"));

        Assert.True((await fixture.Launcher.Install()).IsFailure);

        fixture.Nand.DidNotReceive().SetCopyEnabled(Arg.Any<bool>());
        fixture.Nand.DidNotReceive().SetSharingEnabled(Arg.Any<bool>());
        await fixture
            .Install.DidNotReceive()
            .InstallAsync(Arg.Any<IProgress<RecompInstallProgress>>(), Arg.Any<Func<Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reinstall_WithTheSetupHostMissing_KeepsTheEarlierDataChoice()
    {
        // The setup host is gone (an update or a cleanup removed it), but the user chose before: never ask again, since
        // answering "no" would switch WiiCompiled to its own empty NAND and the saves would look wiped.
        using var fixture = new Fixture();
        fixture.Install.IsInstalled.Returns(false);
        fixture.Nand.HasNandChoice.Returns(true);
        fixture.Nand.SourceNandFolderPath.Returns("dolphin/Wii");

        Assert.True((await fixture.Launcher.Install()).IsSuccess);

        await fixture.Presentation.DidNotReceive().ConfirmUseDolphinDataAsync();
        fixture.Nand.DidNotReceive().SetSharingEnabled(Arg.Any<bool>());
        fixture.Nand.DidNotReceive().SetCopyEnabled(Arg.Any<bool>());
        fixture.Nand.DidNotReceive().CopyNandForRecomp();
    }

    [Fact]
    public async Task SuccessfulNandCopy_IsEnabledBeforeApplyingInstalledConfiguration()
    {
        using var fixture = new Fixture();
        fixture.Nand.SourceNandFolderPath.Returns("dolphin/Wii");
        fixture.Presentation.ConfirmUseDolphinDataAsync().Returns(true);
        fixture.Presentation.ConfirmCopyDolphinDataAsync().Returns(true);
        fixture.Nand.CopyNandForRecomp().Returns(Ok());

        Assert.True((await fixture.Launcher.Install()).IsSuccess);

        Received.InOrder(() =>
        {
            fixture.Nand.CopyNandForRecomp();
            fixture.Nand.SetCopyEnabled(true);
            fixture.Nand.SetSharingEnabled(false);
            fixture.Nand.ApplyPathsToRecompConfig();
        });
    }

    [Fact]
    public async Task Launch_ClosesPreparationScopeBeforeStartingUncancellableGameSession()
    {
        using var fixture = new Fixture();
        fixture.Install.ReconcileForLaunchAsync(Arg.Any<IProgress<RecompInstallProgress>>(), fixture.Cancellation.Token).Returns(Ok());
        fixture
            .Install.LaunchAsync(CancellationToken.None)
            .Returns(_ =>
            {
                Assert.True(fixture.ScopeClosed);
                return Ok();
            });

        Assert.True((await fixture.Launcher.Launch()).IsSuccess);

        await fixture.Install.Received(1).LaunchAsync(CancellationToken.None);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Launch_OnlyStartsAfterConfirmedSuccessfulNandRepair(bool confirm, bool succeeds)
    {
        using var fixture = new Fixture();
        var repair = new NandRepair("/dolphin/Wii", true, true);
        fixture.Install.ReconcileForLaunchAsync(Arg.Any<IProgress<RecompInstallProgress>>(), fixture.Cancellation.Token).Returns(Ok());
        fixture.Install.LaunchAsync(CancellationToken.None).Returns(Ok());
        fixture.Nand.CheckNandForRepair().Returns(repair);
        fixture.Presentation.ChooseNandRepairAsync(repair).Returns(confirm ? new NandRepairChoice("backup") : null);
        fixture.Nand.RepairNand(repair, "backup").Returns(succeeds ? Ok() : (OperationResult)Fail("disk full"));

        var result = await fixture.Launcher.Launch();

        await fixture.Presentation.Received(1).ChooseNandRepairAsync(repair);
        fixture.Nand.Received(confirm ? 1 : 0).RepairNand(repair, "backup");
        await fixture.Install.Received(succeeds ? 1 : 0).LaunchAsync(CancellationToken.None);
        Assert.Equal(succeeds, result.IsSuccess);
    }

    [Fact]
    public async Task CrashedGame_ShowsTheCrashDialogInsteadOfTheExitCode()
    {
        using var fixture = new Fixture();
        var before = new WiiCompiledRunSnapshot(new HashSet<string> { "/logs/old_run" });
        var crash = new CrashReport(CrashReportSource.WiiCompiled, "a_native_crash_occurred", "a native crash occurred", null, null, []);
        fixture.Install.ReconcileForLaunchAsync(Arg.Any<IProgress<RecompInstallProgress>>(), fixture.Cancellation.Token).Returns(Ok());
        fixture.Install.LaunchAsync(CancellationToken.None).Returns((OperationResult)Fail("WiiCompiled exited with code 1."));
        fixture.CrashReports.SnapshotWiiCompiledRuns().Returns(before);
        fixture.CrashReports.FindWiiCompiledCrash(before).Returns(crash);

        Assert.True((await fixture.Launcher.Launch()).IsSuccess);

        Received.InOrder(() =>
        {
            fixture.Nand.ApplyPathsToRecompConfig();
            fixture.CrashReports.SnapshotWiiCompiledRuns();
            fixture.Install.LaunchAsync(CancellationToken.None);
            fixture.CrashReports.FindWiiCompiledCrash(before);
            fixture.Prompts.OfferCrashReportAsync(crash);
        });
    }

    [Fact]
    public async Task FailedGameWithoutCrash_KeepsTheLaunchError()
    {
        using var fixture = new Fixture();
        fixture.Install.ReconcileForLaunchAsync(Arg.Any<IProgress<RecompInstallProgress>>(), fixture.Cancellation.Token).Returns(Ok());
        fixture.Install.LaunchAsync(CancellationToken.None).Returns((OperationResult)Fail("WiiCompiled exited with code 1."));
        fixture.CrashReports.SnapshotWiiCompiledRuns().Returns(WiiCompiledRunSnapshot.Empty);
        fixture.CrashReports.FindWiiCompiledCrash(Arg.Any<WiiCompiledRunSnapshot>()).Returns((CrashReport?)null);

        var result = await fixture.Launcher.Launch();

        Assert.True(result.IsFailure);
        await fixture.Prompts.DidNotReceive().OfferCrashReportAsync(Arg.Any<CrashReport>());
    }

    [Fact]
    public async Task FailedModPreparation_StopsBeforeReconciliationAndLaunch()
    {
        using var fixture = new Fixture();
        var error = Fail("Award.szs", MessageTranslation.Warning_AwardArchiveInMod);
        fixture.Mods.PrepareModsForLaunch("patches", false, Arg.Any<IProgress<ModOperationProgress>>()).Returns((OperationResult)error);

        var result = await fixture.Launcher.Launch();

        Assert.Same(error, result.Error);
        Assert.Empty(fixture.Install.ReceivedCalls());
    }

    [Fact]
    public async Task CancelledPreparation_DoesNotLaunchGame()
    {
        using var fixture = new Fixture();
        fixture
            .Install.ReconcileForLaunchAsync(Arg.Any<IProgress<RecompInstallProgress>>(), fixture.Cancellation.Token)
            .Returns(_ =>
            {
                fixture.Cancellation.Cancel();
                return Ok();
            });

        Assert.True((await fixture.Launcher.Launch()).IsFailure);

        await fixture.Install.DidNotReceive().LaunchAsync(Arg.Any<CancellationToken>());
    }

    private sealed class Fixture : IDisposable, IProgress<RecompOperationProgress>
    {
        public IDistribution Distribution { get; } = Substitute.For<IDistribution>();
        public IRecompInstallService Install { get; } = Substitute.For<IRecompInstallService>();
        public IRecompDolphinDataService Nand { get; } = Substitute.For<IRecompDolphinDataService>();
        public IRecompPresentation Presentation { get; } = Substitute.For<IRecompPresentation>();
        public ILaunchPrompts Prompts { get; } = Substitute.For<ILaunchPrompts>();
        public IModsLaunchService Mods { get; } = Substitute.For<IModsLaunchService>();
        public ICrashReportCollector CrashReports { get; } = Substitute.For<ICrashReportCollector>();
        public CancellationTokenSource Cancellation { get; } = new();
        public List<RecompOperationProgress> Progress { get; } = [];
        public bool ScopeClosed { get; private set; }
        public RecompLauncher Launcher { get; }

        public Fixture()
        {
            var distributions = Substitute.For<ICustomDistributionSingletonService>();
            distributions.RetroRewind.Returns(Distribution);
            Distribution.GetCurrentStatusAsync(Arg.Any<CancellationToken>()).Returns(Ok(WheelWizardStatus.Ready));
            Install
                .InstallAsync(Arg.Any<IProgress<RecompInstallProgress>>(), Arg.Any<Func<Task<bool>>>(), Arg.Any<CancellationToken>())
                .Returns(Ok());
            Nand.ApplyPathsToRecompConfig().Returns(Ok());
            Presentation
                .RunAsync(Arg.Any<RecompOperationKind>(), Arg.Any<Func<RecompOperation, Task<OperationResult>>>())
                .Returns(async call =>
                {
                    var result = await call.Arg<Func<RecompOperation, Task<OperationResult>>>()(new(this, Cancellation.Token));
                    ScopeClosed = true;
                    return result;
                });
            Mods.PrepareModsForLaunch(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<IProgress<ModOperationProgress>>()).Returns(Ok());
            var paths = Substitute.For<ICustomDistributionPaths>();
            paths.PatchesFolderPath.Returns("patches");
            Launcher = new RecompLauncher(
                Install,
                distributions,
                Mods,
                Nand,
                paths,
                new Launching.InlineModPresentation(),
                Presentation,
                Prompts,
                CrashReports
            );
        }

        public void Report(RecompOperationProgress value) => Progress.Add(value);

        public void Dispose() => Cancellation.Dispose();
    }
}
