using WheelWizard.CrashReporting;
using WheelWizard.Launching;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Dialogs;

namespace WheelWizard.Launching.Presentation;

public sealed class LaunchPrompts(ICrashReportDialog crashDialog) : ILaunchPrompts
{
    public Task<bool> ConfirmPatchCleanupAsync() =>
        new YesNoWindow()
            .SetButtonText(t("action.delete"), t("action.keep"))
            .SetMainText(t("question.launch_clear_mods_found.title"))
            .SetExtraText(t("question.launch_clear_patches_found.extra"))
            .AwaitAnswer();

    public Task OfferCrashReportAsync(CrashReport report) => crashDialog.ShowCrashAsync(report);

    public Task ShowLaunchWarningAsync(OperationError error) => MessageTranslationHelper.AwaitMessageAsync(error);
}
