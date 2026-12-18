using Microsoft.Extensions.Logging;
using WheelWizard.ApplicationIntegration;
using WheelWizard.AutoUpdating;
using WheelWizard.GameBanana.InstallRequests;
using WheelWizard.Launching;
using WheelWizard.Models.Enums;
using WheelWizard.Mods;
using WheelWizard.RrRooms;
using WheelWizard.Settings;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.ApplicationLifecycle;

public interface IApplicationStartup
{
    Task RunAsync(StartupOptions options, CancellationToken cancellationToken = default);

    /// <summary>Handles a later launch's link, invite or <c>--launch</c> that was handed to this running instance.</summary>
    Task HandleActivationAsync(StartupOptions options, CancellationToken cancellationToken = default);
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
    ILaunchPrompts prompts,
    ILogger<ApplicationStartup> logger
) : IApplicationStartup
{
    public async Task RunAsync(StartupOptions options, CancellationToken cancellationToken = default)
    {
        // #todo: pass shutdown cancellation into the startup operations too; cancelling these waits leaves their work running.
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var openedProtocol = await HandleProtocolAsync(options, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            await updates.CheckForUpdatesAsync().WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await badges.LoadBadgesAsync().WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            liveUpdates.Start();
            cancellationToken.ThrowIfCancellationRequested();

            await HandleLaunchRequestAsync(
                options.LaunchRetroRewind || (!openedProtocol && settings.Get<bool>(settings.LAUNCH_RR_ON_STARTUP)),
                options.AcceptDiscordInvite,
                cancellationToken
            );
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to initialize application: {Message}", exception.Message);
        }
    }

    public async Task HandleActivationAsync(StartupOptions options, CancellationToken cancellationToken = default)
    {
        try
        {
            await HandleProtocolAsync(options, cancellationToken);
            await HandleLaunchRequestAsync(options.LaunchRetroRewind, options.AcceptDiscordInvite, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to handle a launch handed to this instance: {Message}", exception.Message);
        }
    }

    private async Task<bool> HandleProtocolAsync(StartupOptions options, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.ProtocolArgument))
            return false;

        var reload = await mods.ReloadAsync().WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (reload.IsFailure)
            logger.LogError(
                reload.Error.Exception,
                "Failed to reload mods before opening protocol window: {Message}",
                reload.Error.Message
            );
        await installRequests.HandleAsync(options.ProtocolArgument).WaitAsync(cancellationToken);
        return true;
    }

    private async Task HandleLaunchRequestAsync(bool launch, bool acceptDiscordInvite, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (acceptDiscordInvite)
        {
            var result = await discordInvites.LaunchAsync().WaitAsync(cancellationToken);
            if (result.IsFailure && !await ShowPatchWarningAsync(result.Error, cancellationToken))
                logger.LogWarning(
                    result.Error.Exception,
                    "Failed to launch Retro Rewind for a Discord invite: {Message}",
                    result.Error.Message
                );
        }
        else if (launch)
        {
            await LaunchOnStartupAsync(cancellationToken);
        }
    }

    private async Task LaunchOnStartupAsync(CancellationToken cancellationToken)
    {
        var launcher = launchers.GetActiveLauncher();
        var status = await launcher.GetCurrentStatus().WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (status is WheelWizardStatus.OutOfDate)
        {
            var update = await launcher.Update().WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (update.IsFailure)
            {
                logger.LogError(
                    update.Error.Exception,
                    "Failed to update {Game} before the startup launch: {Message}",
                    launcher.GameTitle,
                    update.Error.Message
                );
                return;
            }
        }
        else if (status is not (WheelWizardStatus.Ready or WheelWizardStatus.NoServerButInstalled))
        {
            logger.LogInformation(
                "Skipping the startup launch because {Game} is not ready to play ({Status}).",
                launcher.GameTitle,
                status
            );
            return;
        }

        var result = await launcher.Launch().WaitAsync(cancellationToken);
        if (result.IsFailure && !await ShowPatchWarningAsync(result.Error, cancellationToken))
            logger.LogError(result.Error.Exception, "Failed to launch Retro Rewind on startup: {Message}", result.Error.Message);
    }

    private async Task<bool> ShowPatchWarningAsync(OperationError error, CancellationToken cancellationToken)
    {
        if (
            error.MessageTranslation
            is not (MessageTranslation.Warning_AwardArchiveInMod or MessageTranslation.Warning_AwardArchiveInPatches)
        )
            return false;

        cancellationToken.ThrowIfCancellationRequested();
        await prompts.ShowLaunchWarningAsync(error).WaitAsync(cancellationToken);
        return true;
    }
}
