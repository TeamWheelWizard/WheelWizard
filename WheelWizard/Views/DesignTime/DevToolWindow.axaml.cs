using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.Caching.Memory;
using WheelWizard.Launching;
using WheelWizard.Mods.Views;
using WheelWizard.RrRooms;
using WheelWizard.Shared;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Shared.Polling;
using WheelWizard.Views.Components;
using WheelWizard.Views.DesignTime;
using WheelWizard.Views.DesignTime.Diagnostics;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Dialogs.Base;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Navigation;
using WheelWizard.WheelWizardData;

namespace WheelWizard.Views.DesignTime;

public partial class DevToolWindow : ModalContent, IPollingListener
{
    private IMemoryCache Cache { get; }

    private IDolphinLaunchService DolphinLaunchService { get; }

    private LiveRoomsService LiveRooms { get; }

    private DevelopmentRefreshService DevelopmentRefresh { get; }
    private INavigationService Navigation { get; }

    private IModalFactory Popups { get; }

    public DevToolWindow(
        IMemoryCache cache,
        IDolphinLaunchService dolphinLaunchService,
        LiveRoomsService liveRooms,
        DevelopmentRefreshService developmentRefresh,
        INavigationService navigation,
        IModalFactory popups
    )
        : base("Dev Tool")
    {
        Cache = cache;
        DolphinLaunchService = dolphinLaunchService;
        LiveRooms = liveRooms;
        DevelopmentRefresh = developmentRefresh;
        Navigation = navigation;
        Popups = popups;
        InitializeComponent();
        IsDismissible = true;
        DevelopmentRefresh.Subscribe(this);
        LoadSettings();
    }

    protected override void BeforeClose()
    {
        DevelopmentRefresh.Unsubscribe(this);
        base.BeforeClose();
    }

    public void OnUpdate(ObservablePollingService sender)
    {
        RrRefreshTimeLeft.Text = LiveRooms.TimeUntilNextTick.Seconds.ToString();
        MiiImagesCashed.Text = ((MemoryCache)Cache).Count.ToString();
    }

    private void LoadSettings()
    {
        WhWzTopMost.IsChecked = ViewUtils.GetLayout().Topmost;
        SuccessStatusIconOverride.IsChecked = ViewUtils.GetLayout().DevSuccessStatusIconOverride;
    }

    private void WhWzTopMost_OnClick(object sender, RoutedEventArgs e) => ViewUtils.GetLayout().Topmost = WhWzTopMost.IsChecked == true;

    private void SuccessStatusIconOverride_OnClick(object sender, RoutedEventArgs e) =>
        ViewUtils.GetLayout().SetDevSuccessStatusIconOverride(SuccessStatusIconOverride.IsChecked == true);

    private void ShowMiiAnimator_OnClick(object sender, RoutedEventArgs e) => Popups.Create<MiiAnimatorDevWindow>().Show();

    private void ClearCache_OnClick(object sender, RoutedEventArgs e) => ((MemoryCache)Cache).Clear();

    private void KitchenSink_OnClick(object sender, RoutedEventArgs e)
    {
        Close();
        Navigation.NavigateTo<KitchenSinkPage>();
    }

    private void HideDevelopmentFeatures_OnClick(object sender, RoutedEventArgs e)
    {
        DevelopmentMode.Hide();
        ViewUtils.GetLayout().HideDevelopmentFeatures();
        Close();
    }

    private async void MiiChannel_OnClick(object? sender, RoutedEventArgs e) =>
        await DolphinLaunchService.LaunchDolphin(" -b -n 0001000248414341");

    #region Popup Tests

    private async void TestProgressPopup_OnClick(object sender, RoutedEventArgs e)
    {
        ProgressPopupTest.IsEnabled = false;
        var progressWindow = new ProgressWindow("test progress !!");
        progressWindow.SetGoal("Setting a goal!");
        progressWindow.Show();

        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.Invoke(() =>
            {
                progressWindow.UpdateProgress(i * 20);
                progressWindow.SetExtraText($"This is information for iteration {i}");
                if (i == 3)
                    progressWindow.SetGoal($"Changed the Goal");
            });
            await Task.Delay(1000);
        }

        Dispatcher.UIThread.Invoke(() =>
        {
            progressWindow.Close();
            ProgressPopupTest.IsEnabled = true;
        });
    }

    /// <summary>Every loading popup Mii scene in turn, each with a slowly filling bar. Cancel stops.</summary>
    private async void TestLoadingMiis_OnClick(object sender, RoutedEventArgs e)
    {
        LoadingMiisTest.IsEnabled = false;
        var names = ProgressWindow.LoadingSceneNames;
        for (var scene = 0; scene < names.Count; scene++)
        {
            using var cancel = new CancellationTokenSource();
            var progressWindow = new ProgressWindow($"Loading Mii {scene + 1}/{names.Count}")
                .WithLoadingScene(scene)
                .SetExtraText(names[scene])
                .SetCancellationTokenSource(cancel);
            progressWindow.Show();
            for (var step = 0; step <= 120 && !cancel.IsCancellationRequested; step++)
            {
                progressWindow.UpdateProgress(step * 100 / 120);
                await Task.Delay(100);
            }

            progressWindow.Close();
            if (cancel.IsCancellationRequested)
                break;
        }

        LoadingMiisTest.IsEnabled = true;
    }

    private void TestMessagePopups_OnClick(object sender, RoutedEventArgs e)
    {
        new MessageBoxWindow()
            // .SetMessageType(MessageBoxWindow.MessageType.Message) // Default, so you dont have to type this
            .SetTitleText("Saved Successfully!")
            .SetTag("Tag")
            .SetInfoText("The name you entered has successfully saved in the system")
            .Show();

        new MessageBoxWindow()
            .SetMessageType(MessageBoxWindow.MessageType.Warning)
            .SetTitleText("Invalid license.")
            .SetInfoText(
                "This license has no Mii data or is incomplete.\n" + "Please use the Mii Channel to create a Mii first. \n \n \n more text"
            )
            .Show();

        MessageTranslationHelper.ShowMessage(MessageTranslation.Error_StanderdError);
    }

    private async void YesNoPopup_OnClick(object sender, RoutedEventArgs e)
    {
        var yesNoWindow = await new YesNoWindow()
            .SetExtraText("text for some extra information")
            .SetMainText("Do you click yes or no")
            .AwaitAnswer();

        YesNoPopupButton.Tone = yesNoWindow ? ActionButtonTone.Brand : ActionButtonTone.Danger;
    }

    private async void OptionsPopup_OnClick(object sender, RoutedEventArgs e)
    {
        // You can do things in the action with the options.
        // However, you can also read the button click based on the title
        var optionsWindow = await new OptionsWindow()
            .AddOption("PersonMale", "Boy!", () => Console.WriteLine("Option Boy!"))
            .AddOption("PersonFemale", "Girl!", () => Console.WriteLine("Option Girl!"))
            .AddOption("Banana", "Not an Option", () => { }, false)
            .AwaitAnswer();

        OptionsPopupButton.Tone = optionsWindow != null ? ActionButtonTone.Primary : ActionButtonTone.Danger;
        OptionsPopupButton.Text = optionsWindow ?? "Clicked away";
    }

    #endregion
}
