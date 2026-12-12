using Testably.Abstractions;
using WheelWizard.CrashReporting;
using WheelWizard.CustomDistributions;
using WheelWizard.Launching;
using WheelWizard.Localization;
using WheelWizard.Models.Enums;
using WheelWizard.Settings;
using WheelWizard.Shared;
using WheelWizard.Shared.Calendar;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Shell.ViewModels;

namespace WheelWizard.Test.Views.Shell.ViewModels;

public class HomeViewModelTests
{
    [Fact]
    public async Task OlderStatusResponse_CannotOverwriteNewerState()
    {
        using var fixture = new Fixture();
        var older = new TaskCompletionSource<WheelWizardStatus>();
        var newer = new TaskCompletionSource<WheelWizardStatus>();
        fixture.Launcher.GetCurrentStatus().Returns(older.Task, newer.Task);
        var first = fixture.Model.RefreshAsync();
        var second = fixture.Model.RefreshAsync();
        newer.SetResult(WheelWizardStatus.Ready);
        await second;
        older.SetResult(WheelWizardStatus.NotInstalled);
        await first;

        Assert.Equal(WheelWizardStatus.Ready, fixture.Model.Status);
        Assert.True(fixture.Model.CanExecuteMain);
    }

    [Fact]
    public async Task OverlappingClicks_StartOneOperation_AndRestoreInteraction()
    {
        using var fixture = new Fixture();
        fixture.Launcher.GetCurrentStatus().Returns(WheelWizardStatus.NotInstalled);
        var install = new TaskCompletionSource<OperationResult>();
        fixture.Launcher.Install().Returns(install.Task);
        await fixture.Model.RefreshAsync();

        var first = fixture.Model.ExecuteMainAsync();
        await fixture.Model.ExecuteMainAsync();
        Assert.True(fixture.Model.IsBusy);
        Assert.False(fixture.Model.CanExecuteMain);
        fixture.Presentation.Received(1).SetCloseGuarded(true);
        install.SetResult(Ok());
        await first;

        await fixture.Launcher.Received(1).Install();
        fixture.Presentation.Received(1).SetCloseGuarded(false);
        Assert.False(fixture.Model.IsBusy);
        Assert.True(fixture.Model.IsInteractable);
    }

    [Fact]
    public async Task ThrowingUpdate_RestoresNavigationAndShowsError()
    {
        using var fixture = new Fixture();
        fixture.Launcher.GetCurrentStatus().Returns(WheelWizardStatus.OutOfDate);
        fixture.Launcher.Update().Returns(Task.FromException<OperationResult>(new IOException("disk full")));
        await fixture.Model.RefreshAsync();

        await fixture.Model.ExecuteMainAsync();

        fixture.Presentation.Received(1).ShowError(Arg.Is<OperationError>(error => error.Exception is IOException));
        fixture.Presentation.Received(1).SetCloseGuarded(false);
        Assert.True(fixture.Model.CanExecuteMain);
    }

    [Theory]
    [InlineData(WheelWizardStatus.NotInstalled)]
    [InlineData(WheelWizardStatus.OutOfDate)]
    public async Task FailedRecompSetup_OffersIssueReporting(WheelWizardStatus status)
    {
        using var fixture = new Fixture();
        fixture.Settings.IsRecompModeActive().Returns(true);
        fixture.Launcher.GetCurrentStatus().Returns(status);
        OperationResult failure = Fail("setup failed");
        fixture.Launcher.Install().Returns(failure);
        fixture.Launcher.Update().Returns(failure);
        await fixture.Model.RefreshAsync();

        await fixture.Model.ExecuteMainAsync();

        fixture.Presentation.Received(1).ShowRecompSetupError(Arg.Is<OperationError>(error => error.Message == "setup failed"));
        fixture.Presentation.DidNotReceive().ShowError(Arg.Any<OperationError>());
    }

    [Fact]
    public async Task CrashedRecompGame_ShowsTheCrashDialogInsteadOfTheExitCode()
    {
        using var fixture = new Fixture();
        fixture.Settings.IsRecompModeActive().Returns(true);
        fixture.Launcher.Launch().Returns((OperationResult)Fail("WiiCompiled exited with code 1."));
        var crash = new CrashReport(CrashReportSource.WiiCompiled, "a_native_crash_occurred", "a native crash occurred", null, null, []);
        fixture.CrashReports.FindWiiCompiledCrash(Arg.Any<DateTimeOffset>()).Returns(crash);
        await fixture.Model.RefreshAsync();

        await fixture.Model.ExecuteMainAsync();

        await fixture.Presentation.Received(1).ShowCrashReportAsync(crash);
        fixture.Presentation.DidNotReceive().ShowError(Arg.Any<OperationError>());
        fixture.Presentation.DidNotReceive().ShowRecompSetupError(Arg.Any<OperationError>());
    }

