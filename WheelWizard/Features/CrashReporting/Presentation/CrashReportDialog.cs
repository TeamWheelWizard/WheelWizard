using System.IO.Abstractions;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Microsoft.Extensions.Logging;
using WheelWizard.Recomp;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;

namespace WheelWizard.CrashReporting.Presentation;

public sealed class CrashReportDialog(
    ICrashReportUploader uploader,
    IFilePickerService filePicker,
    IFileSystem fileSystem,
    ILogger<CrashReportDialog> logger
) : ICrashReportDialog
{
    private const string RecompNewIssueUrl =
        $"https://github.com/{RecompReleaseResolver.RepositoryOwner}/{RecompReleaseResolver.RepositoryName}/issues/new";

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
        string? reportId = null;
        box.SetFooterText(t("text.crash_report_notice"));
        box.AddAsyncAction(
            t("action.upload_crash_log"),
            "ArrowUp",
            async button =>
            {
                var result = await uploader.UploadAsync(report);
                if (result.IsFailure)
                {
                    box.SetFooterText(result.Error.Message);
                    return;
                }

                reportId = result.Value;
                button.Text = t("text.crash_report_uploaded");
                button.IsEnabled = false;
                var copied = await TryCopyAsync(box, reportId);
                box.SetFooterText(t(copied ? "text.crash_report_id" : "text.crash_report_id_not_copied", new { id = reportId }));
            },
            ActionButtonTone.Brand
        );

        // Retro Rewind on Dolphin gets OK and Upload only; issues are for WiiCompiled.
        if (report.Source == CrashReportSource.Dolphin)
            return;

        box.AddAction(
            t("action.create_issue"),
            "GithubIcon",
            () =>
            {
                if (reportId is not null)
                {
                    ViewUtils.OpenLink($"{RecompNewIssueUrl}?body={Uri.EscapeDataString($"Crash report ID: {reportId}")}");
                    return;
                }

                // Without an upload the issue needs the logs attached, so they open alongside the new issue page.
                OpenLocalFolder(report);
                ViewUtils.OpenLink(RecompNewIssueUrl);
            }
        );
    }

    /// <summary>The upload already worked; a missing or busy clipboard only means the user copies the ID from the footer.</summary>
    private async Task<bool> TryCopyAsync(Control box, string text)
    {
        var clipboard = TopLevel.GetTopLevel(box)?.Clipboard;
        if (clipboard is null)
            return false;
        try
        {
            await clipboard.SetTextAsync(text);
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
