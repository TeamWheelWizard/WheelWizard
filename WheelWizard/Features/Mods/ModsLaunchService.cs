using System.IO.Abstractions;
using WheelWizard.Models.Mods;
using WheelWizard.Shared.IO;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Mods;

public interface IModsLaunchService
{
    Task<bool> ShouldAskToClearTargetFolderAsync(string targetFolderPath);

    Task<OperationResult> PrepareModsForLaunch(
        string targetFolderPath,
        bool clearTargetFolderWhenNoEnabledMods = false,
        IProgress<ModOperationProgress>? progress = null,
        Func<OperationResult>? onValidated = null
    );
}

public sealed class ModsLaunchService(IModManager modManager, IFileSystem fileSystem, IModPaths paths) : IModsLaunchService
{
    private string ModsFolderPath => paths.RootFolderPath;

    public async Task<OperationResult> PrepareModsForLaunch(
        string targetFolderPath,
        bool clearTargetFolderWhenNoEnabledMods = false,
        IProgress<ModOperationProgress>? progress = null,
        Func<OperationResult>? onValidated = null
    )
    {
        await modManager.WaitForReloadAsync();
        var mods = modManager.Mods.Where(mod => mod.IsEnabled).Reverse().ToArray();
        var clear = mods.Length == 0 && clearTargetFolderWhenNoEnabledMods && HasPatchesWithoutEnabledMods(targetFolderPath);

        // Build the final file list
        var finalFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // relative path -> source file path
        var blockedFiles = new List<string>();

        foreach (var mod in mods)
        {
            var modFolder = fileSystem.Path.Combine(ModsFolderPath, mod.Title);
            if (!fileSystem.Directory.Exists(modFolder))
                continue;

            var files = fileSystem.FindFilesByExtension(modFolder, "*");
            if (files.IsFailure)
                return files.Error;

            foreach (var file in files.Value)
            {
                if (!ShouldCopyFile(mod, file))
                    continue;

                var relativePath = GetLaunchPatchFileName(mod, file);
                if (IsRawAwardArchive(relativePath))
                {
                    blockedFiles.Add(fileSystem.Path.GetRelativePath(ModsFolderPath, file));
                    continue;
                }

                // Since higher priority mods overwrite lower ones, we can overwrite entries in the dictionary.
                // Modding archives keep separate filenames so Pulsar can resolve conflicts inside the archives.
                finalFiles[relativePath] = file;
            }
        }

        if (blockedFiles.Count > 0)
            return Fail(
                $"Launch blocked by Award.szs in enabled mods: {string.Join(", ", blockedFiles)}",
                MessageTranslation.Warning_AwardArchiveInMod,
                extraReplacements: new { files = string.Join("\n", blockedFiles) }
            );

        if (!clear)
        {
            var manualCheck = CheckManualAwardArchives(targetFolderPath, replaceTopLevelFiles: mods.Length > 0);
            if (manualCheck.IsFailure)
                return manualCheck;
        }

        if (onValidated?.Invoke() is { IsFailure: true } validatedResult)
            return validatedResult;

        if (clear)
            return fileSystem.DeleteDirectoryIfExists(targetFolderPath);
        if (mods.Length == 0)
            return Ok();

        fileSystem.Directory.CreateDirectory(targetFolderPath);

        progress?.Report(new(ModOperationStage.Installing, 0, TotalFiles: finalFiles.Count));
        return await Task.Run(() => CopyFinalFiles(targetFolderPath, finalFiles, progress));
    }

    private static bool IsRawAwardArchive(string name) => name.Equals("Award.szs", StringComparison.OrdinalIgnoreCase);

    private OperationResult CheckManualAwardArchives(string targetFolderPath, bool replaceTopLevelFiles)
    {
        if (!fileSystem.Directory.Exists(targetFolderPath))
            return Ok();

        var files = fileSystem.FindFilesByExtension(targetFolderPath, "*");
        if (files.IsFailure)
            return files.Error;

        var conflicts = new List<string>();
        foreach (var file in files.Value)
        {
            if (!IsRawAwardArchive(fileSystem.Path.GetFileName(file)))
                continue;

            // CopyFinalFiles removes stale files at the root, but leaves subfolders in place.
            var relativePath = fileSystem.Path.GetRelativePath(targetFolderPath, file);
            if (replaceTopLevelFiles && string.IsNullOrEmpty(fileSystem.Path.GetDirectoryName(relativePath)))
                continue;

            conflicts.Add(file);
        }

        if (conflicts.Count == 0)
            return Ok();

        return Fail(
            "Launch blocked by Award.szs in the Patches folder.",
            MessageTranslation.Warning_AwardArchiveInPatches,
            extraReplacements: new { files = string.Join("\n", conflicts) }
        );
    }

