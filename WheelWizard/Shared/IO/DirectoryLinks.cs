using System.IO.Abstractions;

namespace WheelWizard.Shared.IO;

public static class DirectoryLinks
{
    // A symlink or junction, on the folder itself or a parent, can make two different paths name the same folder.
    public static string ResolveLinkedFolder(this IFileSystem fileSystem, string folderPath)
    {
        try
        {
            var fullPath = fileSystem.Path.GetFullPath(folderPath);
            var resolved = fileSystem.Path.GetPathRoot(fullPath) ?? "";
            char[] separators = [fileSystem.Path.DirectorySeparatorChar, fileSystem.Path.AltDirectorySeparatorChar];
            foreach (var part in fullPath[resolved.Length..].Split(separators, StringSplitOptions.RemoveEmptyEntries))
            {
                resolved = fileSystem.Path.Combine(resolved, part);
                try
                {
                    if (fileSystem.DirectoryInfo.New(resolved).ResolveLinkTarget(returnFinalTarget: true) is { } target)
                        resolved = target.FullName;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A folder that does not exist yet is not a link; keep the resolved parent.
                }
            }

            return resolved;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return folderPath;
        }
    }

    public static bool IsSymlink(this IFileSystem fileSystem, string path)
    {
        var file = fileSystem.FileInfo.New(path);
        return file.LinkTarget != null;
    }

    public static void EnsureRelativeSymlink(
        this IFileSystem fileSystem,
        string symlinkPath,
        string targetDirectoryPath,
        bool createTarget = false
    )
    {
        symlinkPath = fileSystem.Path.NormalizePath(symlinkPath);
        targetDirectoryPath = fileSystem.Path.NormalizePath(targetDirectoryPath);
        if (createTarget)
        {
            fileSystem.Directory.CreateDirectory(targetDirectoryPath);
        }

        var symlinkParentDirectoryPath =
            fileSystem.Path.GetDirectoryName(symlinkPath)
            ?? throw new ArgumentException($"Symlink must have a valid parent directory: '{symlinkPath}'");

        fileSystem.Directory.CreateDirectory(symlinkParentDirectoryPath);

        var relativeTargetDirectoryPath = fileSystem.Path.GetRelativePath(symlinkParentDirectoryPath, targetDirectoryPath);

        if (fileSystem.IsSymlink(symlinkPath))
        {
            fileSystem.File.Delete(symlinkPath);
        }
        else if (fileSystem.File.Exists(symlinkPath))
        {
            throw new IOException($"Should have created a symlink at '{symlinkPath}', but a file already existed at this path!");
        }
        else if (fileSystem.Directory.Exists(symlinkPath))
        {
            throw new IOException($"Should have created a symlink at '{symlinkPath}', but a directory already existed at this path!");
        }

        fileSystem.Directory.CreateSymbolicLink(symlinkPath, relativeTargetDirectoryPath);
    }
}
