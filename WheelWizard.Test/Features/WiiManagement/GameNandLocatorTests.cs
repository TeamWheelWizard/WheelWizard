using WheelWizard.Dolphin.Paths;
using WheelWizard.Recomp;
using WheelWizard.Settings;
using WheelWizard.WiiManagement;

namespace WheelWizard.Test.Features.WiiManagement;

public class GameNandLocatorTests
{
    [Fact]
    public void DolphinMode_UsesDolphinsNand()
    {
        var (locator, _) = Create(recompMode: false, linkedNand: "/copy", sharing: false);

        Assert.Equal(new GameNand("/dolphin/Wii", GameNandKind.Dolphin), locator.Current);
    }

    [Theory]
    [InlineData("/dolphin/Wii", true, GameNandKind.WiiCompiledShared)]
    [InlineData("/copy", false, GameNandKind.WiiCompiledCopy)]
    [InlineData(null, false, GameNandKind.WiiCompiledPrivate)]
    [InlineData(null, true, GameNandKind.WiiCompiledPrivate)]
    public void WiiCompiledMode_UsesTheNandHandedToWiiCompiled(string? linkedNand, bool sharing, GameNandKind expected)
    {
        var (locator, _) = Create(recompMode: true, linkedNand, sharing);

        Assert.Equal(expected, locator.Current.Kind);
        Assert.Equal(linkedNand ?? "/recomp/nand", locator.Current.FolderPath);
    }

    [Fact]
    public void WiiCompiledMode_WithoutDolphinData_UsesThePrivateNand()
    {
        var settings = Substitute.For<ISettingsManager>();
        settings.IsRecompModeActive().Returns(true);
        var recompPaths = Substitute.For<IRecompPaths>();
        recompPaths.PrivateNandFolderPath.Returns("/recomp/nand");

        var locator = new GameNandLocator(settings, recompPaths, Substitute.For<IDolphinPaths>());

        Assert.Equal(new GameNand("/recomp/nand", GameNandKind.WiiCompiledPrivate), locator.Current);
    }

    private static (GameNandLocator Locator, ISettingsManager Settings) Create(bool recompMode, string? linkedNand, bool sharing)
    {
        var settings = Substitute.For<ISettingsManager>();
        settings.IsRecompModeActive().Returns(recompMode);
        var recompPaths = Substitute.For<IRecompPaths>();
        recompPaths.PrivateNandFolderPath.Returns("/recomp/nand");
        var dolphinPaths = Substitute.For<IDolphinPaths>();
        dolphinPaths.WiiFolderPath.Returns("/dolphin/Wii");
        var dolphinData = Substitute.For<IRecompDolphinDataService>();
        dolphinData.NandFolderPath.Returns(linkedNand);
        dolphinData.IsSharingEnabled.Returns(sharing);
        return (new GameNandLocator(settings, recompPaths, dolphinPaths, dolphinData), settings);
    }
}
