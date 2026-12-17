using System.IO.Abstractions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using WheelWizard.CustomDistributions;
using WheelWizard.CustomDistributions.Presentation;
using WheelWizard.Recomp;
using WheelWizard.Settings;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Dialogs;

namespace WheelWizard.Settings.Views;

public partial class OtherSettings : UserControl
{
    private readonly IFileSystem fileSystem;

    private readonly bool _settingsAreDisabled;

    private IFilePickerService FilePicker { get; }

    private ICustomDistributionPaths DistributionPaths { get; }

    private ICustomDistributionSingletonService CustomDistributionSingletonService { get; }

    private ISettingsManager SettingsService { get; }

    public OtherSettings(
        IFileSystem fileSystem,
        IFilePickerService filePicker,
        ICustomDistributionPaths distributionPaths,
        ICustomDistributionSingletonService customDistributionSingletonService,
        ISettingsManager settingsService
    )
    {
        this.fileSystem = fileSystem;
        FilePicker = filePicker;
        DistributionPaths = distributionPaths;
        CustomDistributionSingletonService = customDistributionSingletonService;
        SettingsService = settingsService;
        InitializeComponent();
        _settingsAreDisabled = !SettingsService.DolphinPathsSetupCorrectly();
        DisabledWarningText.IsVisible = _settingsAreDisabled;

        // Recomp can be enabled with only a game image configured. Disable the Dolphin-only
        // controls individually so the recomp switch never becomes trapped behind Dolphin setup.
        LaunchRrOnStartup.IsEnabled = !_settingsAreDisabled;
        DolphinReinstallButton.IsEnabled = !_settingsAreDisabled;
        OpenGameFolderButton.IsEnabled = !_settingsAreDisabled && fileSystem.Directory.Exists(DistributionPaths.RootFolderPath);
        OpenSaveFolderButton.IsEnabled = !_settingsAreDisabled;
        if (!_settingsAreDisabled)
            LoadSettings();
        ForceLoadSettings();
        RefreshRetroRewindVersion();

        // Attach event handlers after loading settings to avoid unwanted triggers
        LaunchRrOnStartup.IsCheckedChanged += ClickLaunchRrOnStartup;
        EnableRecomp.IsCheckedChanged += ClickEnableRecomp;
    }

    private void LoadSettings()
    {
        // Only loads when the settings are not disabled (aka when the paths are set up correctly)
        LaunchRrOnStartup.IsChecked = SettingsService.Get<bool>(SettingsService.LAUNCH_RR_ON_STARTUP);
        OpenGameFolderButton.IsEnabled = fileSystem.Directory.Exists(DistributionPaths.RootFolderPath);
        OpenSaveFolderButton.IsEnabled = fileSystem.Directory.Exists(DistributionPaths.SaveFolderPath);
    }

    private void ForceLoadSettings()
    {
        // Always loads

        // The recomp only runs where a setup backend exists for it, so elsewhere the whole section stays hidden.
        // A Windows too old for the setup still shows it, to say why it cannot be turned on.
        var recompSupported = RecompPlatform.IsSupported;
        RecompSectionLabel.IsVisible = recompSupported || RecompPlatform.IsWindowsTooOld;
        RecompBorder.IsVisible = recompSupported || RecompPlatform.IsWindowsTooOld;
        EnableRecomp.IsEnabled = recompSupported;
        if (recompSupported)
            EnableRecomp.IsChecked = SettingsService.Get<bool>(SettingsService.ENABLE_RECOMP);
        else if (RecompPlatform.IsWindowsTooOld)
            EnableRecompHelperText.Text = t("helper_text.recomp_needs_newer_windows");
    }

    private void RefreshRetroRewindVersion()
    {
        var version = CustomDistributionSingletonService.RetroRewind.GetCurrentVersion()?.ToString() ?? t("state.unknown");
        RetroRewindVersionText.Text = t("helper_text.installed_version", new { version = version });
    }

    private void ClickLaunchRrOnStartup(object? sender, RoutedEventArgs e)
    {
        SettingsEditing.Set(SettingsService, SettingsService.LAUNCH_RR_ON_STARTUP, LaunchRrOnStartup.IsChecked == true);
    }

    private void ClickEnableRecomp(object? sender, RoutedEventArgs e)
    {
        SettingsEditing.Set(SettingsService, SettingsService.ENABLE_RECOMP, EnableRecomp.IsChecked == true);
    }

    private async void Reinstall_RetroRewind(object sender, RoutedEventArgs e)
    {
        var progressWindow = new ProgressWindow();
        OperationResult result;
        try
        {
            progressWindow.Show();
            result = await CustomDistributionSingletonService.RetroRewind.ReinstallAsync(progressWindow);
        }
        catch (Exception exception)
        {
            result = Fail(exception);
        }
        finally
        {
            progressWindow.Close();
            RefreshRetroRewindVersion();
        }

        if (result.IsFailure)
            MessageTranslationHelper.ShowMessage(result.Error);
    }

    private void OpenSaveFolder_OnClick(object? sender, RoutedEventArgs e)
    {
        FilePicker.OpenFolderInFileManager(DistributionPaths.SaveFolderPath);
    }

    private void GameFileFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (!fileSystem.Directory.Exists(DistributionPaths.RootFolderPath))
            return;

        FilePicker.OpenFolderInFileManager(DistributionPaths.RootFolderPath);
    }
}
