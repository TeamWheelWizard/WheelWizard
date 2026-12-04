using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.CustomDistributions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Shared.IO;

namespace WheelWizard.Test.Features.CustomDistributions;

public class RetroRewindMigrationServiceTests
{
    private const string Legacy = "/dolphin-user/Load/Riivolution/WheelWizard";
    private const string Managed = "/launcher-data/RetroRewind";

    [Fact]
    public void Migrate_MovesLegacyInstall_WithSavesAndMarksItMoved()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory($"{Legacy}/RetroRewind6");
        fixture.Fs.File.WriteAllText($"{Legacy}/RetroRewind6/version.txt", "6.5.0");
        fixture.Fs.Directory.CreateDirectory($"{Legacy}/riivolution/save/RetroWFC/RMCP");
        fixture.Fs.File.WriteAllText($"{Legacy}/riivolution/save/RetroWFC/RMCP/rksys.dat", "save");
        Assert.True(fixture.Paths.IsLegacyRootActive);

        var result = fixture.Service.Migrate();

        Assert.Equal(RetroRewindMigrationOutcome.Moved, result.Value);
        Assert.Equal("save", fixture.Fs.File.ReadAllText($"{Managed}/riivolution/save/RetroWFC/RMCP/rksys.dat"));
        Assert.True(fixture.Fs.File.Exists(fixture.Paths.MigratedMarkerFilePath));
        Assert.False(fixture.Fs.Directory.Exists(Legacy));
        Assert.Equal(Managed, fixture.Paths.RootFolderPath);
        Assert.False(fixture.Paths.IsLegacyRootActive);
    }

    [Fact]
    public void Migrate_KeepsAnExistingManagedInstall_AsBackup()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory($"{Legacy}/RetroRewind6");
        fixture.Fs.File.WriteAllText($"{Legacy}/RetroRewind6/version.txt", "active");
        fixture.Fs.Directory.CreateDirectory($"{Managed}/RetroRewind6");
        fixture.Fs.File.WriteAllText($"{Managed}/RetroRewind6/version.txt", "older");

        var result = fixture.Service.Migrate();

        Assert.Equal(RetroRewindMigrationOutcome.Moved, result.Value);
        Assert.Equal("active", fixture.Fs.File.ReadAllText($"{Managed}/RetroRewind6/version.txt"));
        var backup = Assert.Single(fixture.Fs.Directory.GetDirectories("/launcher-data", "RetroRewind.old-*"));
        Assert.Equal("older", fixture.Fs.File.ReadAllText(fixture.Fs.Path.Combine(backup, "RetroRewind6", "version.txt")));
    }

    [Fact]
    public void Migrate_IsNotNeeded_WithoutLegacyInstall()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory(Legacy);

        var result = fixture.Service.Migrate();

        Assert.Equal(RetroRewindMigrationOutcome.NotNeeded, result.Value);
        Assert.True(fixture.Fs.File.Exists(fixture.Paths.MigratedMarkerFilePath));

        // An old install that shows up later (another Dolphin picked in settings) never takes over.
        fixture.Fs.Directory.CreateDirectory($"{Legacy}/RetroRewind6");
        Assert.False(fixture.Paths.IsLegacyRootActive);
        Assert.Equal(Managed, fixture.Paths.RootFolderPath);
    }

    [Fact]
    public void Migrate_IsNotNeeded_WithoutAnyDolphinFolder()
    {
        var fixture = new Fixture(userFolder: "", loadFolder: "");

        var result = fixture.Service.Migrate();

        Assert.Equal(RetroRewindMigrationOutcome.NotNeeded, result.Value);
        Assert.True(fixture.Fs.File.Exists(fixture.Paths.MigratedMarkerFilePath));
    }

    [Fact]
    public void Migrate_WaitsForAnUnreachableDolphinFolder_InsteadOfForgettingTheInstallInIt()
    {
        // The Dolphin folder lives on a drive that is not plugged in during this start.
        var fixture = new Fixture();

        var result = fixture.Service.Migrate();

        Assert.Equal(RetroRewindMigrationOutcome.Deferred, result.Value);
        Assert.False(fixture.Fs.File.Exists(fixture.Paths.MigratedMarkerFilePath));

        // The drive is back on the next start, with the install and its saves.
        fixture.Fs.Directory.CreateDirectory($"{Legacy}/riivolution/save/RetroWFC/RMCP");
        fixture.Fs.File.WriteAllText($"{Legacy}/riivolution/save/RetroWFC/RMCP/rksys.dat", "save");
        Assert.True(fixture.Paths.IsLegacyRootActive);

        Assert.Equal(RetroRewindMigrationOutcome.Moved, fixture.Service.Migrate().Value);
        Assert.Equal("save", fixture.Fs.File.ReadAllText($"{Managed}/riivolution/save/RetroWFC/RMCP/rksys.dat"));
    }

    [Fact]
    public void Migrate_WaitsForAMissingCustomLoadFolder_EvenWhenTheUserFolderIsThere()
    {
        var fixture = new Fixture(loadFolder: "/usb/Load");
        fixture.Fs.Directory.CreateDirectory("/dolphin-user/Load");

        Assert.Equal(RetroRewindMigrationOutcome.Deferred, fixture.Service.Migrate().Value);
        Assert.False(fixture.Fs.File.Exists(fixture.Paths.MigratedMarkerFilePath));
    }

    [Fact]
    public void Migrate_WaitsForAMissingCustomLoadFolder_InsteadOfMovingAnOlderInstallFromTheDefaultOne()
    {
        var fixture = new Fixture(loadFolder: "/usb/Load");
        fixture.Fs.Directory.CreateDirectory($"{Legacy}/riivolution/save/RetroWFC/RMCP");
        fixture.Fs.File.WriteAllText($"{Legacy}/riivolution/save/RetroWFC/RMCP/rksys.dat", "older");

        Assert.Equal(RetroRewindMigrationOutcome.Deferred, fixture.Service.Migrate().Value);

        Assert.False(fixture.Fs.File.Exists(fixture.Paths.MigratedMarkerFilePath));
        Assert.Equal("older", fixture.Fs.File.ReadAllText($"{Legacy}/riivolution/save/RetroWFC/RMCP/rksys.dat"));
    }

    [Fact]
    public void Migrate_WaitsWhenTheSourceVanishesBeforeTheCopy_InsteadOfPublishingAnEmptyCopy()
    {
        var fixture = CrossDriveFixture.Create(vanishingSource: true);
        fixture.Fs.Directory.CreateDirectory(@"D:\dolphin-user\Load\Riivolution\WheelWizard\riivolution\save");
        fixture.Fs.File.WriteAllText(@"D:\dolphin-user\Load\Riivolution\WheelWizard\riivolution\save\rksys.dat", "save");

        Assert.Equal(RetroRewindMigrationOutcome.Deferred, fixture.Service.Migrate().Value);

        Assert.False(fixture.Fs.File.Exists(fixture.Paths.MigratedMarkerFilePath));
        Assert.False(fixture.Fs.Directory.Exists(@"C:\launcher-data\RetroRewind"));
        Assert.False(fixture.Fs.Directory.Exists(@"C:\launcher-data\RetroRewind.migrating"));
    }

    [Fact]
    public void Migrate_CopiesAcrossDrives_ThroughAStagingFolder()
    {
        var fixture = CrossDriveFixture.Create();
        fixture.Fs.Directory.CreateDirectory(@"D:\dolphin-user\Load\Riivolution\WheelWizard\riivolution\save");
        fixture.Fs.File.WriteAllText(@"D:\dolphin-user\Load\Riivolution\WheelWizard\riivolution\save\rksys.dat", "save");
        var copyStarted = false;

        var result = fixture.Service.Migrate(() => copyStarted = true);

        Assert.Equal(RetroRewindMigrationOutcome.Moved, result.Value);
        Assert.True(copyStarted);
        Assert.Equal("save", fixture.Fs.File.ReadAllText(@"C:\launcher-data\RetroRewind\riivolution\save\rksys.dat"));
        Assert.True(fixture.Fs.File.Exists(fixture.Paths.MigratedMarkerFilePath));
        Assert.False(fixture.Fs.Directory.Exists(@"C:\launcher-data\RetroRewind.migrating"));
        Assert.False(fixture.Fs.Directory.Exists(@"D:\dolphin-user\Load\Riivolution\WheelWizard"));
    }

    [Fact]
    public void Migrate_DiscardsACopyThatWasCutOff_AndKeepsNoBackupOfIt()
    {
        var fixture = CrossDriveFixture.Create();
        fixture.Fs.Directory.CreateDirectory(@"D:\dolphin-user\Load\Riivolution\WheelWizard\RetroRewind6");
        fixture.Fs.File.WriteAllText(@"D:\dolphin-user\Load\Riivolution\WheelWizard\RetroRewind6\version.txt", "6.5.0");
        // The app was closed halfway through the copy on an earlier start.
        fixture.Fs.Directory.CreateDirectory(@"C:\launcher-data\RetroRewind.migrating\RetroRewind6");
        Assert.Equal(@"D:\dolphin-user\Load\Riivolution\WheelWizard", fixture.Paths.RootFolderPath);

        var result = fixture.Service.Migrate();

        Assert.Equal(RetroRewindMigrationOutcome.Moved, result.Value);
        Assert.Equal("6.5.0", fixture.Fs.File.ReadAllText(@"C:\launcher-data\RetroRewind\RetroRewind6\version.txt"));
        Assert.Equal([@"C:\launcher-data\RetroRewind"], fixture.Fs.Directory.GetDirectories(@"C:\launcher-data"));
    }

    [Fact]
    public void Migrate_CarriesOverASaveOnlyTheSetAsideInstallHas_WithoutOverwritingAny()
    {
        // A WiiCompiled-only setup played in the managed folder; the older Dolphin install has a save for another region only.
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory($"{Legacy}/RetroRewind6");
        fixture.Fs.Directory.CreateDirectory($"{Legacy}/riivolution/save/RetroWFC/RMCE");
        fixture.Fs.File.WriteAllText($"{Legacy}/riivolution/save/RetroWFC/RMCE/rksys.dat", "dolphin-usa");
        fixture.Fs.Directory.CreateDirectory($"{Managed}/riivolution/save/RetroWFC/RMCP");
        fixture.Fs.File.WriteAllText($"{Managed}/riivolution/save/RetroWFC/RMCP/rksys.dat", "wiicompiled-pal");
        fixture.Fs.Directory.CreateDirectory($"{Managed}/riivolution/save/RetroWFC/RMCE");
        fixture.Fs.File.WriteAllText($"{Managed}/riivolution/save/RetroWFC/RMCE/rksys.dat", "wiicompiled-usa");

        Assert.Equal(RetroRewindMigrationOutcome.Moved, fixture.Service.Migrate().Value);

        Assert.Equal("wiicompiled-pal", fixture.Fs.File.ReadAllText($"{Managed}/riivolution/save/RetroWFC/RMCP/rksys.dat"));
        // The active install's own save wins; the other one stays in the backup.
        Assert.Equal("dolphin-usa", fixture.Fs.File.ReadAllText($"{Managed}/riivolution/save/RetroWFC/RMCE/rksys.dat"));
        var backup = Assert.Single(fixture.Fs.Directory.GetDirectories("/launcher-data", "RetroRewind.old-*"));
        Assert.Equal("wiicompiled-usa", fixture.Fs.File.ReadAllText($"{backup}/riivolution/save/RetroWFC/RMCE/rksys.dat"));
        Assert.Equal("wiicompiled-pal", fixture.Fs.File.ReadAllText($"{backup}/riivolution/save/RetroWFC/RMCP/rksys.dat"));
    }

    [Fact]
    public void Migrate_LeavesNestedFolders_Alone()
    {
        // A custom Load folder inside the data folder: setting the managed folder aside would drag the legacy one along.
        const string load = "/launcher-data/RetroRewind/Load";
        var fixture = new Fixture(loadFolder: load);
        fixture.Fs.Directory.CreateDirectory($"{load}/Riivolution/WheelWizard/riivolution/save/RetroWFC/RMCP");
        fixture.Fs.File.WriteAllText($"{load}/Riivolution/WheelWizard/riivolution/save/RetroWFC/RMCP/rksys.dat", "save");

        Assert.Equal(RetroRewindMigrationOutcome.Failed, fixture.Service.Migrate().Value);

        Assert.Equal("save", fixture.Fs.File.ReadAllText($"{load}/Riivolution/WheelWizard/riivolution/save/RetroWFC/RMCP/rksys.dat"));
        Assert.Equal($"{load}/Riivolution/WheelWizard", fixture.Paths.RootFolderPath);
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/launcher-data", "RetroRewind.old-*"));
    }

    [Fact]
    public void Migrate_PutsTheSetAsideInstallBack_WhenTheCopyFails()
    {
        var fixture = CrossDriveFixture.Create();
        fixture.Fs.Directory.CreateDirectory(@"D:\dolphin-user\Load\Riivolution\WheelWizard\riivolution\save");
        fixture.Fs.File.WriteAllText(@"D:\dolphin-user\Load\Riivolution\WheelWizard\riivolution\save\rksys.dat", "dolphin");
        fixture.Fs.Directory.CreateDirectory(@"C:\launcher-data\RetroRewind\riivolution\save");
        fixture.Fs.File.WriteAllText(@"C:\launcher-data\RetroRewind\riivolution\save\rksys.dat", "wiicompiled");
        using (
            fixture.Fs.Intercept.Event(
                _ => throw new IOException("The device is not ready."),
                change =>
                    change.ChangeType == WatcherChangeTypes.Changed
                    && change.FileSystemType == FileSystemTypes.File
                    && change.Path.Contains(".migrating", StringComparison.OrdinalIgnoreCase)
            )
        )
        {
            Assert.Equal(RetroRewindMigrationOutcome.Failed, fixture.Service.Migrate().Value);
        }

        Assert.Equal("dolphin", fixture.Fs.File.ReadAllText(@"D:\dolphin-user\Load\Riivolution\WheelWizard\riivolution\save\rksys.dat"));
        Assert.Equal("wiicompiled", fixture.Fs.File.ReadAllText(@"C:\launcher-data\RetroRewind\riivolution\save\rksys.dat"));
        Assert.Equal([@"C:\launcher-data\RetroRewind"], fixture.Fs.Directory.GetDirectories(@"C:\launcher-data"));

        // The next start moves it after all, and both saves survive.
        Assert.Equal(RetroRewindMigrationOutcome.Moved, fixture.Service.Migrate().Value);
        Assert.Equal("dolphin", fixture.Fs.File.ReadAllText(@"C:\launcher-data\RetroRewind\riivolution\save\rksys.dat"));
        var backup = Assert.Single(fixture.Fs.Directory.GetDirectories(@"C:\launcher-data", "RetroRewind.old-*"));
        Assert.Equal("wiicompiled", fixture.Fs.File.ReadAllText(fixture.Fs.Path.Combine(backup, "riivolution", "save", "rksys.dat")));
    }

    [Fact]
    public void Migrate_IsIdempotent_OnceMoved()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory($"{Legacy}/riivolution/save/RetroWFC/RMCP");
        fixture.Fs.File.WriteAllText($"{Legacy}/riivolution/save/RetroWFC/RMCP/rksys.dat", "save");
        Assert.Equal(RetroRewindMigrationOutcome.Moved, fixture.Service.Migrate().Value);

        // Dolphin recreates its Load folder content later; nothing moves again and the managed save stays as it was.
        fixture.Fs.Directory.CreateDirectory($"{Legacy}/riivolution/save/RetroWFC/RMCP");
        fixture.Fs.File.WriteAllText($"{Legacy}/riivolution/save/RetroWFC/RMCP/rksys.dat", "stale");

        Assert.Equal(RetroRewindMigrationOutcome.NotNeeded, fixture.Service.Migrate().Value);
        Assert.Equal(RetroRewindMigrationOutcome.NotNeeded, fixture.Service.Migrate().Value);
        Assert.Equal("save", fixture.Fs.File.ReadAllText($"{Managed}/riivolution/save/RetroWFC/RMCP/rksys.dat"));
        Assert.Equal("stale", fixture.Fs.File.ReadAllText($"{Legacy}/riivolution/save/RetroWFC/RMCP/rksys.dat"));
        Assert.Empty(fixture.Fs.Directory.GetDirectories("/launcher-data", "RetroRewind.old-*"));
    }

    private sealed class Fixture
    {
        public MockFileSystem Fs { get; } = new(options => options.SimulatingOperatingSystem(SimulationMode.Linux));
        public CustomDistributionPaths Paths { get; }
        public RetroRewindMigrationService Service { get; }

        public Fixture(string userFolder = "/dolphin-user", string loadFolder = "")
        {
            var location = Substitute.For<IApplicationDataLocation>();
            location.DirectoryPath.Returns("/launcher-data");
            var dolphin = Substitute.For<IDolphinPaths>();
            dolphin.UserFolderPath.Returns(userFolder);
            dolphin.ConfiguredLoadFolderPath.Returns(loadFolder);
            dolphin.HasCustomLoadFolder.Returns(_ => loadFolder != "" && Fs.Directory.Exists(loadFolder));
            dolphin.LoadFolderPath.Returns(_ => loadFolder != "" && Fs.Directory.Exists(loadFolder) ? loadFolder : $"{userFolder}/Load");
            Paths = new CustomDistributionPaths(location, dolphin, Fs);
            Service = new RetroRewindMigrationService(
                Paths,
                Fs,
                new DirectoryTransferService(Fs),
                System.TimeProvider.System,
                NullLogger<RetroRewindMigrationService>.Instance
            );
        }
    }

    private sealed record CrossDriveFixture(MockFileSystem Fs, CustomDistributionPaths Paths, RetroRewindMigrationService Service)
    {
        public static CrossDriveFixture Create(bool vanishingSource = false)
        {
            var fs = new MockFileSystem(options => options.SimulatingOperatingSystem(SimulationMode.Windows)).WithDrive("D:");
            // Windows cannot rename a folder onto another drive.
            fs.Intercept.Event(
                _ => throw new IOException("Source and destination path must have identical roots."),
                change =>
                    change.ChangeType == WatcherChangeTypes.Renamed
                    && change.FileSystemType == FileSystemTypes.Directory
                    && change.OldPath?.StartsWith(@"D:\", StringComparison.OrdinalIgnoreCase) == true
            );
            var location = Substitute.For<IApplicationDataLocation>();
            location.DirectoryPath.Returns(@"C:\launcher-data");
            var dolphin = Substitute.For<IDolphinPaths>();
            dolphin.UserFolderPath.Returns(@"D:\dolphin-user");
            dolphin.ConfiguredLoadFolderPath.Returns("");
            dolphin.LoadFolderPath.Returns(@"D:\dolphin-user\Load");
            var paths = new CustomDistributionPaths(location, dolphin, fs);
            var service = new RetroRewindMigrationService(
                paths,
                fs,
                vanishingSource ? new VanishingSourceTransfer() : new DirectoryTransferService(fs),
                System.TimeProvider.System,
                NullLogger<RetroRewindMigrationService>.Instance
            );
            return new(fs, paths, service);
        }
    }

    // The drive is unplugged between finding the install and copying it.
    private sealed class VanishingSourceTransfer : IDirectoryTransferService
    {
        public DirectoryMoveContentsResult MoveContents(
            string sourcePath,
            string destinationPath,
            bool deleteSource,
            IProgress<double>? progress = null
        ) => new(DirectoryMoveOutcome.NoOp, sourcePath, destinationPath, false, false, deleteSource, true);
    }
}