    [Fact]
    public async Task FailedRecompLaunchWithoutCrash_ShowsThePlainError()
    {
        using var fixture = new Fixture();
        fixture.Settings.IsRecompModeActive().Returns(true);
        fixture.Launcher.Launch().Returns((OperationResult)Fail("WiiCompiled exited with code 1."));
        fixture.CrashReports.FindWiiCompiledCrash(Arg.Any<DateTimeOffset>()).Returns((CrashReport?)null);
        await fixture.Model.RefreshAsync();

        await fixture.Model.ExecuteMainAsync();

        fixture.Presentation.Received(1).ShowError(Arg.Any<OperationError>());
        await fixture.Presentation.DidNotReceive().ShowCrashReportAsync(Arg.Any<CrashReport>());
    }

    [Fact]
    public async Task DolphinLaunch_DoesNotLookForWiiCompiledCrashes()
    {
        using var fixture = new Fixture();
        fixture.Launcher.Launch().Returns(Ok());
        await fixture.Model.RefreshAsync();

        await fixture.Model.ExecuteMainAsync();

        fixture.CrashReports.DidNotReceive().FindWiiCompiledCrash(Arg.Any<DateTimeOffset>());
    }

    [Fact]
    public async Task CancelledRecompSetup_ShowsAPlainWarning()
    {
        using var fixture = new Fixture();
        fixture.Settings.IsRecompModeActive().Returns(true);
        fixture.Launcher.GetCurrentStatus().Returns(WheelWizardStatus.OutOfDate);
        fixture.Launcher.Update().Returns((OperationResult)Fail("cancelled", MessageTranslation.Warning_RecompOperationCancelled));
        await fixture.Model.RefreshAsync();

        await fixture.Model.ExecuteMainAsync();

        fixture.Presentation.Received(1).ShowError(Arg.Any<OperationError>());
        fixture.Presentation.DidNotReceive().ShowRecompSetupError(Arg.Any<OperationError>());
    }

    [Fact]
    public async Task FailedRetroRewindSetup_ShowsAPlainError()
    {
        using var fixture = new Fixture();
        fixture.Launcher.GetCurrentStatus().Returns(WheelWizardStatus.OutOfDate);
        fixture.Launcher.Update().Returns((OperationResult)Fail("setup failed"));
        await fixture.Model.RefreshAsync();

        await fixture.Model.ExecuteMainAsync();

        fixture.Presentation.Received(1).ShowError(Arg.Any<OperationError>());
        fixture.Presentation.DidNotReceive().ShowRecompSetupError(Arg.Any<OperationError>());
    }

    [Theory]
    [InlineData(WheelWizardStatus.Ready)]
    [InlineData(WheelWizardStatus.NoServerButInstalled)]
    public async Task PlayAndOfflinePlay_UseLauncherAndRefreshAfterCompletion(WheelWizardStatus status)
    {
        using var fixture = new Fixture();
        fixture.Launcher.GetCurrentStatus().Returns(status);
        fixture.Launcher.Launch().Returns(Ok());
        await fixture.Model.RefreshAsync();
        var actionStarted = false;
        fixture.Model.MainActionStarted += (_, _) => actionStarted = true;

        await fixture.Model.ExecuteMainAsync();

        Assert.True(actionStarted);
        await fixture.Launcher.Received(1).Launch();
        await fixture.Launcher.Received(2).GetCurrentStatus();
    }

    [Fact]
    public async Task IncompleteConfiguration_NavigatesToSettingsWithoutLaunching()
    {
        using var fixture = new Fixture();
        fixture.Launcher.GetCurrentStatus().Returns(WheelWizardStatus.ConfigNotFinished);
        await fixture.Model.RefreshAsync();

        await fixture.Model.ExecuteMainAsync();

        fixture.Presentation.Received(1).OpenSettings();
        await fixture.Launcher.DidNotReceive().Launch();
    }

