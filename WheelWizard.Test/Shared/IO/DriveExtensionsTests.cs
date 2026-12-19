using Testably.Abstractions.Testing;
using WheelWizard.Shared.IO;

namespace WheelWizard.Test.Shared.IO;

public class DriveExtensionsTests
{
    [Theory]
    [InlineData(@"C:\data\linked")]
    [InlineData(@"C:\data\linked\new\download.part")]
    public void SpaceCheckUsesLinkedDestination(string path)
    {
        var files = new MockFileSystem(options => options.SimulatingOperatingSystem(SimulationMode.Windows));
        files.WithDrive(@"C:\", drive => drive.SetTotalSize(1024));
        files.WithDrive(@"D:\", drive => drive.SetTotalSize(8192));
        files.Directory.CreateDirectory(@"C:\data");
        files.Directory.CreateDirectory(@"D:\storage");
        files.Directory.CreateSymbolicLink(@"C:\data\linked", @"D:\storage");

        Assert.True(files.LacksSpace(@"C:\data", 4096));
        Assert.False(files.LacksSpace(path, 4096));
        Assert.True(files.LacksSpace(path, 16384));
    }
}
