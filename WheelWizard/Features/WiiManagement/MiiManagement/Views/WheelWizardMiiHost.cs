using System.IO.Abstractions;
using WheelWizard.Settings;
using WheelWizard.Settings.Views;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;

namespace WheelWizard.WiiManagement.MiiManagement.Views;

/// <summary>Connects the shared Mii views to Wheel Wizard's settings and messages.</summary>
internal class WheelWizardMiiHost(ISettingsManager settings) : IMiiEditorHost
{
    protected ISettingsManager Settings { get; } = settings;

    public string MacAddress => Settings.Get<string>(Settings.MACADDRESS);

    public bool AnimationsEnabled => Settings.ENABLE_ANIMATIONS.Get();

    public bool ShowSantaHat
    {
        get => Settings.MII_EDITOR_HAT.Get();
        set => SettingsEditing.Set(Settings, Settings.MII_EDITOR_HAT, value);
    }

    public void ShowNotice(string message, MiiNoticeKind kind = MiiNoticeKind.Success) =>
        ViewUtils.ShowSnackbar(
            message,
            kind switch
            {
                MiiNoticeKind.Warning => ViewUtils.SnackbarType.Warning,
                MiiNoticeKind.Danger => ViewUtils.SnackbarType.Danger,
                _ => ViewUtils.SnackbarType.Success,
            }
        );

    public Task<bool> AskAsync(MiiQuestion question)
    {
        var window = new YesNoWindow().SetMainText(question.Title).SetExtraText(question.Extra);
        if (question.DestructiveButtons is { } buttons)
            window.SetButtonText(buttons.Yes, buttons.No).SetButtonTones(ActionButtonTone.Danger, ActionButtonTone.Secondary);
        return window.AwaitAnswer();
    }
}

/// <summary>Adds the Mii database and file pickers for the list of Miis.</summary>
internal sealed class WheelWizardMiiManagerHost(ISettingsManager settings, IFilePickerService filePicker, IFileSystem fileSystem)
    : WheelWizardMiiHost(settings),
        IMiiManagerHost
{
    public bool CanCreateDatabase => Settings.PathsSetupCorrectly();

    public void ShowError(OperationError error) => MessageTranslationHelper.ShowMessage(error);

    public Task ShowMessageAsync(MessageTranslation message) => MessageTranslationHelper.AwaitMessageAsync(message);

    public async Task<IReadOnlyList<Func<Stream>>> PickImportFilesAsync()
    {
        var paths = await filePicker.OpenFilePickerAsync(
            fileType: FilePickerFilters.Miis,
            allowMultiple: true,
            title: "Select Mii file(s)"
        );
        return paths.Select(path => (Func<Stream>)(() => fileSystem.File.OpenRead(path))).ToList();
    }

    public async Task<string?> ExportMiiAsync(string suggestedName, byte[] contents)
    {
        var path = await filePicker.SaveFileAsync(
            title: "Save Mii as file",
            fileTypes: [FilePickerFilters.Miis],
            defaultFileName: suggestedName
        );
        if (path == null)
            return null;

        var file = fileSystem.FileInfo.New(path);
        await MiiExportFile.WriteAsync(file.Open(FileMode.Create, FileAccess.Write), contents);
        return file.FullName;
    }
}