    [Fact]
    public async Task ABrokenSetup_ExplainsWhatIsMissing_AndHidesOnceFixed()
    {
        using var fixture = new Fixture();
        fixture.Launcher.GetCurrentStatus().Returns(WheelWizardStatus.ConfigNotFinished);
        fixture
            .Settings.ValidateCorePathSettings()
            .Returns(
                Ok(
                    new SettingsValidationReport(
                        [
                            new(SettingsValidationCode.InvalidUserFolderPath, "UserFolderPath", ""),
                            new(SettingsValidationCode.InvalidGameLocation, "GameLocation", ""),
                        ]
                    )
                )
            );

        await fixture.Model.RefreshAsync();

        Assert.True(fixture.Model.IsRepairVisible);
        Assert.Equal(TranslationFunctions.t("onboarding.repair_user_folder"), fixture.Model.RepairMessage);

        fixture.Launcher.GetCurrentStatus().Returns(WheelWizardStatus.Ready);
        await fixture.Model.RefreshAsync();

        Assert.False(fixture.Model.IsRepairVisible);
    }

    [Fact]
    public async Task RecompMode_HidesAndDisablesDirectDolphinLaunch()
    {
        using var fixture = new Fixture();
        fixture.Settings.IsRecompModeActive().Returns(true);
        await fixture.Model.RefreshAsync();

        await fixture.Model.LaunchDolphinAsync();

        Assert.False(fixture.Model.IsDolphinVisible);
        Assert.False(fixture.Model.CanLaunchDolphin);
        Assert.Empty(fixture.Dolphin.ReceivedCalls());
    }

    [Fact]
    public async Task AprilFirst_UsesCalendarAndShowsFourPromptsBeforeLaunch()
    {
        using var fixture = new Fixture();
        fixture.Calendar.IsAprilFirst.Returns(true);
        fixture.Launcher.Launch().Returns(Ok());
        await fixture.Model.RefreshAsync();

        await fixture.Model.ExecuteMainAsync();

        Assert.Equal("Retro Beefbai", fixture.Model.GameTitle);
        await fixture.Presentation.Received(4).ShowLaunchPromptAsync(Arg.Any<HomeLaunchPrompt>());
        await fixture.Launcher.Received(1).Launch();
    }

    [Fact]
    public async Task DisposedModel_IgnoresPendingStatusResponse()
    {
        using var fixture = new Fixture();
        var pending = new TaskCompletionSource<WheelWizardStatus>();
        fixture.Launcher.GetCurrentStatus().Returns(pending.Task);
        var refresh = fixture.Model.RefreshAsync();
        fixture.Model.Dispose();
        pending.SetResult(WheelWizardStatus.Ready);

        await refresh;

        Assert.Equal(WheelWizardStatus.Loading, fixture.Model.Status);
        Assert.False(fixture.Model.CanExecuteMain);
    }

    private sealed class Fixture : IDisposable
    {
        public ILauncher Launcher { get; } = Substitute.For<ILauncher>();
        public ISettingsManager Settings { get; } = Substitute.For<ISettingsManager>();
        public IDolphinLaunchService Dolphin { get; } = Substitute.For<IDolphinLaunchService>();
        public IHomePresentation Presentation { get; } = Substitute.For<IHomePresentation>();
        public ISeasonalCalendar Calendar { get; } = Substitute.For<ISeasonalCalendar>();
        public ICrashReportCollector CrashReports { get; } = Substitute.For<ICrashReportCollector>();
        public HomeViewModel Model { get; }

        public Fixture()
        {
            var provider = Substitute.For<ILauncherProvider>();
            provider.GetActiveLauncher().Returns(Launcher);
            Launcher.GameTitle.Returns("Retro Rewind");
            Launcher.GetCurrentStatus().Returns(WheelWizardStatus.Ready);
            Settings.PathsSetupCorrectly().Returns(true);
            Model = new HomeViewModel(
                provider,
                Dolphin,
                Settings,
                Presentation,
                Calendar,
                Substitute.For<IRandomSystem>(),
                new ElapsedTimeProvider(),
                Substitute.For<IRetroRewindBackgroundInstall>(),
                CrashReports
            );
        }

        public void Dispose() => Model.Dispose();
    }

    // An operation has already exceeded the click cooldown when its completion timestamp is read.
    private sealed class ElapsedTimeProvider : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => Interlocked.Add(ref _timestamp, 3000);
    }
}
