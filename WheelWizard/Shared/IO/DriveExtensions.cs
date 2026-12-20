using System.IO.Abstractions;
using System.Runtime.InteropServices;
using Testably.Abstractions;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Shared.IO;

public static class DriveExtensions
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong available, IntPtr total, IntPtr free);

    public static bool LacksSpace(this IFileSystem files, string path, long? needed)
    {
        if (needed is not > 0)
            return false;
        try
        {
            // Windows can mount a volume in a folder without assigning it a drive letter.
            if (OperatingSystem.IsWindows() && files is RealFileSystem)
                return GetDiskFreeSpaceEx(path, out var available, IntPtr.Zero, IntPtr.Zero) && available < (ulong)needed.Value;

            return files.DriveContaining(path).AvailableFreeSpace < needed.Value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool IsDiskFull(IOException error) =>
        error.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027) || (!OperatingSystem.IsWindows() && error.HResult == 28);

    public static OperationError DiskFull() => OperationError.Fail("Not enough disk space.", MessageTranslation.Warning_NotEnoughDiskSpace);

    /// <summary>
    /// The drive a folder is on. On Linux and macOS every path's root is "/", but /home or /Volumes/X is often its
    /// own disk, so the deepest mount point that contains the folder is the one that counts.
    /// </summary>
    public static IDriveInfo DriveContaining(this IFileSystem fileSystem, string path)
    {
        var fullPath = fileSystem.ResolveLinkedFolder(path);
        var root = fileSystem.Path.GetPathRoot(fullPath)!;
        if (fileSystem.Path.DirectorySeparatorChar == '\\')
            return fileSystem.DriveInfo.New(root);

        var withSlash = fullPath.TrimEnd('/') + "/";
        return fileSystem
                .DriveInfo.GetDrives()
                .Select(drive => (Drive: drive, Mount: drive.RootDirectory.FullName.TrimEnd('/') + "/"))
                .Where(entry => withSlash.StartsWith(entry.Mount, StringComparison.Ordinal))
                .OrderByDescending(entry => entry.Mount.Length)
                .Select(entry => entry.Drive)
                .FirstOrDefault() ?? fileSystem.DriveInfo.New(root);
    }
}
