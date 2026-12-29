using System.IO.Abstractions;
using WheelWizard.CustomCharacters;
using WheelWizard.Settings;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Views.Shell.Navigation;
using WheelWizard.WiiManagement.MiiManagement.Views.Editor;

namespace WheelWizard.WiiManagement.MiiManagement.Views;

/// <summary>The shared Mii manager as a Wheel Wizard page.</summary>
public sealed class MiiListPage : MiiManagerView
{
    public MiiListPage(
        IFilePickerService filePicker,
        ICustomCharactersService customCharactersService,
        IMiiDbService miiDbService,
        IMiiRepositoryService miiRepositoryService,
        IFileSystem fileSystem,
        ISettingsManager settingsService,
        INavigationService navigation
    )
        : base(
            new WheelWizardMiiManagerHost(settingsService, filePicker, fileSystem),
            customCharactersService,
            miiDbService,
            miiRepositoryService
        )
    {
        EditRequested += mii => navigation.NavigateTo<MiiEditorPage>(new MiiEditorRequest(mii));
    }
}
