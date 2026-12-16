using Microsoft.Extensions.Logging.Abstractions;
using WheelWizard.ApplicationIntegration;
using WheelWizard.ApplicationLifecycle;
using WheelWizard.AutoUpdating;
using WheelWizard.GameBanana.InstallRequests;
using WheelWizard.Launching;
using WheelWizard.Models.Enums;
using WheelWizard.Mods;
using WheelWizard.RrRooms;
using WheelWizard.Settings;
using WheelWizard.Shared;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Test.Features.ApplicationLifecycle;

public class ApplicationStartupTests
{
    [Theory]
    [InlineData(true, MessageTranslation.Warning_AwardArchiveInMod)]
    [InlineData(false, MessageTranslation.Warning_AwardArchiveInPatches)]
    public async Task BlockedLaunch_ShowsThePatchWarning(bool invite, MessageTranslation translation)
    {
        var fixture = new Fixture();
        var error = Fail("Award.szs", translation);
        fixture.DiscordInvites.LaunchAsync().Returns((OperationResult)error);
        fixture.Launch.Launch().Returns((OperationResult)error);

        await fixture.Startup.RunAsync(new StartupOptions(null, !invite, AcceptDiscordInvite: invite));

        await fixture.Prompts.Received(1).ShowLaunchWarningAsync(error);
    }

    [Theory]
    [InlineData("--launch", "rr")]
    [InlineData("-l", "RetroRewind")]
    [InlineData("--launch", "retro-rewind")]
    public void Options_ParseLaunchAliasesAndProtocolIndependently(string flag, string target)
    {
        var options = StartupOptions.Parse([flag, target, "wheelwizard://123"]);
        Assert.True(options.LaunchRetroRewind);
        Assert.Equal("wheelwizard://123", options.ProtocolArgument);
        Assert.True(StartupOptions.Parse(["--launch= RR "]).LaunchRetroRewind);
        Assert.False(StartupOptions.Parse(["--launch"]).LaunchRetroRewind);
        Assert.False(StartupOptions.Parse(["--launch=unknown"]).LaunchRetroRewind);
    }

    [Fact]
    public void Options_RecognizeTheDiscordInviteLaunchProtocol()
    {
        var options = StartupOptions.Parse(["discord-1471316950004006963://"]);
        Assert.True(options.AcceptDiscordInvite);
        Assert.Null(options.ProtocolArgument);
        Assert.False(options.LaunchRetroRewind);
        Assert.False(StartupOptions.Parse(["discord-123://"]).AcceptDiscordInvite);
        Assert.False(StartupOptions.Parse(["wheelwizard://123"]).AcceptDiscordInvite);
    }

