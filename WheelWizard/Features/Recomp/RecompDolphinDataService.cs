using System.IO.Abstractions;
using Microsoft.Extensions.Logging;
using WheelWizard.CustomDistributions;
using WheelWizard.Dolphin.Discovery;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared.IO;

namespace WheelWizard.Recomp;

public sealed record NandRepair(string Folder, bool Shared, bool CanRegenerate);

public interface IRecompDolphinDataService
{
    bool IsSharingEnabled { get; }

    /// <summary>Whether private mode uses a copy originally imported from Dolphin.</summary>
    bool CopyEnabled { get; }

    string? LinkedUserFolderPath { get; }

    /// <summary>The NAND directory handed to the recomp, honoring both the sharing and the copy choice.</summary>
    string? NandFolderPath { get; }

    string? SourceNandFolderPath { get; }

    /// <summary>
    /// Whether the user already decided where WiiCompiled's Wii data comes from, or WiiCompiled was set up here before
    /// (its Config.toml, own NAND or Wheel Wizard's copy still exist). A missing or outdated setup host must not bring
    /// the first-install question back: answering it again could point WiiCompiled at other data, so saves look gone.
    /// </summary>
    bool HasNandChoice { get; }

    string? FindCandidateUserFolder();
    OperationResult Link(string userFolderPath);
    void SetSharingEnabled(bool enabled);
    void SetCopyEnabled(bool enabled);

    /// <summary>After an uninstall that removed WiiCompiled's data, the next install asks again.</summary>
    void ForgetNandChoice();

    /// <summary>
    /// Copies Dolphin's NAND into Wheel Wizard's WiiCompiled copy. An existing copy holds WiiCompiled's own saves, so it
    /// is never deleted: it is kept next to the new one as a timestamped backup, and put back if the copy fails.
    /// </summary>
    OperationResult CopyNandForRecomp();

    /// <summary>
    /// Writes the NAND and Retro Rewind folders Wheel Wizard resolves today into the recomp's Config.toml.
    /// Both move (sharing toggles, a relocated data folder, the Retro Rewind migration), and the runtime only
    /// knows what this file says, so this runs before every launch as well as after each of those changes.
    /// A value someone edited by hand is kept until Wheel Wizard's own answer changes (see the remarks there).
    /// </summary>
    OperationResult ApplyPathsToRecompConfig();

    /// <summary>Apply a confirmed settings change even if the same NAND mode was already selected.</summary>
    OperationResult ApplySelectedNand();
    OperationResult SwitchToPrivateNand();
    NandRepair? CheckNandForRepair();
    OperationResult RepairNand(NandRepair repair, string? backupPath);
}

