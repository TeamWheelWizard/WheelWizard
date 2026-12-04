using WheelWizard.Launching;
using WheelWizard.Settings;

namespace WheelWizard.ApplicationIntegration;

public interface IDiscordInvitePresentation
{
    void ShowWiiCompiledRequired();
}

public interface IDiscordInviteLauncher
{
    Task<OperationResult> LaunchAsync();
}

/// <summary>
/// Discord starts Wheel Wizard through its <c>discord-&lt;application id&gt;</c> protocol when someone accepts a
/// Retro Rewind room invite while the game is closed. The invite itself is handed to the game by Discord once
/// it connects, so Wheel Wizard only starts WiiCompiled and tells it to wait for that invite while booting.
/// </summary>
public sealed class DiscordInviteLauncher(ISettingsManager settings, ILauncherProvider launchers, IDiscordInvitePresentation presentation)
    : IDiscordInviteLauncher
{
    /// <summary>The Retro Rewind Discord application that Pulsar shows its presence under.</summary>
    public const string ApplicationId = "1471316950004006963";

    public const string Scheme = "discord-" + ApplicationId;

    /// <summary>Read by WiiCompiled's runtime; inherited through the setup host that starts it.</summary>
    public const string LaunchEnvironmentVariable = "WIICOMPILED_DISCORD_JOIN";

    public static bool IsLaunchArgument(string argument) => argument.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase);

    public async Task<OperationResult> LaunchAsync()
    {
        // Only WiiCompiled can accept invites: Dolphin's Discord support has no way to hand them to the game.
        if (!settings.IsRecompModeActive())
        {
            presentation.ShowWiiCompiledRequired();
            return Fail("Discord invites need WiiCompiled.");
        }

        Environment.SetEnvironmentVariable(LaunchEnvironmentVariable, "1");
        try
        {
            return await launchers.GetActiveLauncher().Launch();
        }
        finally
        {
            // The launch only returns once the game exits, so later launches from this session boot normally.
            Environment.SetEnvironmentVariable(LaunchEnvironmentVariable, null);
        }
    }
}