    public async Task<bool> ShouldAskToClearTargetFolderAsync(string targetFolderPath)
    {
        await modManager.WaitForReloadAsync();
        return HasPatchesWithoutEnabledMods(targetFolderPath);
    }

    private bool HasPatchesWithoutEnabledMods(string targetFolderPath) =>
        !modManager.Mods.Any(mod => mod.IsEnabled)
        && fileSystem.Directory.Exists(targetFolderPath)
        && fileSystem.Directory.EnumerateFiles(targetFolderPath).Any();

    private OperationResult CopyFinalFiles(
        string targetFolderPath,
        Dictionary<string, string> finalFiles,
        IProgress<ModOperationProgress>? progress
    )
    {
        try
        {
            var totalFiles = finalFiles.Count;
            var processedFiles = 0;
            if (fileSystem.Directory.Exists(targetFolderPath))
            {
                var files = fileSystem.Directory.GetFiles(targetFolderPath, "*.*", SearchOption.TopDirectoryOnly);
                foreach (var file in files)
                {
                    var relativePath = fileSystem.Path.GetFileName(file);
                    if (!finalFiles.ContainsKey(relativePath))
                        fileSystem.File.Delete(file);
                }
            }

            foreach (var kvp in finalFiles)
            {
                var relativePath = kvp.Key;
                var sourceFile = kvp.Value;
                var destinationFile = fileSystem.Path.Combine(targetFolderPath, relativePath);

                processedFiles++;
                progress?.Report(
                    new(ModOperationStage.Installing, (int)(processedFiles / (double)totalFiles * 100), relativePath, totalFiles)
                );

                if (fileSystem.File.Exists(destinationFile))
                {
                    var sourceInfo = fileSystem.FileInfo.New(sourceFile);
                    var destInfo = fileSystem.FileInfo.New(destinationFile);

                    if (sourceInfo.Length == destInfo.Length && sourceInfo.LastWriteTimeUtc == destInfo.LastWriteTimeUtc)
                        continue;
                }

                fileSystem.File.Copy(sourceFile, destinationFile, true);
            }

            return Ok();
        }
        catch (Exception ex)
        {
            return new OperationError { Message = $"Failed to prepare mods for launch: {ex.Message}", Exception = ex };
        }
    }

    private bool ShouldCopyFile(Mod mod, string filePath)
    {
        var modMetadataFile = fileSystem.Path.Combine(ModsFolderPath, mod.Title, $"{mod.Title}.ini");
        if (fileSystem.Path.GetFullPath(filePath).Equals(fileSystem.Path.GetFullPath(modMetadataFile), StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    private string GetLaunchPatchFileName(Mod mod, string filePath)
    {
        var fileName = fileSystem.Path.GetFileName(filePath);
        if (!IsModdingArchiveFile(fileName))
            return fileName;

        return $"{mod.Priority}.{StripExistingPriorityPrefix(fileName)}";
    }

    private bool IsModdingArchiveFile(string fileName)
    {
        if (!fileName.EndsWith(".szs", StringComparison.OrdinalIgnoreCase))
            return false;

        var nameWithoutExtension = fileSystem.Path.GetFileNameWithoutExtension(fileName);
        var tagSeparator = nameWithoutExtension.LastIndexOf('.');
        return tagSeparator > 0 && tagSeparator + 1 < nameWithoutExtension.Length;
    }

    private static string StripExistingPriorityPrefix(string fileName)
    {
        var index = 0;
        while (index < fileName.Length && char.IsDigit(fileName[index]))
            index++;

        return index > 0 && index < fileName.Length && fileName[index] == '.' ? fileName[(index + 1)..] : fileName;
    }
}
