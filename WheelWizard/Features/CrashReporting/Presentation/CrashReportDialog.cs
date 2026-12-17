using System.IO.Abstractions;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Microsoft.Extensions.Logging;
using WheelWizard.Recomp;
using WheelWizard.Settings;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;

namespace WheelWizard.CrashReporting.Presentation;

public sealed class CrashReportDialog(
    ICrashReportUploader uploader,
    ICrashReportCollector collector,
    ICrashReportEnvironment environment,
    ISettingsManager settings,
    IFilePickerService filePicker,
    IFileSystem fileSystem,
    ILogger<CrashReportDialog> logger
) : ICrashReportDialog
{
    private const string RecompNewIssueUrl =
        $"https://github.com/{RecompReleaseResolver.RepositoryOwner}/{RecompReleaseResolver.RepositoryName}/issues/new";

    private static readonly TimeSpan ClipboardTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Raise this when the privacy notice changes, so everyone is asked again.</summary>
    public const int PrivacyNoticeVersion = 2;

    public Task ShowCrashAsync(CrashReport report)
    {
        var box = new MessageBoxWindow().SetMessageType(MessageBoxWindow.MessageType.Error);
        if (report.Source == CrashReportSource.Dolphin)
        {
            box.SetTitleText(t("message_error.last_session_crashed.title")).SetInfoText(t("message_error.last_session_crashed.extra"));
        }
        else
        {
            var info = t("message_error.game_crashed.extra", new { reason = report.Category });
            if (!string.IsNullOrWhiteSpace(report.Details))
                info += "\n\n" + report.Details;
            box.SetTitleText(t("message_error.game_crashed.title")).SetInfoText(info);
        }

        AddReportActions(box, report);
        return box.ShowDialog();
    }

    public void ShowSetupError(OperationError error, CrashReport report) =>
        MessageTranslationHelper.ShowMessage(error, box => AddReportActions(box, report));

    private void AddReportActions(MessageBoxWindow box, CrashReport report)
    {
        // The latest upload; Create issue waits for it, so an issue opened mid-upload still gets the report ID.
        Task<string?>? upload = null;
        box.SetFooterText(t("text.crash_report_notice"));
        box.AddAsyncAction(
            t("action.upload_crash_log"),
            "ArrowUp",
            async button =>
            {
                if (!await EnsurePrivacyAcceptedAsync())
                    return;
                if (
                    report.Source is CrashReportSource.WiiCompiled or CrashReportSource.Dolphin
                    && report.Patches is PatchStatus.Present or PatchStatus.Indexed
                )
                {
                    var confirm = new YesNoWindow()
                        .SetMainText(t("question.crash_patches.title"))
                        .SetExtraText(t("question.crash_patches.extra"))
                        .SetButtonText(t("action.upload_crash_log"), t("action.back"))
                        .SetButtonTones(ActionButtonTone.Brand, ActionButtonTone.Secondary);
                    if (!await confirm.AwaitAnswer())
                        return;
                }

                upload = UploadAsync(box, report);
                var reportId = await upload;
                if (reportId is null)
                    return;

                button.Text = t("text.crash_report_uploaded");
                button.IsEnabled = false;
                var copied = await TryCopyAsync(box, reportId);
                box.SetFooterText(
                    t(copied ? "text.crash_report_id" : "text.crash_report_id_not_copied", new { id = reportId })
                        // A WiiCompiled update failure carries no environment, so no install id to match against.
                        + (
                            report.Source != CrashReportSource.Setup
                            || report.Files.Any(file => file.Name == CrashReportEnvironment.FileName)
                                ? InstallIdLine()
                                : ""
                        )
                );
            },
            ActionButtonTone.Brand
        );

        // Issues go to the WiiCompiled repository, so everything else gets OK and Upload only.
        if (!IsAboutWiiCompiled(report))
            return;

        var openingIssue = false;
        box.AddAction(
            t("action.create_issue"),
            "GithubIcon",
            async () =>
            {
                if (openingIssue)
                    return;
                openingIssue = true;
                try
                {
                    var reportId = upload is null ? null : await upload;
                    if (reportId is not null)
                    {
                        ViewUtils.OpenLink($"{RecompNewIssueUrl}?body={Uri.EscapeDataString($"Crash report ID: {reportId}")}");
                        return;
                    }

                    // Without an upload the issue needs the logs attached, so they open alongside the new issue page.
                    OpenLocalFolder(report);
                    ViewUtils.OpenLink(RecompNewIssueUrl);
                }
                finally
                {
                    openingIssue = false;
                }
            }
        );
    }

    private static bool IsAboutWiiCompiled(CrashReport report) =>
        report.Source switch
        {
            CrashReportSource.WiiCompiled => true,
            CrashReportSource.Setup => report.Reason != OnboardingFailure.Dolphin.Slug()
                && report.Reason != OnboardingFailure.RetroRewind.Slug(),
            _ => false,
        };

    public async Task ShowProblemReportAsync()
    {
        // Asked before the form, so nobody writes a report they then cannot send.
        if (!await EnsurePrivacyAcceptedAsync())
            return;

        string? reportId = null;
        var copied = false;
        var form = new ProblemReportWindow();
        form.OnSend(
            async (category, description, contact) =>
            {
                var report = await Task.Run(() => collector.CollectProblem(category, description, contact));
                var result = await uploader.UploadAsync(report);
                if (result.IsFailure)
                    return result.Error.Message;
                reportId = result.Value;
                // While the form is still open: it is what reaches the clipboard.
                copied = await TryCopyAsync(form, reportId);
                return null;
            }
        );
        await form.ShowDialog();
        if (reportId is null)
            return;

        var thanks = new MessageBoxWindow()
            .SetMessageType(MessageBoxWindow.MessageType.Message)
            .SetTitleText(t("problem_report.sent_title"))
            .SetInfoText(t("problem_report.sent_extra"));
        thanks.SetFooterText(
            t(copied ? "problem_report.sent_id" : "problem_report.sent_id_not_copied", new { id = reportId }) + InstallIdLine()
        );
        await thanks.ShowDialog();
    }

    /// <summary>Every upload needs the privacy notice accepted once; declining sends nothing.</summary>
    private async Task<bool> EnsurePrivacyAcceptedAsync()
    {
        if (settings.Get<int>(settings.REPORT_PRIVACY_ACCEPTED) >= PrivacyNoticeVersion)
            return true;

        var accepted = await new YesNoWindow()
            .SetMainText(t("report_privacy.title"))
            .SetExtraText(t("report_privacy.extra"))
            .SetLink(CrashReportUploader.PrivacyPolicyUrl.ToString(), t("report_privacy.policy"))
            .SetButtonText(t("report_privacy.accept"), t("report_privacy.decline"))
            .SetButtonTones(ActionButtonTone.Brand, ActionButtonTone.Secondary)
            .AwaitAnswer();
        if (accepted)
            settings.Set(settings.REPORT_PRIVACY_ACCEPTED, PrivacyNoticeVersion);
        return accepted;
    }

    /// <summary>Asking for a copy of a report needs this id too, since report IDs are sometimes posted in public.</summary>
    private string InstallIdLine()
    {
        try
        {
            return "\n" + t("report_privacy.install_id", new { id = environment.InstallId() });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not read the install id");
            return "";
        }
    }

    private async Task<string?> UploadAsync(MessageBoxWindow box, CrashReport report)
    {
        var result = await uploader.UploadAsync(report);
        if (result.IsSuccess)
            return result.Value;
        box.SetFooterText(result.Error.Message);
        return null;
    }

    /// <summary>The upload already worked; a missing or busy clipboard only means the user copies the ID from the footer.</summary>
    private async Task<bool> TryCopyAsync(Control box, string text)
    {
        var clipboard = TopLevel.GetTopLevel(box)?.Clipboard;
        if (clipboard is null)
            return false;
        try
        {
            // A clipboard manager that never answers (seen on X11) must not keep the message locked open.
            await clipboard.SetTextAsync(text).WaitAsync(ClipboardTimeout);
            return true;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not copy the crash report ID to the clipboard");
            return false;
        }
    }

    private void OpenLocalFolder(CrashReport report)
    {
        if (string.IsNullOrEmpty(report.LocalFolderPath))
            return;
        fileSystem.Directory.CreateDirectory(report.LocalFolderPath);
        filePicker.OpenFolderInFileManager(report.LocalFolderPath);
    }
}
