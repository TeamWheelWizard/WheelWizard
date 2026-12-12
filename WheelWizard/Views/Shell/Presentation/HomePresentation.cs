using System.IO.Abstractions;
using WheelWizard.ApplicationData;
using WheelWizard.ApplicationLifecycle.Logging;
using WheelWizard.Recomp;
using WheelWizard.Settings.Views;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Navigation;
using WheelWizard.Views.Shell.ViewModels;

namespace WheelWizard.Views.Shell.Presentation;

public sealed class HomePresentation(
    INavigationService navigation,
    IFilePickerService filePicker,
    IApplicationDataLocation applicationData,
    IFileSystem fileSystem
) : IHomePresentation
{
    private const string RecompNewIssueUrl =
        $"https://github.com/{RecompReleaseResolver.RepositoryOwner}/{RecompReleaseResolver.RepositoryName}/issues/new";

    public void ShowError(OperationError error) => MessageTranslationHelper.ShowMessage(error);

    public void ShowRecompSetupError(OperationError error) =>
        MessageTranslationHelper.ShowMessage(
            error,
            box =>
                box.AddAction(t("action.open_log_folder"), "Folder", OpenLogFolder)
                    .AddAction(
                        t("action.create_issue"),
                        "GithubIcon",
                        () =>
                        {
                            // The issue needs the logs attached, so they open alongside the new issue page.
                            OpenLogFolder();
                            ViewUtils.OpenLink(RecompNewIssueUrl);
                        }
                    )
        );

    public void OpenSettings() => navigation.NavigateTo<SettingsPage>();

    public void SetCloseGuarded(bool guarded) => ViewUtils.GetLayout().SetCloseGuarded(guarded);

    public async Task ShowLaunchPromptAsync(HomeLaunchPrompt prompt) =>
        await new YesNoWindow()
            .SetMainText(prompt.MainText)
            .SetExtraText(prompt.ExtraText)
            .SetButtonText(prompt.YesText, prompt.NoText)
            .AwaitAnswer();

    private void OpenLogFolder()
    {
        var logs = fileSystem.Path.Combine(applicationData.DirectoryPath, LogFileFactory.LogsFolderName);
        fileSystem.Directory.CreateDirectory(logs);
        filePicker.OpenFolderInFileManager(logs);
    }
}
