using System.IO.Abstractions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Recomp;
using WheelWizard.Settings;

namespace WheelWizard.WiiManagement.MiiManagement;

public class MiiRepositoryServiceService(
    IFileSystem fileSystem,
    ISettingsManager settings,
    IRecompPaths recompPaths,
    IDolphinPaths dolphinPaths,
    IRecompDolphinDataService? recompDolphinData = null
) : MiiDatabaseRepository
{
    protected override IMiiDatabaseFile OpenDatabase()
    {
        var nand = GameNandLocator.Resolve(settings, recompPaths, dolphinPaths, recompDolphinData);
        return new FileMiiDatabase(fileSystem, fileSystem.Path.GetMiiDbFilePath(nand.FolderPath));
    }
}
