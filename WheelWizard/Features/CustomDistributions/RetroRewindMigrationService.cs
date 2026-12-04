using System.IO.Abstractions;
using Microsoft.Extensions.Logging;
using WheelWizard.Shared.IO;

namespace WheelWizard.CustomDistributions;

public enum RetroRewindMigrationOutcome
{
    /// <summary>There was no legacy install to move.</summary>
    NotNeeded,
    Moved,

    /// <summary>The move failed; the legacy install stays active and the next start tries again.</summary>
    Failed,

    /// <summary>The Dolphin folder that may hold a legacy install cannot be read right now; the next start checks again.</summary>
    Deferred,
}

public interface IRetroRewindMigrationService
{
    /// <summary>
    /// Moves a Retro Rewind install out of Dolphin's Load folder into the managed folder, or records that there
    /// was none once that folder could actually be read, so this only ever happens once. A same-volume move
    /// is a rename; otherwise <paramref name="copyStarted"/> fires once before the (slow) verified copy, which
    /// is staged next to the managed folder and only takes its place when complete.
    /// </summary>
    OperationResult<RetroRewindMigrationOutcome> Migrate(Action? copyStarted = null, IProgress<double>? progress = null);
}

public sealed class RetroRewindMigrationService(
    ICustomDistributionPaths paths,
    IFileSystem fileSystem,
    IDirectoryTransferService transfer,
    TimeProvider time,
    ILogger<RetroRewindMigrationService> logger
) : IRetroRewindMigrationService
{
    private const long FreeSpaceMargin = 64L * 1024 * 1024;

    public OperationResult<RetroRewindMigrationOutcome> Migrate(Action? copyStarted = null, IProgress<double>? progress = null)
    {
        var destination = paths.ManagedRootFolderPath;
        var staging = $"{destination}.migrating";
        // Left behind by a copy that was cut off (the app closed on the splash). The source is only removed once
        // the copy is in place, so this is never the only copy.
        TryDelete(staging);

        // Checked before picking a source: with a configured Load folder unplugged, the fallback Load folder may
        // hold an older install that would otherwise be moved instead of the real one.
        if (!paths.CanRuleOutLegacyRoot)
        {
            logger.LogInformation("The Dolphin folder that may hold Retro Rewind cannot be read; checking again next start");
            return RetroRewindMigrationOutcome.Deferred;
        }

        if (!paths.IsLegacyRootActive)
        {
            MarkChecked();
            return RetroRewindMigrationOutcome.NotNeeded;
        }

        var source = paths.LegacyRootFolderPath!;
        // A Load folder inside the data folder (or the other way round): setting the managed folder aside or deleting
        // the source would take the other one with it. The legacy install simply stays where it is.
        if (fileSystem.Path.IsDescendantPath(source, destination) || fileSystem.Path.IsDescendantPath(destination, source))
        {
            logger.LogWarning(
                "Retro Rewind at {Source} and the managed folder {Destination} contain each other; leaving it in place",
                source,
                destination
            );
            return RetroRewindMigrationOutcome.Failed;
        }

        string? backup = null;
        try
        {
            backup = SetAsideExistingManagedInstall(destination);

            var parent = fileSystem.Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
                fileSystem.Directory.CreateDirectory(parent);

            if (TryRename(source, destination))
            {
                fileSystem.File.WriteAllText(paths.MigratedMarkerFilePath, source);
                logger.LogInformation("Moved Retro Rewind from {Source} to {Destination}", source, destination);
                CarryOverSaves(backup, destination);
                return RetroRewindMigrationOutcome.Moved;
            }

            // Another drive. Only start when it fits, so a full disk is a quick check each start, not a copy thrown away.
            if (!HasRoomFor(source, parent ?? destination))
            {
                logger.LogWarning("Not enough free space to move Retro Rewind from {Source}; checking again next start", source);
                PutBackSetAsideInstall(backup, destination);
                return RetroRewindMigrationOutcome.Deferred;
            }

            // Copy next to the managed root first, so an interrupted copy never becomes the active install.
            copyStarted?.Invoke();
            var result = transfer.MoveContents(source, staging, deleteSource: false, progress);
            // NoOp means the source vanished mid-start (an unplugged drive); an empty copy must never take over.
            if (result.Outcome == DirectoryMoveOutcome.NoOp)
            {
                TryDelete(staging);
                PutBackSetAsideInstall(backup, destination);
                return RetroRewindMigrationOutcome.Deferred;
            }
            if (!result.IsSuccessful)
            {
                TryDelete(staging);
                logger.LogError(result.Exception, "Moving Retro Rewind failed: {Message}", result.ErrorMessage);
                PutBackSetAsideInstall(backup, destination);
                return RetroRewindMigrationOutcome.Failed;
            }

            // The marker goes in before the rename, so the copy is never active while the old one could still win.
            fileSystem.File.WriteAllText(fileSystem.Path.Combine(staging, CustomDistributionPaths.MigratedMarkerFileName), source);
            fileSystem.Directory.Move(staging, destination);
            logger.LogInformation("Moved Retro Rewind from {Source} to {Destination}", source, destination);

            // The copy is complete and verified; the marker keeps a leftover from ever being picked again.
            if (!TryDelete(source))
                logger.LogWarning("Moved Retro Rewind, but the old folder {Source} could not be removed", source);
            CarryOverSaves(backup, destination);
            return RetroRewindMigrationOutcome.Moved;
        }
        catch (Exception exception)
        {
            TryDelete(staging);
            logger.LogError(exception, "Moving Retro Rewind from {Source} failed", source);
            PutBackSetAsideInstall(backup, destination);
            return RetroRewindMigrationOutcome.Failed;
        }
    }

    /// <summary>
    /// Only an install that predates the managed folder may take over; once the first check found nothing to
    /// move, a Retro Rewind left in some Dolphin's Load folder later on is never picked up again.
    /// </summary>
    private void MarkChecked()
    {
        try
        {
            if (fileSystem.File.Exists(paths.MigratedMarkerFilePath))
                return;
            fileSystem.Directory.CreateDirectory(paths.ManagedRootFolderPath);
            fileSystem.File.WriteAllText(paths.MigratedMarkerFilePath, string.Empty);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not mark the Retro Rewind folder as checked");
        }
    }

    /// <summary>
    /// A WiiCompiled-only install may already sit in the managed folder. The legacy install is the one Wheel
    /// Wizard has been using, so it wins; the other one is kept next to it instead of being deleted.
    /// </summary>
    private string? SetAsideExistingManagedInstall(string destination)
    {
        if (!fileSystem.Directory.Exists(destination))
            return null;
        if (!fileSystem.Directory.EnumerateFileSystemEntries(destination).Any())
        {
            fileSystem.Directory.Delete(destination);
            return null;
        }

        var backup = $"{destination}.old-{time.GetLocalNow():yyyyMMdd-HHmmss}";
        fileSystem.Directory.Move(destination, backup);
        logger.LogInformation("Kept the existing managed Retro Rewind as {Backup}", backup);
        return backup;
    }

    /// <summary>A move that did not happen leaves the managed folder as it found it, so the next try sets it aside again.</summary>
    private void PutBackSetAsideInstall(string? backup, string destination)
    {
        if (backup is null)
            return;
        try
        {
            if (!fileSystem.Directory.Exists(destination) && fileSystem.Directory.Exists(backup))
                fileSystem.Directory.Move(backup, destination);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not put the managed Retro Rewind back from {Backup}", backup);
        }
    }

    /// <summary>
    /// Saves that only the set-aside install has (a WiiCompiled-only setup that played there) are copied into the
    /// moved install. A save the moved install already has is never overwritten; the backup keeps both either way.
    /// </summary>
    private void CarryOverSaves(string? backup, string destination)
    {
        if (backup is null)
            return;
        try
        {
            var backupSaves = fileSystem.Path.Combine(backup, "riivolution", "save");
            if (!fileSystem.Directory.Exists(backupSaves))
                return;

            var destinationSaves = fileSystem.Path.Combine(destination, "riivolution", "save");
            foreach (var file in fileSystem.Directory.GetFiles(backupSaves, "*", SearchOption.AllDirectories))
            {
                var target = fileSystem.Path.Combine(destinationSaves, fileSystem.Path.GetRelativePath(backupSaves, file));
                if (fileSystem.File.Exists(target))
                    continue;
                fileSystem.Directory.CreateDirectory(fileSystem.Path.GetDirectoryName(target)!);
                fileSystem.File.Copy(file, target, overwrite: false);
                logger.LogInformation("Carried the save {File} over from {Backup}", file, backup);
            }
        }
        catch (Exception exception)
        {
            // The backup still holds every save; this only spares the user from finding it there.
            logger.LogWarning(exception, "Could not carry saves over from {Backup}", backup);
        }
    }

    private bool HasRoomFor(string source, string destinationFolder)
    {
        try
        {
            var needed = fileSystem.DirectoryInfo.New(source).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
            return fileSystem.DriveContaining(destinationFolder).AvailableFreeSpace >= needed + FreeSpaceMargin;
        }
        catch (Exception exception)
        {
            // Some drives cannot say; the copy itself still stops on a full disk.
            logger.LogWarning(exception, "Could not check the free space for moving Retro Rewind");
            return true;
        }
    }

    private bool TryRename(string source, string destination)
    {
        try
        {
            fileSystem.Directory.Move(source, destination);
            return true;
        }
        catch (IOException)
        {
            // Different volumes (or a busy file); fall back to a verified copy.
            return false;
        }
    }

    private bool TryDelete(string folder)
    {
        try
        {
            if (fileSystem.Directory.Exists(folder))
                fileSystem.Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not remove {Folder}", folder);
            return false;
        }
    }
}