public sealed class RecompDolphinDataService(
    ISettingsManager settings,
    IRecompSettingManager recompSettings,
    IFileSystem fileSystem,
    IDolphinDiscoveryService dolphinDiscovery,
    IRecompPaths paths,
    ICustomDistributionPaths distributionPaths,
    TimeProvider time,
    ILogger<RecompDolphinDataService> logger
) : IRecompDolphinDataService
{
    public bool IsSharingEnabled => settings.Get<bool>(settings.RECOMP_USE_DOLPHIN_DATA);

    public bool CopyEnabled => settings.Get<bool>(settings.RECOMP_COPY_DOLPHIN_NAND);

    public bool HasNandChoice => settings.Get<bool>(settings.RECOMP_NAND_CHOICE_MADE) || HasRecompData();

    // Setups from before the choice was remembered: their data shows that WiiCompiled ran here with some choice.
    private bool HasRecompData()
    {
        try
        {
            return fileSystem.File.Exists(paths.ConfigFilePath)
                || fileSystem.Directory.Exists(paths.PrivateNandFolderPath)
                || fileSystem.Directory.Exists(paths.NandCopyFolderPath);
        }
        catch
        {
            return false;
        }
    }

    public string? LinkedUserFolderPath => ValidateUserFolder(settings.Get<string>(settings.USER_FOLDER_PATH));

    public string? NandFolderPath
    {
        get
        {
            // Sharing always means Dolphin's live NAND, even when a private clone is kept for the
            // next time sharing is disabled.
            if (IsSharingEnabled)
                return SourceNandFolderPath;

            // A missing copy never falls back to the Dolphin NAND: the user chose the copy exactly
            // so that Dolphin's own data is left alone, and a private NAND is the safe default.
            if (CopyEnabled)
                return ValidateNandFolder(paths.NandCopyFolderPath);

            return null;
        }
    }

    public string? SourceNandFolderPath
    {
        get
        {
            // Dolphin can redirect its NAND away from <UserFolder>\Wii. Wheel Wizard already reads
            // that effective value from Dolphin.ini, so hand the same directory to WiiCompiled.
            // Falling back to the user folder covers Dolphin's default and portable layouts.
            var configuredNand = ValidateNandFolder(settings.Get<string>(settings.NAND_ROOT_PATH));
            if (configuredNand is not null)
                return configuredNand;

            var userFolder = LinkedUserFolderPath ?? FindCandidateUserFolder();
            return userFolder is null ? null : fileSystem.Path.Combine(userFolder, "Wii");
        }
    }

    public string? FindCandidateUserFolder() =>
        ValidateUserFolder(
            dolphinDiscovery.FindUserDirectory(
                settings.Get<string>(settings.DOLPHIN_LOCATION),
                settings.Get<string>(settings.USER_FOLDER_PATH)
            )
        );

    public OperationResult Link(string userFolderPath)
    {
        var validated = ValidateUserFolder(userFolderPath);
        if (validated is null)
            return Fail("The selected Dolphin folder does not contain a Wii data folder.");

        if (!settings.Set(settings.USER_FOLDER_PATH, validated))
            return Fail("Wheel Wizard could not save the Dolphin user folder.");

        SetSharingEnabled(true);
        return Ok();
    }

    public void SetSharingEnabled(bool enabled)
    {
        settings.Set(settings.RECOMP_USE_DOLPHIN_DATA, enabled);
        settings.Set(settings.RECOMP_NAND_CHOICE_MADE, true);
    }

    public void SetCopyEnabled(bool enabled)
    {
        settings.Set(settings.RECOMP_COPY_DOLPHIN_NAND, enabled);
        settings.Set(settings.RECOMP_NAND_CHOICE_MADE, true);
    }

    public void ForgetNandChoice() => settings.Set(settings.RECOMP_NAND_CHOICE_MADE, false);

    public NandRepair? CheckNandForRepair()
    {
        try
        {
            if (NandFolderPath is not { } root || !SamePath(settings.Get(settings.RECOMP_NAND_ROOT), root))
                return null;

            var path = NandSettings.FilePath(fileSystem, root);
            if (!fileSystem.File.Exists(path) || NandSettings.Read(fileSystem, path) is not { } bytes)
                return null;

            return NandSettings.CanRegenerate(bytes) is { } regenerate ? new(root, IsSharingEnabled, regenerate) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // leave unreadable files to the runtime's existing diagnostics.
            return null;
        }
    }

    public OperationResult RepairNand(NandRepair repair, string? backupPath)
    {
        try
        {
            recompSettings.ReloadSettings(paths.ConfigFilePath);
            if (!fileSystem.File.Exists(paths.ConfigFilePath) || CheckNandForRepair() != repair)
                return Fail("The selected Wii data changed. Try launching again.");

            byte[]? replacement = null;
            if (backupPath is not null)
            {
                replacement = NandSettings.Read(fileSystem, backupPath);
                if (replacement is null || !NandSettings.IsValidBackup(replacement))
                    return Fail("This backup does not contain valid Wii settings. Select setting.txt from this console's backup.");
            }
            else if (!repair.CanRegenerate)
                return Fail("Restore this console's settings from a backup.");

            if (!repair.Shared)
            {
                var copy = paths.NandCopyFolderPath;
                if (
                    SourceNandFolderPath is { } source
                    && (Overlaps(source, copy) || HasUnsafeLinks(source, NandSettings.FilePath(fileSystem, copy)))
                )
                    return Fail("Dolphin also uses the settings in this copy. Repair stopped to protect both folders.");

                RepairCopy(copy, repair, replacement);
                return Ok();
            }

            var result = CopyNandForRecomp(repair.Folder, repair, replacement);
            if (result.IsFailure)
                return result;

            var applied = ApplySelectedNand();
            if (applied.IsFailure || !fileSystem.File.Exists(paths.ConfigFilePath))
            {
                var reason = applied.IsFailure ? applied.Error.Message : "Config.toml is missing.";
                return Fail($"The repaired private copy is selected, but configuration failed. {reason} Try launching again.");
            }
            return Ok();
        }
        catch (Exception exception)
        {
            return Fail($"Could not repair the Wii settings: {exception.Message}");
        }
    }

    private bool HasUnsafeLinks(string folder, string? protectedPath)
    {
        var pending = new Stack<string>();
        var visited = new HashSet<string>(
            fileSystem.Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
        );
        pending.Push(fileSystem.ResolveLinkedFolder(folder));
        while (pending.TryPop(out var current))
        {
            if (!visited.Add(current))
                continue;

            foreach (var entry in fileSystem.DirectoryInfo.New(current).EnumerateFileSystemInfos())
            {
                if (entry.LinkTarget is null)
                {
                    if (entry is IDirectoryInfo)
                        pending.Push(entry.FullName);
                    continue;
                }

                if (
                    protectedPath is null
                    || entry.ResolveLinkTarget(returnFinalTarget: true) is not { } target
                    || Overlaps(target.FullName, protectedPath)
                )
                    return true;

                if (fileSystem.Directory.Exists(target.FullName))
                    pending.Push(fileSystem.ResolveLinkedFolder(target.FullName));
            }
        }
        return false;
    }

    private void RepairCopy(string root, NandRepair repair, byte[]? replacement)
    {
        var path = NandSettings.FilePath(fileSystem, root);
        var parent = fileSystem.Path.GetDirectoryName(path)!;
        var resolvedRoot = fileSystem.ResolveLinkedFolder(root);
        var expectedParent = fileSystem.Path.GetDirectoryName(NandSettings.FilePath(fileSystem, resolvedRoot))!;
        if (
            fileSystem.DirectoryInfo.New(root).LinkTarget is not null
            || !SamePath(fileSystem.ResolveLinkedFolder(parent), expectedParent)
            || fileSystem.IsSymlink(path)
        )
            throw new IOException("Cannot repair linked Wii settings.");
        if (NandSettings.Read(fileSystem, path) is not { } current || NandSettings.CanRegenerate(current) != repair.CanRegenerate)
            throw new IOException("The Wii settings changed. Try launching again.");

        var backup = $"{path}.backup-{fileSystem.Path.GetRandomFileName()}";
        if (replacement is null)
        {
            // wiicompiled creates missing settings on first boot.
            fileSystem.File.Move(path, backup);
            return;
        }

        // a fixed .bak could be the user's only good backup.
        var staged = $"{path}.{fileSystem.Path.GetRandomFileName()}";
        var stream = fileSystem.File.Open(staged, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (stream)
            {
                stream.Write(replacement);
                stream.Flush(flushToDisk: true);
            }
            fileSystem.File.Replace(staged, path, backup, ignoreMetadataErrors: true);
        }
        catch
        {
            fileSystem.TryDeleteFile(staged);
            throw;
        }
    }

    public OperationResult CopyNandForRecomp() =>
        SourceNandFolderPath is { } source ? CopyNandForRecomp(source) : Fail("No Dolphin Wii data folder was found to copy.");

    private OperationResult CopyNandForRecomp(string source, NandRepair? repair = null, byte[]? replacement = null)
    {
        var destination = paths.NandCopyFolderPath;
        var stage = $"{destination}.staging-{fileSystem.Path.GetRandomFileName()}";
        string? backup = null;
        var published = false;
        try
        {
            if (Overlaps(source, destination) || Overlaps(source, stage))
                return Fail(
                    "Wheel Wizard could not copy the Dolphin Wii data folder because it overlaps the folder WiiCompiled keeps its copy in."
                );

            // cloning moves the entire old copy. shared recovery also requires a self-contained source.
            if (HasUnsafeLinks(source, repair is null ? destination : null))
                return Fail("Wheel Wizard cannot safely copy this linked Wii data folder.");

            // settings can activate the copy at any time, so only publish a complete folder.
            CopyDirectory(source, stage);
            if (repair is not null)
                RepairCopy(stage, repair, replacement);

            backup = SetAsideExistingCopy(destination);
            fileSystem.Directory.Move(stage, destination);
            published = true;
            if (repair is not null)
                SelectRepairedCopy();
            return Ok();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not copy the Dolphin Wii data folder for WiiCompiled");
            try
            {
                if (published)
                    fileSystem.Directory.Move(destination, stage);
                if (backup is not null && !fileSystem.Directory.Exists(destination))
                    fileSystem.Directory.Move(backup, destination);
                if (fileSystem.Directory.Exists(stage))
                    fileSystem.Directory.Delete(stage, recursive: true);
            }
            catch (Exception cleanupException)
            {
                logger.LogWarning(cleanupException, "Could not roll back the WiiCompiled Wii data copy");
            }

            return Fail($"Wheel Wizard could not copy the Dolphin Wii data folder: {exception.Message}");
        }
    }

    private void SelectRepairedCopy()
    {
        // saving the sharing preference writes both flags in one config.json update.
        var previous = CopyEnabled;
        if (
            !settings.Set(settings.RECOMP_COPY_DOLPHIN_NAND, true, skipSave: true) || !settings.Set(settings.RECOMP_USE_DOLPHIN_DATA, false)
        )
        {
            settings.Set(settings.RECOMP_COPY_DOLPHIN_NAND, previous, skipSave: true);
            throw new IOException("Wheel Wizard could not switch to the repaired copy.");
        }
    }

    /// <summary>Moves a non-empty earlier copy to <c>Nand.backup-yyyyMMdd-HHmmss</c> next to it; returns where it went.</summary>
    private string? SetAsideExistingCopy(string destination)
    {
        if (!fileSystem.Directory.Exists(destination))
            return null;
        if (!fileSystem.Directory.EnumerateFileSystemEntries(destination).Any())
        {
            fileSystem.Directory.Delete(destination);
            return null;
        }

        var stamp = time.GetLocalNow().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var backup = $"{destination}.backup-{stamp}";
        for (var attempt = 2; fileSystem.Directory.Exists(backup); attempt++)
            backup = $"{destination}.backup-{stamp}-{attempt}";
        fileSystem.Directory.Move(destination, backup);
        return backup;
    }

    public OperationResult ApplySelectedNand() => ApplyPathsToRecompConfig(explicitChoice: true);

    public OperationResult ApplyPathsToRecompConfig() => ApplyPathsToRecompConfig(explicitChoice: false);

    public OperationResult SwitchToPrivateNand() => ApplyPathsToRecompConfig(explicitChoice: true, disableSharing: true);

    private OperationResult ApplyPathsToRecompConfig(bool explicitChoice, bool disableSharing = false)
    {
        try
        {
            // check before changing the preference, since wii data tools follow it immediately.
            if ((disableSharing || !IsSharingEnabled) && CopyEnabled && !fileSystem.Directory.Exists(paths.NandCopyFolderPath))
            {
                var parent = fileSystem.Path.GetDirectoryName(paths.NandCopyFolderPath)!;
                if (fileSystem.Directory.Exists(parent) && fileSystem.Directory.EnumerateDirectories(parent, "Nand.backup-*").Any())
                    return Fail(
                        $"The selected Wii data copy is missing. Restore your Nand.backup-* folder as Nand in {parent} before launching."
                    );
            }

            if (disableSharing)
            {
                SetSharingEnabled(false);
                if (IsSharingEnabled)
                    return Fail("Wheel Wizard could not turn off Dolphin data sharing.");
            }

            var nandFolderPath = NandFolderPath is { } nand ? NormalizeFolder(nand) : null;
            // The backend owns creating Config.toml, so reread first: right after an install the
            // file is brand new and this manager may never have seen it. Without a file there is
            // nothing to configure yet, and the next successful install applies this again.
            recompSettings.ReloadSettings(paths.ConfigFilePath);
            if (!fileSystem.File.Exists(paths.ConfigFilePath))
                return Ok();

            var nandResult = ApplyNandRoot(nandFolderPath, explicitChoice);
            if (nandResult.IsFailure)
                return nandResult;

            return ApplyRetroRewindRoot();
        }
        catch (Exception exception)
        {
            return Fail($"Wheel Wizard could not update the WiiCompiled configuration: {exception.Message}");
        }
    }

    private OperationResult ApplyNandRoot(string? nandFolderPath, bool explicitChoice)
    {
        // Sharing Dolphin's NAND while Dolphin's folder is out of reach (an unplugged drive): this runs before every
        // launch now, and dropping the key would start the runtime on a new empty NAND instead of the shared one.
        if (nandFolderPath is null && IsSharingEnabled)
            return Ok();

        // An absent key is the runtime's own NAND, which is what private mode without a copy means.
        var desired = nandFolderPath ?? "";
        var lastApplied =
            !explicitChoice && settings.Get<bool>(settings.RECOMP_NAND_ROOT_APPLIED)
                ? settings.Get<string>(settings.RECOMP_APPLIED_NAND_ROOT)
                : null;
        var current = settings.Get<string>(settings.RECOMP_NAND_ROOT);
        // Older versions kept no history. Preserve a custom NAND and track our own default for later changes.
        if (
            !explicitChoice
            && lastApplied is null
            && !settings.Get(settings.RECOMP_NAND_CHOICE_MADE)
            && !string.IsNullOrWhiteSpace(current)
            && (desired.Length == 0 || ValidateNandFolder(current) is not null)
        )
            return RememberAppliedNandRoot(desired);

        if (!ShouldWrite(current, desired, lastApplied))
            return SamePath(current, desired) ? RememberAppliedNandRoot(desired) : Ok();

        if (desired.Length == 0)
        {
            recompSettings.RemoveTomlSetting(paths.ConfigFilePath, "paths", "nand_root");
            settings.Set(settings.RECOMP_NAND_ROOT, "", skipSave: true);
        }
        else if (!ForceWrite(settings.RECOMP_NAND_ROOT, desired))
        {
            return Fail("Wheel Wizard could not save the Wii data folder to the WiiCompiled configuration.");
        }

        return RememberAppliedNandRoot(desired);
    }

    private OperationResult RememberAppliedNandRoot(string value) =>
        settings.Set(settings.RECOMP_APPLIED_NAND_ROOT, value) && settings.Set(settings.RECOMP_NAND_ROOT_APPLIED, true)
            ? Ok()
            : Fail(
                "Wheel Wizard could not save the WiiCompiled data folder setting. Check that you can write to config.json and try again."
            );

    private OperationResult ApplyRetroRewindRoot()
    {
        // Without an installed Retro Rewind the setup's own value is the only one there is, so keep it.
        var retroRewindFolderPath = distributionPaths.RetroRewindFolderPath;
        if (!fileSystem.Directory.Exists(retroRewindFolderPath))
            return Ok();

        var desired = NormalizeFolder(retroRewindFolderPath);
        var lastApplied = settings.Get<string>(settings.RECOMP_APPLIED_RETRO_REWIND_ROOT) is { Length: > 0 } applied ? applied : null;
        var current = settings.Get<string>(settings.RECOMP_RETRO_REWIND_ROOT);
        var write = ShouldWrite(current, desired, lastApplied);
        if (write && !ForceWrite(settings.RECOMP_RETRO_REWIND_ROOT, desired))
            return Fail("Wheel Wizard could not save the Retro Rewind folder to the WiiCompiled configuration.");

        // A hand-edited value that was kept leaves the record of Wheel Wizard's own last write as it was.
        if (write || SamePath(current, desired))
            settings.Set(settings.RECOMP_APPLIED_RETRO_REWIND_ROOT, desired);
        return Ok();
    }

    /// <summary>
    /// Wheel Wizard owns these Config.toml keys, but people edit that file by hand too. A value is written when the key
    /// is missing (a fresh or recreated Config.toml), the first time Wheel Wizard manages it, when it still holds what
    /// Wheel Wizard wrote last time, or when Wheel Wizard's own answer changed since that write (a sharing toggle, a
    /// moved Retro Rewind or data folder). A value that differs for none of these reasons was edited by hand and stays,
    /// so an update or a launch never overwrites it; the next real change in Wheel Wizard does.
    /// </summary>
    private bool ShouldWrite(string current, string desired, string? lastApplied)
    {
        if (SamePath(current, desired))
            return false;
        if (current.Length == 0 || lastApplied is null)
            return true;
        return SamePath(current, lastApplied) || !SamePath(desired, lastApplied);
    }

    private bool SamePath(string first, string second) =>
        first.Length == 0 || second.Length == 0 ? first.Length == second.Length : fileSystem.Path.PathsEqual(first, second);

    // A trailing separator is dropped, but a drive or filesystem root keeps its own ("C:\" is not the drive-relative "C:").
    private string NormalizeFolder(string folderPath) =>
        fileSystem.Path.TrimEndingDirectorySeparator(fileSystem.Path.GetFullPath(folderPath));

    // Reset before assigning so the write happens even when this process already holds the
    // same value in memory - a reinstall recreates Config.toml without the key, and only
    // an actual change would otherwise be saved.
    private bool ForceWrite(Setting<string> setting, string value)
    {
        settings.Set(setting, "", skipSave: true);
        return settings.Set(setting, value);
    }

    private bool Overlaps(string first, string second)
    {
        first = fileSystem.ResolveLinkedFolder(first);
        second = fileSystem.ResolveLinkedFolder(second);
        return fileSystem.Path.PathsEqual(first, second)
            || fileSystem.Path.IsDescendantPath(first, second)
            || fileSystem.Path.IsDescendantPath(second, first);
    }

    private void CopyDirectory(string sourceFolder, string destinationFolder)
    {
        fileSystem.Directory.CreateDirectory(destinationFolder);
        foreach (var file in fileSystem.Directory.GetFiles(sourceFolder))
        {
            fileSystem.File.Copy(file, fileSystem.Path.Combine(destinationFolder, fileSystem.Path.GetFileName(file)), overwrite: true);
        }

        foreach (var folder in fileSystem.Directory.GetDirectories(sourceFolder))
        {
            CopyDirectory(folder, fileSystem.Path.Combine(destinationFolder, fileSystem.Path.GetFileName(folder)));
        }
    }

    private string? ValidateUserFolder(string? userFolderPath)
    {
        if (string.IsNullOrWhiteSpace(userFolderPath))
            return null;

        try
        {
            var fullPath = fileSystem.Path.GetFullPath(userFolderPath);
            var nandPath = fileSystem.Path.Combine(fullPath, "Wii");
            return fileSystem.Directory.Exists(fullPath) && fileSystem.Directory.Exists(nandPath) ? fullPath : null;
        }
        catch
        {
            return null;
        }
    }

    private string? ValidateNandFolder(string? nandFolderPath)
    {
        if (string.IsNullOrWhiteSpace(nandFolderPath))
            return null;

        try
        {
            var fullPath = fileSystem.Path.GetFullPath(nandFolderPath);
            return fileSystem.Directory.Exists(fullPath) ? fullPath : null;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>Where a fresh WiiCompiled install takes its Wii data from.</summary>
public enum RecompNandChoice
{
    /// <summary>The runtime's own NAND; Dolphin's data is left alone.</summary>
    Private,

    /// <summary>Dolphin's live NAND, shared in place.</summary>
    Share,

    /// <summary>A Wheel Wizard-owned copy of Dolphin's NAND.</summary>
    Copy,
}

public static class RecompNandChoices
{
    /// <summary>
    /// Applies a fresh install's NAND choice. The launcher asks it in popups and the onboarding inline, so both
    /// share this one definition of what each answer means.
    /// </summary>
    public static OperationResult ApplyNandChoice(this IRecompDolphinDataService data, RecompNandChoice choice)
    {
        switch (choice)
        {
            case RecompNandChoice.Share:
                data.SetCopyEnabled(false);
                data.SetSharingEnabled(true);
                return Ok();
            case RecompNandChoice.Copy:
                var copyResult = data.CopyNandForRecomp();
                if (copyResult.IsFailure)
                    return copyResult;

                // Flipped only after the copy durably exists, so a failed copy can never leave the settings
                // pointing at a NAND that is not there.
                data.SetCopyEnabled(true);
                data.SetSharingEnabled(false);
                return Ok();
            default:
                data.SetSharingEnabled(false);
                data.SetCopyEnabled(false);
                return Ok();
        }
    }
}
