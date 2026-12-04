using WheelWizard.ApplicationIntegration;
using WheelWizard.Launching;
using WheelWizard.Settings;

namespace WheelWizard.Test.Features.ApplicationIntegration;

public class DiscordInviteLauncherTests
{
    [Fact]
    public async Task WithoutWiiCompiled_ExplainsAndDoesNotLaunch()
    {
        var fixture = new Fixture(recomp: false);

        var result = await fixture.Launcher.LaunchAsync();

        Assert.True(result.IsFailure);
        fixture.Presentation.Received(1).ShowWiiCompiledRequired();
        fixture.Launchers.DidNotReceive().GetActiveLauncher();
    }

    [Fact]
    public async Task WithWiiCompiled_LaunchesWithTheJoinFlagOnlyForThatSession()
    {
        var fixture = new Fixture(recomp: true);
        string? duringLaunch = null;
        fixture
            .Game.Launch()
            .Returns(_ =>
            {
                duringLaunch = Environment.GetEnvironmentVariable(DiscordInviteLauncher.LaunchEnvironmentVariable);
                return Task.FromResult(Ok());
            });

        var result = await fixture.Launcher.LaunchAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal("1", duringLaunch);
        Assert.Null(Environment.GetEnvironmentVariable(DiscordInviteLauncher.LaunchEnvironmentVariable));
        fixture.Presentation.DidNotReceive().ShowWiiCompiledRequired();
    }

    [Fact]
    public async Task FailedLaunch_StillClearsTheJoinFlag()
    {
        var fixture = new Fixture(recomp: true);
        fixture.Game.Launch().Returns(Task.FromException<WheelWizard.Shared.OperationResult>(new IOException("setup missing")));

        await Assert.ThrowsAsync<IOException>(fixture.Launcher.LaunchAsync);

        Assert.Null(Environment.GetEnvironmentVariable(DiscordInviteLauncher.LaunchEnvironmentVariable));
    }

    private sealed class Fixture
    {
        public ISettingsManager Settings { get; } = Substitute.For<ISettingsManager>();
        public ILauncherProvider Launchers { get; } = Substitute.For<ILauncherProvider>();
        public ILauncher Game { get; } = Substitute.For<ILauncher>();
        public IDiscordInvitePresentation Presentation { get; } = Substitute.For<IDiscordInvitePresentation>();
        public DiscordInviteLauncher Launcher { get; }

        public Fixture(bool recomp)
        {
            Settings.IsRecompModeActive().Returns(recomp);
            Launchers.GetActiveLauncher().Returns(Game);
            Game.Launch().Returns(Ok());
            Launcher = new DiscordInviteLauncher(Settings, Launchers, Presentation);
        }
    }
}
