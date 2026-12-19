using System.IO.Abstractions;

namespace WheelWizard.Shared.IO;

public static class DirectoryLinks
{
    // A symlink or junction, on the folder itself or a parent, can make two different paths name the same folder.
    public static string ResolveLinkedFolder(this IFileSystem fileSystem, string folderPath)
    {
        var remainingLinks = 40;
        char[] separators = [fileSystem.Path.DirectorySeparatorChar, fileSystem.Path.AltDirectorySeparatorChar];
        return Resolve(fileSystem.Path.GetFullPath(folderPath));

        string Resolve(string fullPath)
        {
            var resolved = fileSystem.Path.GetPathRoot(fullPath) ?? "";
            foreach (var part in fullPath[resolved.Length..].Split(separators, StringSplitOptions.RemoveEmptyEntries))
            {
                resolved = fileSystem.Path.Combine(resolved, part);
                IFileSystemInfo? target;
                try
                {
                    target = fileSystem.DirectoryInfo.New(resolved).ResolveLinkTarget(returnFinalTarget: false);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A new folder can be missing while its parent is already a link.
                    continue;
                }

                if (target is null)
                    continue;
                if (--remainingLinks < 0)
                    throw new IOException("Too many links in the folder path.");

                // The target itself can pass through a linked parent.
                resolved = Resolve(target.FullName);
            }
            return resolved;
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
