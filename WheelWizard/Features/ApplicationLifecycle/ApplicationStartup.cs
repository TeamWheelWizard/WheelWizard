using Microsoft.Extensions.Logging;
using WheelWizard.ApplicationIntegration;
using WheelWizard.AutoUpdating;
using WheelWizard.GameBanana.InstallRequests;
using WheelWizard.Launching;
using WheelWizard.Mods;
using WheelWizard.RrRooms;
using WheelWizard.Settings;

namespace WheelWizard.ApplicationLifecycle;

public interface IApplicationStartup
{
    Task RunAsync(StartupOptions options, CancellationToken cancellationToken = default);
}

public sealed class ApplicationStartup(
    IModManager mods,
    IModInstallRequestHandler installRequests,
    IAutoUpdaterSingletonService updates,
    IRrBadgeSingletonService badges,
    IApplicationLiveUpdates liveUpdates,
    ISettingsManager settings,
    ILauncherProvider launchers,
    IDiscordInviteLauncher discordInvites,
    ILogger<ApplicationStartup> logger
) : IApplicationStartup
{
    public async Task RunAsync(StartupOptions options, CancellationToken cancellationToken = default)
    {
        // #todo: pass shutdown cancellation into the startup operations too; cancelling these waits leaves their work running.
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var openedProtocol = !string.IsNullOrWhiteSpace(options.ProtocolArgument);
            if (openedProtocol)
            {
                var reload = await mods.ReloadAsync().WaitAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (reload.IsFailure)
                    logger.LogError(
                        reload.Error.Exception,
                        "Failed to reload mods before opening protocol window: {Message}",
                        reload.Error.Message
                    );
                await installRequests.HandleAsync(options.ProtocolArgument!).WaitAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            await updates.CheckForUpdatesAsync().WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await badges.LoadBadgesAsync().WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            liveUpdates.Start();
            cancellationToken.ThrowIfCancellationRequested();

            if (options.AcceptDiscordInvite)
            {
                var result = await discordInvites.LaunchAsync().WaitAsync(cancellationToken);
                if (result.IsFailure)
                    logger.LogWarning(
                        result.Error.Exception,
                        "Failed to launch Retro Rewind for a Discord invite: {Message}",
                        result.Error.Message
                    );
            }
            else if (options.LaunchRetroRewind || (!openedProtocol && settings.Get<bool>(settings.LAUNCH_RR_ON_STARTUP)))
            {
                var result = await launchers.GetActiveLauncher().Launch().WaitAsync(cancellationToken);
                if (result.IsFailure)
                    logger.LogError(result.Error.Exception, "Failed to launch Retro Rewind on startup: {Message}", result.Error.Message);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to initialize application: {Message}", exception.Message);
        }
    }
}
