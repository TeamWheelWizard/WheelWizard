using System.IO.Abstractions;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using WheelWizard.Recomp;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;

namespace WheelWizard.CrashReporting.Presentation;

public sealed class CrashReportDialog(ICrashReportUploader uploader, IFilePickerService filePicker, IFileSystem fileSystem)
    : ICrashReportDialog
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
                box.SetFooterText(t("text.crash_report_id", new { id = reportId }));
                var clipboard = TopLevel.GetTopLevel(box)?.Clipboard;
                if (clipboard is not null)
                    await clipboard.SetTextAsync(reportId);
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

    private void OpenLocalFolder(CrashReport report)
    {
        if (string.IsNullOrEmpty(report.LocalFolderPath))
            return;
        fileSystem.Directory.CreateDirectory(report.LocalFolderPath);
        filePicker.OpenFolderInFileManager(report.LocalFolderPath);
    }
}
