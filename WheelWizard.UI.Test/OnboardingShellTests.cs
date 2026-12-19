using System.IO.Abstractions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.CrashReporting;
using WheelWizard.CustomDistributions;
using WheelWizard.DiscImages;
using WheelWizard.DolphinInstaller;
using WheelWizard.MiiImages.Views;
using WheelWizard.Mods;
using WheelWizard.Onboarding;
using WheelWizard.Onboarding.Views;
using WheelWizard.Recomp.Domain;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Shared.Services;
using WheelWizard.Views.Components;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Navigation;
using WheelWizard.Views.Shell.Views;

namespace WheelWizard.UI.Test;

public class OnboardingShellTests
{
    [AvaloniaFact]
    public async Task WiiCompiledSetup_ShowsSteamOsHelpAndClearsItOnRetry()
    {
        var onboarding = Substitute.For<IOnboardingService>();
        onboarding.IsWiiCompiledAvailable.Returns(true);
        onboarding.CheckGameFile("game.rvz").Returns(new GameFileCheck(true, "Ready"));
        onboarding.SetGameFile("game.rvz").Returns(OperationResult.Ok());
        onboarding.ApplyDefaultNandChoiceAsync().Returns(OperationResult.Ok());
        OperationResult warning = OperationError.Fail("Link failed", MessageTranslation.Warning_RecompSteamOs);
        OperationResult unsupported = OperationError.Fail("Wrong disc", MessageTranslation.Warning_RecompUnsupportedDisc);
        OperationResult other = OperationError.Fail("Another error");
        onboarding
            .FinishWiiCompiledAsync(Arg.Any<IProgress<RecompInstallProgress>>(), Arg.Any<CancellationToken>())
            .Returns(warning, unsupported, other);
        var download = Substitute.For<IRetroRewindBackgroundInstall>();
        download.State.Returns(BackgroundInstallState.Completed);
        var settings = Substitute.For<ISettingsManager>();
        settings.GAME_LOCATION.Returns(new WhWzSetting<string>("GameLocation", "game.rvz"));
        settings.Get(settings.GAME_LOCATION).Returns("game.rvz");
        var crashReports = Substitute.For<ICrashReportCollector>();
        var crashReport = new CrashReport(CrashReportSource.Setup, "onboarding_wiicompiled", "Another error", null, null, []);
        crashReports.CollectOnboardingFailure(OnboardingFailure.WiiCompiled, Arg.Any<OperationError>()).Returns(crashReport);
        var crashDialog = Substitute.For<ICrashReportDialog>();
        var page = new OnboardingPage(
            onboarding,
            download,
            Substitute.For<IManagedDolphinService>(),
            Substitute.For<IFilePickerService>(),
            new MockFileSystem(),
            Substitute.For<IDiscImageService>(),
            Substitute.For<INavigationService>(),
            settings,
            crashReports,
            crashDialog,
            Substitute.For<IApplicationDataLocation>(),
            Substitute.For<IApplicationDataRelocation>(),
            NullLogger<OnboardingPage>.Instance
        );

        using var window = new UiTestWindow { Content = page };
        window.Show();
        page.FindControl<Button>("WiiCompiledTile")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        page.FindControl<ActionButton>("GameContinueButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var error = page.FindControl<TextBlock>("StepErrorText")!;
        Assert.Contains("Flatpak", error.Text);
        var link = page.FindControl<ActionButton>("SteamOsFlathubLink")!;
        Assert.True(link.IsVisible);
        Assert.Contains("Flathub", link.Text);
        var report = page.FindControl<ActionButton>("StepReportButton")!;
        Assert.False(report.IsVisible);

        page.FindControl<ActionButton>("StepRetryButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(link.IsVisible);
        Assert.Contains("unmodified Mario Kart Wii", error.Text);
        Assert.False(report.IsVisible);

        page.FindControl<ActionButton>("StepRetryButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("Another error", error.Text);
        Assert.True(report.IsVisible);

        report.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 100 && report.IsLoading; i++)
            await Task.Delay(10);
        crashDialog.Received(1).ShowSetupError(Arg.Is<OperationError>(e => e.Message == "Another error"), crashReport);

        page.FindControl<ActionButton>("ReportProblemButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await crashDialog.Received(1).ShowProblemReportAsync();
    }

    [AvaloniaFact]
    public async Task DataLocation_ComesFirst_AndRetroRewindOnlyDownloadsAfterContinue()
    {
        var onboarding = Substitute.For<IOnboardingService>();
        onboarding.IsWiiCompiledAvailable.Returns(true);
        var download = Substitute.For<IRetroRewindBackgroundInstall>();
        download.State.Returns(BackgroundInstallState.Idle);
        var fileSystem = new MockFileSystem();
        var folder = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "wheelwizard-data");
        fileSystem.Directory.CreateDirectory(folder);
        var location = Substitute.For<IApplicationDataLocation>();
        location.DirectoryPath.Returns(folder);
        var relocation = Substitute.For<IApplicationDataRelocation>();
        var page = new OnboardingPage(
            onboarding,
            download,
            Substitute.For<IManagedDolphinService>(),
            Substitute.For<IFilePickerService>(),
            fileSystem,
            Substitute.For<IDiscImageService>(),
            Substitute.For<INavigationService>(),
            Substitute.For<ISettingsManager>(),
            Substitute.For<ICrashReportCollector>(),
            Substitute.For<ICrashReportDialog>(),
            location,
            relocation,
            NullLogger<OnboardingPage>.Instance
        );

        using var window = new UiTestWindow { Content = page };
        window.Show();
        Assert.True(page.FindControl<StackPanel>("DataLocationPanel")!.IsVisible);
        Assert.Equal(folder, page.FindControl<SelectableTextBlock>("DataFolderText")!.Text);
        Assert.False(page.FindControl<ActionButton>("BackButton")!.IsVisible);
        await download.DidNotReceive().StartAsync();

        page.FindControl<ActionButton>("DataLocationChangeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await relocation.Received(1).ChangeAsync(Arg.Any<Action<bool>>());
        await download.DidNotReceive().StartAsync();

        page.FindControl<ActionButton>("DataLocationContinueButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await download.Received(1).StartAsync();
        Assert.False(page.FindControl<StackPanel>("DataLocationPanel")!.IsVisible);
        Assert.True(page.FindControl<StackPanel>("ChoicePanel")!.IsVisible);
        Assert.False(page.FindControl<ActionButton>("BackButton")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task FreshInstall_OpensOnboarding_WithTheRestOfTheAppOutOfReach()
    {
        var fileSystem = new MockFileSystem();
        var directory = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "wheelwizard-ui-onboarding");
        fileSystem.Directory.CreateDirectory(directory);
        var location = Substitute.For<IApplicationDataLocation>();
        location.DirectoryPath.Returns(directory);
        var registrations = new ServiceCollection();
        registrations.AddWheelWizardServices(location);
        registrations.AddSingleton<IFileSystem>(fileSystem);
        registrations.AddTransient(typeof(IApiCaller<>), typeof(ApplicationCompositionTests.OfflineApiCaller<>));
        var mods = Substitute.For<IModManager>();
        mods.ReloadAsync().Returns(Task.FromResult(OperationResult.Ok()));
        registrations.AddSingleton(mods);
        var download = Substitute.For<IRetroRewindBackgroundInstall>();
        download.State.Returns(BackgroundInstallState.Running);
        download.IsRunning.Returns(true);
        download.Percent.Returns(42);
        download.StartAsync().Returns(new TaskCompletionSource<OperationResult>().Task);
        registrations.AddSingleton(download);
        using var services = registrations.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
        );
        services.GetRequiredService<ISettingsStartupInitializer>().Initialize();
        var settings = services.GetRequiredService<ISettingsManager>();
        settings.NAND_ROOT_PATH.Set(directory, skipSave: true);
        settings.LOAD_PATH.Set(directory, skipSave: true);
        services.GetRequiredService<MiiControlThemes>().Install(Application.Current!.Resources);
        services.GetRequiredService<WindowAppearance>().Install(Application.Current.Resources);

        var window = services.GetRequiredService<Layout>();
        try
        {
            window.Show();
            window.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            var navigation = services.GetRequiredService<INavigationService>();
            var page = Assert.IsType<OnboardingPage>(navigation.CurrentPage);
            Assert.False(window.FindControl<Grid>("SidebarGrid")!.IsEnabled);
            await download.Received(1).StartAsync();
            var status = page.FindControl<TextBlock>("RetroRewindText")!;
            Assert.Contains("42%", status.Text);

            download.State.Returns(BackgroundInstallState.Failed);
            download.Error.Returns(OperationError.Fail("full", MessageTranslation.Warning_NotEnoughDiskSpace));
            download.Changed += Raise.Event<EventHandler>(download, EventArgs.Empty);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();
            Assert.Equal(Avalonia.Media.TextWrapping.Wrap, status.TextWrapping);
            Assert.False(page.FindControl<ActionButton>("RetroRewindReportButton")!.IsVisible);
            Assert.True(page.FindControl<ActionButton>("RetroRewindRetryButton")!.IsVisible);

            navigation.NavigateTo<HomePage>();
            Assert.IsType<OnboardingPage>(navigation.CurrentPage);
        }
        finally
        {
            services.GetRequiredService<INavigationService>().IsLocked = false;
            window.Close();
        }
    }
}
