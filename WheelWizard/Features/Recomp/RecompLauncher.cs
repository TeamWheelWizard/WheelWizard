using WheelWizard.CrashReporting;
using WheelWizard.CustomDistributions;
using WheelWizard.Launching;
using WheelWizard.Models.Enums;
using WheelWizard.Mods;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Recomp;

/// <summary>Coordinates distribution readiness, NAND choices and recomp setup through injected presentation.</summary>
public class RecompLauncher(
    IRecompInstallService installService,
    ICustomDistributionSingletonService customDistributions,
    IModsLaunchService modsLaunchService,
    IRecompDolphinDataService dolphinData,
    ICustomDistributionPaths distributionPaths,
    IModOperationPresentation modPresentation,
    IRecompPresentation presentation,
    ILaunchPrompts launchPrompts,
    ICrashReportCollector crashReports
) : ILauncher
{
    public string GameTitle { get; } = "WiiCompiled";

    public async Task<OperationResult> Launch()
    {
        try
        {
            var target = distributionPaths.PatchesFolderPath;
            var clear = await modsLaunchService.ShouldAskToClearTargetFolderAsync(target) && await launchPrompts.ConfirmPatchCleanupAsync();
            var modsResult = await modPresentation.RunAsync(
                (progress, _) => modsLaunchService.PrepareModsForLaunch(target, clear, progress)
            );
            if (modsResult.IsFailure)
                return modsResult;

            var preparation = await presentation.RunAsync(
                RecompOperationKind.PrepareLaunch,
                async operation =>
                {
                    var result = await installService.ReconcileForLaunchAsync(operation.InstallProgress, operation.CancellationToken);
                    if (operation.CancellationToken.IsCancellationRequested)
                        return CancellationWarning("WiiCompiled launch preparation was cancelled.");
                    return result;
                }
            );
            if (preparation.IsFailure)
                return preparation;

            // The NAND and Retro Rewind folders can move between launches; Config.toml must follow them.
            var pathsResult = await Task.Run(dolphinData.ApplyPathsToRecompConfig);
            if (pathsResult.IsFailure)
                return pathsResult;

            if (await Task.Run(dolphinData.CheckNandForRepair) is { } repair)
            {
                var choice = await presentation.ChooseNandRepairAsync(repair);
                if (choice is null)
                    return CancellationWarning("Wii data repair was cancelled.");

                var result = await presentation.RunAsync(
                    RecompOperationKind.CopyNand,
                    _ => Task.Run(() => dolphinData.RepairNand(repair, choice.BackupPath))
                );
                if (result.IsFailure)
                    return result;
            }

            // The presentation scope closes before launching; the game session is not cancellable.
            var runsBefore = await Task.Run(crashReports.SnapshotWiiCompiledRuns);
            var launchResult = await installService.LaunchAsync(CancellationToken.None);

            // Wheel Wizard asks the runtime to skip its own fatal popup, so every launch path (Home, startup, Discord
            // invites) has to show the crash here instead. A crash replaces the plain "exited with code" error.
            var crash = await Task.Run(() => crashReports.FindWiiCompiledCrash(runsBefore));
            if (crash is null)
                return launchResult;
            await launchPrompts.OfferCrashReportAsync(crash);
            return Ok();
        }
        catch (OperationCanceledException)
        {
            return CancellationWarning("WiiCompiled launch preparation was cancelled.");
        }
    }

    public async Task<OperationResult> Install()
    {
        var nandChoice = await AskForDolphinNandChoiceAsync();
        if (nandChoice.IsFailure)
            return nandChoice;

        var installResult = await RunSetupAsync(RecompOperationKind.Install);
        if (installResult.IsFailure)
            return installResult;

        // The recomp compiled without any NAND knowledge; pointing its Config.toml at the chosen
        // Wii data is what makes the choice real, and it applies on the very next launch.
        return dolphinData.ApplyPathsToRecompConfig();
    }

    /// <summary>
    /// The setup service selects its full-release or targeted-repair operation after Retro Rewind
    /// has been brought current below, and only after --check-products says work is needed.
    /// Re-applying the NAND setting afterwards keeps an installation in sync when the user moved or
    /// re-linked their Dolphin data since the last one.
    /// </summary>
    public async Task<OperationResult> Update()
    {
        var updateResult = await RunSetupAsync(RecompOperationKind.Update);
        if (updateResult.IsFailure)
            return updateResult;

        return dolphinData.ApplyPathsToRecompConfig();
    }

    public async Task<WheelWizardStatus> GetCurrentStatus()
    {
        // While a launch or setup operation is running, the session only got this far by being
        // ready
        if (installService.OperationInFlight)
            return WheelWizardStatus.Ready;

        try
        {
            var retroRewindStatus = await customDistributions.RetroRewind.GetCurrentStatusAsync();
            if (retroRewindStatus.IsFailure)
                return WheelWizardStatus.NoServer;

            switch (retroRewindStatus.Value)
            {
                // This would mean that Wheel Wizard is configured to use Dolphin instead
                case WheelWizardStatus.NoDolphinExtension:
                    return WheelWizardStatus.ConfigNotFinished;

                case WheelWizardStatus.ConfigNotFinished:
                case WheelWizardStatus.NotInstalled:
                case WheelWizardStatus.OutOfDate:
                case WheelWizardStatus.NoRecompExtension:
                case WheelWizardStatus.NoServer:
                    return retroRewindStatus.Value;
            }

            var recompStatus = await installService.GetCurrentStatusAsync();
            if (recompStatus is not (WheelWizardStatus.Ready or WheelWizardStatus.NoServerButInstalled))
                return recompStatus;

            return
                retroRewindStatus.Value == WheelWizardStatus.NoServerButInstalled || recompStatus == WheelWizardStatus.NoServerButInstalled
                ? WheelWizardStatus.NoServerButInstalled
                : WheelWizardStatus.Ready;
        }
        catch (Exception)
        {
            return WheelWizardStatus.NoServer;
        }
    }

    /// <summary>
    /// A fresh install is the moment the user decides where WiiCompiled's Wii data comes from: their
    /// existing Dolphin NAND, a copy of it, or nothing. Dolphin advises against other programs using
    /// its NAND in place, so that trade-off is the user's call, not a silent default. An installed
    /// setup keeps whatever was chosen before; the Recomp Settings page is where that changes later.
    /// "Installed" only looks at the setup host, which an update or a cleanup can remove, so a choice that was
    /// already made (or WiiCompiled data that is already there) counts too: asking again could switch to other data.
    /// </summary>
    private async Task<OperationResult> AskForDolphinNandChoiceAsync()
    {
        if (installService.IsInstalled || await Task.Run(() => dolphinData.HasNandChoice))
            return Ok();

        // There is no Dolphin data to offer, so the recomp simply starts with its own.
        var sourceNand = await Task.Run(() => dolphinData.SourceNandFolderPath);
        if (sourceNand is null)
            return dolphinData.ApplyNandChoice(RecompNandChoice.Private);

        if (!await presentation.ConfirmUseDolphinDataAsync())
            return dolphinData.ApplyNandChoice(RecompNandChoice.Private);

        if (!await presentation.ConfirmCopyDolphinDataAsync())
            return dolphinData.ApplyNandChoice(RecompNandChoice.Share);

        return await presentation.RunAsync(
            RecompOperationKind.CopyNand,
            _ => Task.Run(() => dolphinData.ApplyNandChoice(RecompNandChoice.Copy))
        );
    }

    private async Task<OperationResult> RunSetupAsync(RecompOperationKind kind)
    {
        try
        {
            return await presentation.RunAsync(
                kind,
                async operation =>
                {
                    var retroRewindResult = await EnsureRetroRewindCurrentAsync(operation.DistributionOperation);
                    if (retroRewindResult.IsFailure)
                        return operation.CancellationToken.IsCancellationRequested
                            ? CancellationWarning("WiiCompiled installation was cancelled.")
                            : retroRewindResult.Error;

                    var committed = retroRewindResult.Value;
                    if (!committed && operation.CancellationToken.IsCancellationRequested)
                        return CancellationWarning("WiiCompiled installation was cancelled.");

                    // Once RR succeeds, the matching recomp reconciliation must finish even if Cancel races completion.
                    operation.Report(new(CanCancel: !committed));
                    var result = await installService.InstallAsync(
                        operation.InstallProgress,
                        presentation.ConfirmOfflineInstallAsync,
                        committed ? CancellationToken.None : operation.CancellationToken
                    );
                    return result.IsFailure && !committed && operation.CancellationToken.IsCancellationRequested
                        ? CancellationWarning("WiiCompiled installation was cancelled.")
                        : result;
                }
            );
        }
        catch (OperationCanceledException)
        {
            return CancellationWarning("WiiCompiled installation was cancelled.");
        }
    }

    private static OperationError CancellationWarning(string message) => Fail(message, MessageTranslation.Warning_RecompOperationCancelled);

    private async Task<OperationResult<bool>> EnsureRetroRewindCurrentAsync(DistributionOperation operation)
    {
        operation.CancellationToken.ThrowIfCancellationRequested();
        var status = await customDistributions.RetroRewind.GetCurrentStatusAsync(operation.CancellationToken);
        operation.CancellationToken.ThrowIfCancellationRequested();
        if (status.IsFailure)
            return status.Error;

        var requiresCommit = status.Value is WheelWizardStatus.NotInstalled or WheelWizardStatus.OutOfDate;
        var result = status.Value switch
        {
            WheelWizardStatus.Ready or WheelWizardStatus.NoServerButInstalled => Ok(),
            WheelWizardStatus.NotInstalled => await customDistributions.RetroRewind.InstallAsync(operation),
            WheelWizardStatus.OutOfDate => await customDistributions.RetroRewind.UpdateAsync(operation),
            WheelWizardStatus.ConfigNotFinished => Fail(t("message_warning.not_find_game.extra")),
            WheelWizardStatus.NoRecompExtension => Fail(
                "Retro Rewind was not checked because the Wiicompiled Flatpak extension is missing"
            ),
            WheelWizardStatus.NoDolphinExtension => Fail("Retro Rewind was not checked because the Dolphin Flatpak extension is missing"),
            WheelWizardStatus.NoServer => Fail("Retro Rewind could not be checked or installed because its update service is unavailable."),
            _ => Fail("Retro Rewind is not ready for WiiCompiled."),
        };

        if (result.IsFailure)
            return result.Error;
        if (!requiresCommit && operation.CancellationToken.IsCancellationRequested)
            return Fail("Retro Rewind update was cancelled.");
        return Ok(requiresCommit);
    }
}
