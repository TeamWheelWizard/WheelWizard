using Testably.Abstractions;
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
    [InlineData(WheelWizardStatus.NotInstalled, "setup failed")]
    [InlineData(WheelWizardStatus.OutOfDate, "setup failed")]
    [InlineData(WheelWizardStatus.NotInstalled, @"Not enough free space on C:\. Failed to read drive information.")]
    public async Task FailedRecompSetup_OffersIssueReporting(WheelWizardStatus status, string message)
    {
        using var fixture = new Fixture();
        fixture.Settings.IsRecompModeActive().Returns(true);
        fixture.Launcher.GetCurrentStatus().Returns(status);
        OperationResult failure = Fail(message);
        fixture.Launcher.Install().Returns(failure);
        fixture.Launcher.Update().Returns(failure);
        await fixture.Model.RefreshAsync();

        await fixture.Model.ExecuteMainAsync();

        fixture.Presentation.Received(1).ShowRecompSetupError(Arg.Is<OperationError>(error => error.Message == message));
        fixture.Presentation.DidNotReceive().ShowError(Arg.Any<OperationError>());
    }

    [Theory]
    [InlineData(
        WheelWizardStatus.NotInstalled,
        @"Not enough free space on C:\. Setup needs approximately 16,0 GiB free, but only 13,9 GiB is available."
    )]
    [InlineData(
        WheelWizardStatus.OutOfDate,
        @"Not enough free space on D:\. Local recompilation needs approximately 16.0 GiB free, but only 5.2 GiB is available."
    )]
    public async Task LowDiskSpace_ShowsTheDriveAndAmountsWithoutOfferingAReport(WheelWizardStatus status, string message)
    {
        using var fixture = new Fixture();
        fixture.Settings.IsRecompModeActive().Returns(true);
        fixture.Launcher.GetCurrentStatus().Returns(status);
        fixture.Launcher.Install().Returns((OperationResult)Fail(message));
        fixture.Launcher.Update().Returns((OperationResult)Fail(message));
        await fixture.Model.RefreshAsync();

        await fixture.Model.ExecuteMainAsync();

        fixture.Presentation.Received(1).ShowError(Arg.Is<OperationError>(error => error.Message == message));
        fixture.Presentation.DidNotReceive().ShowRecompSetupError(Arg.Any<OperationError>());
    }

    [Theory]
    [InlineData(MessageTranslation.Warning_RecompOperationCancelled)]
    [InlineData(MessageTranslation.Warning_RecompInstallationBusy)]
    [InlineData(MessageTranslation.Warning_RecompDownloadTimeout)]
    [InlineData(MessageTranslation.Warning_RecompUnsupportedDisc)]
    [InlineData(MessageTranslation.Warning_RecompBlockedByAppControl)]
    public async Task RecompSetupWarning_DoesNotOfferAReport(MessageTranslation warning)
    {
        using var fixture = new Fixture();
        fixture.Settings.IsRecompModeActive().Returns(true);
        fixture.Launcher.GetCurrentStatus().Returns(WheelWizardStatus.OutOfDate);
        fixture.Launcher.Update().Returns((OperationResult)Fail("setup warning", warning));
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
                Substitute.For<IRetroRewindBackgroundInstall>()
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
