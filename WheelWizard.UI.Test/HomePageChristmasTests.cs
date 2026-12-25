using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using NSubstitute;
using Testably.Abstractions;
using WheelWizard.CustomDistributions;
using WheelWizard.Launching;
using WheelWizard.RewindWrapped;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared.Calendar;
using WheelWizard.Views.Shell.Controls;
using WheelWizard.Views.Shell.Navigation;
using WheelWizard.Views.Shell.ViewModels;
using WheelWizard.Views.Shell.Views;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.UI.Test;

public class HomePageChristmasTests
{
    [AvaloniaTheory]
    [InlineData(true, "#C70E2F", "#1F7A3D", "#EDEDF1")]
    [InlineData(false, "#01CBA5", "#00A488", "#8EFFE2")]
    public void HomePage_IsOnlyDecoratedAtChristmas(bool christmas, string first, string second, string third)
    {
        var calendar = Substitute.For<ISeasonalCalendar>();
        calendar.IsChristmas.Returns(christmas);
        var settings = Substitute.For<ISettingsManager>();
        settings.IsRecompModeActive().Returns(true);
        var animations = new WhWzSetting<bool>("EnableAnimations", true);
        settings.ENABLE_ANIMATIONS.Returns(animations);
        settings.Get<bool>(animations).Returns(true);
        var model = new HomeViewModel(
            Substitute.For<ILauncherProvider>(),
            Substitute.For<IDolphinLaunchService>(),
            settings,
            Substitute.For<IHomePresentation>(),
            calendar,
            new RealRandomSystem(),
            TimeProvider.System,
            Substitute.For<IRetroRewindBackgroundInstall>()
        );
        var page = new HomePage(
            model,
            new RealRandomSystem(),
            Substitute.For<IRewindRecapService>(),
            Substitute.For<IGameLicenseSingletonService>(),
            settings,
            Substitute.For<INavigationService>(),
            calendar
        );
        var window = new Window { Content = page };
        window.Show();

        Color TrailColor(string name) => ((ISolidColorBrush)page.FindControl<WheelTrail>(name)!.Background!).Color;

        Assert.Equal(Color.Parse(first), TrailColor("HomeTrail1"));
        Assert.Equal(Color.Parse(second), TrailColor("HomeTrail2"));
        Assert.Equal(Color.Parse(third), TrailColor("HomeTrail3"));
        Assert.Equal(christmas, page.FindControl<Snowfall>("Snow")!.IsVisible);
        window.Close();
    }
}