    [Fact]
    public async Task DiscordInvite_LaunchesThroughTheInviteLauncherInsteadOfTheSavedPreference()
    {
        var fixture = new Fixture();
        fixture.Settings.Get<bool>(fixture.Settings.LAUNCH_RR_ON_STARTUP).Returns(true);
        await fixture.Startup.RunAsync(new StartupOptions(null, false, AcceptDiscordInvite: true));

        await fixture.DiscordInvites.Received(1).LaunchAsync();
        fixture.Launchers.DidNotReceive().GetActiveLauncher();
        await fixture.Requests.DidNotReceiveWithAnyArgs().HandleAsync(default!);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, false, false)]
    [InlineData(false, true, true, true)]
    public async Task StartupLaunch_RespectsSavedPreferenceProtocolAndExplicitCli(bool saved, bool protocol, bool cli, bool expected)
    {
        var fixture = new Fixture();
        fixture.Settings.Get<bool>(fixture.Settings.LAUNCH_RR_ON_STARTUP).Returns(saved);
        await fixture.Startup.RunAsync(new StartupOptions(protocol ? "wheelwizard://123" : null, cli));

        fixture.Launchers.Received(expected ? 1 : 0).GetActiveLauncher();
        await fixture.Launch.Received(expected ? 1 : 0).Launch();
        fixture.Live.Received(1).Start();
        await fixture.Requests.Received(protocol ? 1 : 0).HandleAsync(Arg.Any<string>());
    }

    [Theory]
    [InlineData(WheelWizardStatus.Ready, true)]
    [InlineData(WheelWizardStatus.NoServerButInstalled, true)]
    [InlineData(WheelWizardStatus.NotInstalled, false)]
    [InlineData(WheelWizardStatus.ConfigNotFinished, false)]
    [InlineData(WheelWizardStatus.NoServer, false)]
    public async Task StartupLaunch_OnlyLaunchesWhenTheGameIsReadyToPlay(WheelWizardStatus status, bool expected)
    {
        var fixture = new Fixture();
        fixture.Settings.Get<bool>(fixture.Settings.LAUNCH_RR_ON_STARTUP).Returns(true);
        fixture.Launch.GetCurrentStatus().Returns(status);

        await fixture.Startup.RunAsync(new StartupOptions(null, false));

        await fixture.Launch.DidNotReceive().Update();
        await fixture.Launch.Received(expected ? 1 : 0).Launch();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartupLaunch_UpdatesAnOutdatedGameFirstThenLaunches(bool cli)
    {
        var fixture = new Fixture();
        fixture.Settings.Get<bool>(fixture.Settings.LAUNCH_RR_ON_STARTUP).Returns(!cli);
        fixture.Launch.GetCurrentStatus().Returns(WheelWizardStatus.OutOfDate);
        var updated = false;
        fixture
            .Launch.Update()
            .Returns(_ =>
            {
                updated = true;
                return Ok();
            });
        fixture
            .Launch.Launch()
            .Returns(_ =>
            {
                Assert.True(updated);
                return Ok();
            });

        await fixture.Startup.RunAsync(new StartupOptions(null, cli));

        await fixture.Launch.Received(1).Update();
        await fixture.Launch.Received(1).Launch();
    }

    [Fact]
    public async Task StartupLaunch_DoesNotLaunchWhenTheUpdateFails()
    {
        var fixture = new Fixture();
        fixture.Settings.Get<bool>(fixture.Settings.LAUNCH_RR_ON_STARTUP).Returns(true);
        fixture.Launch.GetCurrentStatus().Returns(WheelWizardStatus.OutOfDate);
        fixture.Launch.Update().Returns(Fail("download failed"));

        await fixture.Startup.RunAsync(new StartupOptions(null, false));

        await fixture.Launch.DidNotReceive().Launch();
    }

    [Fact]
    public async Task ProtocolReload_CompletesBeforeOpeningInstallRequest()
    {
        var fixture = new Fixture();
        var reload = new TaskCompletionSource<WheelWizard.Shared.OperationResult>();
        fixture.Mods.ReloadAsync().Returns(reload.Task);
        var run = fixture.Startup.RunAsync(new StartupOptions("wheelwizard://123", false));
        await fixture.Requests.DidNotReceiveWithAnyArgs().HandleAsync(default!);
        reload.SetResult(Ok());
        await run;
        await fixture.Requests.Received(1).HandleAsync("wheelwizard://123");
    }

    [Fact]
    public async Task ShutdownDuringUpdateCheck_DoesNotStartPollingOrLaunch()
    {
        var fixture = new Fixture();
        var check = new TaskCompletionSource();
        fixture.Updates.CheckForUpdatesAsync().Returns(check.Task);
        using var shutdown = new CancellationTokenSource();
        var run = fixture.Startup.RunAsync(new StartupOptions(null, true), shutdown.Token);
        shutdown.Cancel();
        await run;
        check.SetResult();

        fixture.Live.DidNotReceive().Start();
        await fixture.Badges.DidNotReceive().LoadBadgesAsync();
        fixture.Launchers.DidNotReceive().GetActiveLauncher();
        await fixture.Launch.DidNotReceive().Launch();
    }

    [Theory]
    [InlineData("reload")]
    [InlineData("request")]
    [InlineData("updates")]
    public void ShutdownAfterRequestCompletion_DoesNotBeginTheNextStartupStep(string step)
    {
        var fixture = new Fixture();
        var completed = new TaskCompletionSource<WheelWizard.Shared.OperationResult>();
        if (step == "reload")
            fixture.Mods.ReloadAsync().Returns(completed.Task);
        else if (step == "request")
            fixture.Requests.HandleAsync(Arg.Any<string>()).Returns(completed.Task);
        else
            fixture.Updates.CheckForUpdatesAsync().Returns(completed.Task);
        using var shutdown = new CancellationTokenSource();
        var context = new QueuedContext();
        Task run = Task.CompletedTask;
        context.Run(() => run = fixture.Startup.RunAsync(new StartupOptions("wheelwizard://123", true), shutdown.Token));
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            completed.SetResult(Ok());
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        context.Run(shutdown.Cancel);
        context.Drain();
        Assert.True(run.IsCompletedSuccessfully);
        if (step == "reload")
            fixture.Requests.DidNotReceiveWithAnyArgs().HandleAsync(default!);
        if (step != "updates")
            fixture.Updates.DidNotReceive().CheckForUpdatesAsync();
        fixture.Badges.DidNotReceive().LoadBadgesAsync();
        fixture.Live.DidNotReceive().Start();
        fixture.Launchers.DidNotReceive().GetActiveLauncher();
        fixture.Launch.DidNotReceive().Launch();
    }

    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly Queue<Action> _pending = new();

        public override void Post(SendOrPostCallback callback, object? state) => _pending.Enqueue(() => callback(state));

        public void Run(Action action)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                action();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public void Drain()
        {
            while (_pending.TryDequeue(out var action))
                Run(action);
        }
    }

    private sealed class Fixture
    {
        public IModManager Mods { get; } = Substitute.For<IModManager>();
        public IModInstallRequestHandler Requests { get; } = Substitute.For<IModInstallRequestHandler>();
        public IAutoUpdaterSingletonService Updates { get; } = Substitute.For<IAutoUpdaterSingletonService>();
        public IRrBadgeSingletonService Badges { get; } = Substitute.For<IRrBadgeSingletonService>();
        public IApplicationLiveUpdates Live { get; } = Substitute.For<IApplicationLiveUpdates>();
        public ISettingsManager Settings { get; } = Substitute.For<ISettingsManager>();
        public ILauncherProvider Launchers { get; } = Substitute.For<ILauncherProvider>();
        public ILauncher Launch { get; } = Substitute.For<ILauncher>();
        public IDiscordInviteLauncher DiscordInvites { get; } = Substitute.For<IDiscordInviteLauncher>();
        public ILaunchPrompts Prompts { get; } = Substitute.For<ILaunchPrompts>();
        public ApplicationStartup Startup { get; }

        public Fixture()
        {
            Mods.ReloadAsync().Returns(Ok());
            Requests.HandleAsync(Arg.Any<string>()).Returns(Ok());
            Badges.LoadBadgesAsync().Returns(Ok());
            Launchers.GetActiveLauncher().Returns(Launch);
            Launch.Launch().Returns(Ok());
            Launch.GetCurrentStatus().Returns(WheelWizardStatus.Ready);
            DiscordInvites.LaunchAsync().Returns(Ok());
            Startup = new ApplicationStartup(
                Mods,
                Requests,
                Updates,
                Badges,
                Live,
                Settings,
                Launchers,
                DiscordInvites,
                Prompts,
                NullLogger<ApplicationStartup>.Instance
            );
        }
    }
}
