using System.IO.Abstractions;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Semver;
using WheelWizard.ApplicationData;
using WheelWizard.CustomDistributions.Domain;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Models.Enums;
using WheelWizard.Settings;
using WheelWizard.Shared.Downloads;
using WheelWizard.Shared.IO;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Shared.Services;

namespace WheelWizard.CustomDistributions;

public class RetroRewind : IDistribution
{
    private readonly ApplicationDataOperationGate _operationGate;
    private readonly IDownloadService downloads;
    private readonly IDistributionPrompts _prompts;
    private readonly IFileSystem _fileSystem;
    private readonly IApiCaller<IRetroRewindApi> _api;
    private readonly ILogger<IDistribution> _logger;
    private readonly ISettingsManager _settingsManager;
    private readonly ICustomDistributionPaths _paths;
    private readonly IDolphinPaths _dolphinPaths;

    public RetroRewind(
        IFileSystem fileSystem,
        IApiCaller<IRetroRewindApi> api,
        ILogger<IDistribution> logger,
        ISettingsManager settingsManager,
        IDownloadService downloads,
        ICustomDistributionPaths paths,
        IDolphinPaths dolphinPaths,
        IDistributionPrompts prompts,
        ApplicationDataOperationGate operationGate
    )
    {
        _operationGate = operationGate;
        _api = api;
        this.downloads = downloads;
        _prompts = prompts;
        _fileSystem = fileSystem;
        _logger = logger;
        _settingsManager = settingsManager;
        _paths = paths;
        _dolphinPaths = dolphinPaths;
    }

    public string Title => "Retro Rewind";

    // Keep in mind, whenever we download update files from the server, they are actually 1 folder higher, so it contains this folder.
    public string FolderName => "RetroRewind6";
    public string XMLFolderName => "riivolution";
    public string XMLFileName => "RetroRewind6";

    //where the RR distribution lives
    private string DistributionDataPath => _fileSystem.Path.Combine(_paths.RootFolderPath, FolderName);

    //where the RR wiiDisc xml file lives
    private string RiivolutionDiscXmlPath => _fileSystem.Path.Combine(_paths.RootFolderPath, XMLFolderName, $"{XMLFileName}.xml");

    //where the previous install is kept while a new one is put in place
    private string BackupDataPath => $"{DistributionDataPath}.old";
    private string BackupDiscXmlPath => $"{RiivolutionDiscXmlPath}.old";

    public Task<OperationResult> InstallAsync(DistributionOperation operation) => RunExclusiveAsync(operation, InstallCoreAsync);

    public Task<OperationResult> UpdateAsync(DistributionOperation operation) => RunExclusiveAsync(operation, UpdateCoreAsync);

    public Task<OperationResult> RemoveAsync(DistributionOperation operation) => RunExclusiveAsync(operation, RemoveCoreAsync);

    public Task<OperationResult> ReinstallAsync(DistributionOperation operation) => InstallAsync(operation);

    // Onboarding can still be downloading when Settings opens.
    private async Task<OperationResult> RunExclusiveAsync(
        DistributionOperation operation,
        Func<DistributionOperation, Task<OperationResult>> run
    )
    {
        var lease = _operationGate.TryEnter();
        var queued = lease is null;
        if (lease is null)
        {
            operation.Report(new(Message: t("state.waiting_for_retro_rewind"), CanCancel: true));
            try
            {
                lease = await _operationGate.EnterAsync(operation.CancellationToken);
            }
            catch (OperationCanceledException)
            {
                return Fail("Retro Rewind operation was cancelled.");
            }
        }

        using (lease)
        {
            if (operation.CancellationToken.IsCancellationRequested)
                return Fail("Retro Rewind operation was cancelled.");
            if (queued)
                operation.Report(new(Message: t("state.loading"), CanCancel: false));
            return await run(operation);
        }
    }

    private async Task<OperationResult> InstallCoreAsync(DistributionOperation operation)
    {
        if (operation.CancellationToken.IsCancellationRequested)
            return Fail("Distribution installation was cancelled.");

        if (HasOldRksys())
        {
            // Backing up only copies the old save next to the new install, so it is the safe unattended answer.
            if (operation.Unattended || await _prompts.ConfirmOldSaveBackupAsync())
                await BackupOldrksys();
        }
        var serverResponse = await _api.CallApiAsync(api => api.Ping()); // actual response doesnt matter
        if (serverResponse.IsFailure)
            return Fail("Could not connect to the server");

        // The current install stays untouched until the new one is downloaded and extracted.
        // Only then it is moved aside, and it is put back when anything after that fails.
        var tempExtractionPath = _paths.DownloadFolderPath;
        try
        {
            var stageResult = await DownloadAndExtractRetroRewind(operation);
            if (stageResult.IsFailure)
                return stageResult;

            if (operation.CancellationToken.IsCancellationRequested)
                return Fail("Retro Rewind installation was cancelled.");

            var backupResult = BackupCurrentInstall();
            if (backupResult.IsFailure)
            {
                // The backup can have moved part of the install aside before it failed, that part only lives in the backup now.
                var rollbackResult = TryCatch(RestoreMissingFromBackup);
                if (rollbackResult.IsFailure)
                    _logger.LogError("Failed to roll back the {Title} backup: {Error}", Title, rollbackResult.Error.Message);
                return backupResult;
            }

            var publishedFiles = new List<string>();
            var installResult = await PublishAndUpdateAsync(tempExtractionPath, publishedFiles, operation);
            if (installResult.IsFailure)
            {
                var restoreResult = RestoreBackup(publishedFiles);
                if (restoreResult.IsFailure)
                    _logger.LogError("Failed to restore the previous {Title} install: {Error}", Title, restoreResult.Error.Message);
                return installResult;
            }

            var cleanupResult = TryCatch(DeleteBackup);
            if (cleanupResult.IsFailure)
                _logger.LogWarning("Failed to delete the previous {Title} install: {Error}", Title, cleanupResult.Error.Message);

            DeleteArchive();
            return Ok();
        }
        finally
        {
            DeleteExtractionFolder(tempExtractionPath);
        }
    }

    /// <summary>
    /// Downloads the full Retro Rewind archive and extracts it into the download folder.
    /// A complete archive from an earlier attempt is reused; nothing outside the download folders is touched.
    /// </summary>
    private async Task<OperationResult> DownloadAndExtractRetroRewind(DistributionOperation operation)
    {
        operation.Report(new(Message: t("progress.installing_rr_first_time")));
        var archivePath = _paths.RetroRewindArchivePath;
        // where we'll do the extraction
        var tempExtractionPath = _paths.DownloadFolderPath;
        var stage = "preparing the download folder";

        try
        {
            if (_fileSystem.Directory.Exists(tempExtractionPath))
                _fileSystem.Directory.Delete(tempExtractionPath, recursive: true);
            _fileSystem.Directory.CreateDirectory(tempExtractionPath);

            // 1) Download
            stage = "getting the download URL";
            var installUrlResult = await _api.CallApiAsync(api => api.GetInstallUrl());
            if (installUrlResult.IsFailure || string.IsNullOrWhiteSpace(installUrlResult.Value))
                return Fail("Failed to get Retro Rewind download URL.");
            var installUrl = installUrlResult.Value.Trim();

            stage = "downloading";
            if (IsCompleteArchive(archivePath, installUrl))
            {
                _logger.LogInformation("Reusing the downloaded {Title} archive at {Path}", Title, archivePath);
            }
            else
            {
                DeleteArchive();
                var download = await downloads.DownloadDistributionAsync(installUrl, archivePath, operation, useExactPath: true);
                if (download.IsFailure)
                    return download.Error;
                if (!IsCompleteArchive(download.Value, installUrl: null))
                {
                    DeleteArchive();
                    return Fail("The downloaded Retro Rewind archive is incomplete.");
                }
                _fileSystem.File.WriteAllText(ArchiveSourcePath, installUrl);
            }

            // 2) Extract
            stage = "extracting";
            operation.Report(new(Message: t("state.extracting")));

            var extractResult = await Task.Run(() => ExtractZipFile(archivePath, tempExtractionPath, operation));
            if (extractResult.IsFailure)
            {
                _logger.LogError("Extracting {Title} failed: {Message}", Title, extractResult.Error.Message);
                if (extractResult.Error.MessageTranslation != MessageTranslation.Warning_NotEnoughDiskSpace)
                    DeleteArchive();
                return extractResult;
            }

            // 3) Locate the extracted sub-folder
            stage = "locating the extracted files";
            var sourceFolder = _fileSystem.Path.Combine(tempExtractionPath, FolderName);
            if (!_fileSystem.Directory.Exists(sourceFolder))
            {
                DeleteArchive();
                return Fail($"Could not find a '{FolderName}' folder inside the downloaded Retro Rewind files.");
            }

            return Ok();
        }
        catch (IOException exception) when (DriveExtensions.IsDiskFull(exception))
        {
            return DriveExtensions.DiskFull();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Installing {Title} failed while {Stage}: {Message}", Title, stage, e.Message);
            // A corrupt archive is downloaded again next time; anything else (a full disk, a locked file) keeps it.
            if (e is InvalidDataException)
                DeleteArchive();
            return Fail(e);
        }
    }

    private string ArchiveSourcePath => _paths.RetroRewindArchivePath + ".source";

    /// <summary>
    /// Whether <paramref name="archivePath"/> is a whole zip, and, when <paramref name="installUrl"/> is given,
    /// was downloaded from that URL. The download only lands at its path once every byte arrived, and a
    /// truncated zip has no central directory, so this is what tells an interrupted download from a usable one.
    /// </summary>
    private bool IsCompleteArchive(string archivePath, string? installUrl)
    {
        try
        {
            if (!_fileSystem.File.Exists(archivePath))
                return false;
            if (
                installUrl is not null
                && (!_fileSystem.File.Exists(ArchiveSourcePath) || _fileSystem.File.ReadAllText(ArchiveSourcePath).Trim() != installUrl)
            )
                return false;

            using var stream = _fileSystem.File.OpenRead(archivePath);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            return archive.Entries.Count > 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "The downloaded {Title} archive at {Path} cannot be used", Title, archivePath);
            return false;
        }
    }

    private void DeleteExtractionFolder(string path)
    {
        var result = TryCatch(() =>
        {
            if (_fileSystem.Directory.Exists(path))
                _fileSystem.Directory.Delete(path, recursive: true);
        });
        if (result.IsFailure)
            _logger.LogWarning("Failed to delete the {Title} extraction folder {Path}: {Error}", Title, path, result.Error.Message);
    }

    private void DeleteArchive()
    {
        var result = TryCatch(() =>
        {
            foreach (var path in new[] { ArchiveSourcePath, _paths.RetroRewindArchivePath })
            {
                if (_fileSystem.File.Exists(path))
                    _fileSystem.File.Delete(path);
            }
        });
        if (result.IsFailure)
            _logger.LogWarning("Failed to delete the downloaded {Title} archive: {Error}", Title, result.Error.Message);
    }

    /// <summary>
    /// Moves the extracted files into place and brings them up to date.
    /// Every file that is moved into place is added to <paramref name="publishedFiles"/> so a failure can undo it.
    /// </summary>
    private async Task<OperationResult> PublishAndUpdateAsync(
        string tempExtractionPath,
        List<string> publishedFiles,
        DistributionOperation operation
    )
    {
        try
        {
            //where all distributions are stored
            var destinationParentDir = _fileSystem.DirectoryInfo.New(_paths.RootFolderPath);
            var sourceFolder = _fileSystem.Path.Combine(tempExtractionPath, FolderName);
            var xmlFolderSource = _fileSystem.Path.Combine(tempExtractionPath, XMLFolderName);
            var riivolutionFiles = _fileSystem.Directory.Exists(xmlFolderSource)
                ? _fileSystem.Directory.EnumerateFiles(xmlFolderSource, "*", SearchOption.AllDirectories)
                : [];
            var retroRewindFiles = _fileSystem.Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories);
            foreach (var file in riivolutionFiles.Concat(retroRewindFiles).ToList())
            {
                var destinationPath = _fileSystem.Path.Combine(
                    destinationParentDir.FullName,
                    _fileSystem.Path.GetRelativePath(tempExtractionPath, file)
                );
                var destinationDirectoryName = _fileSystem.Path.GetDirectoryName(destinationPath);
                if (destinationDirectoryName != null)
                    _fileSystem.Directory.CreateDirectory(destinationDirectoryName);
                _fileSystem.File.Move(file, destinationPath, false); //skip existing files for safety
                // Moving never overwrites, so every file in this list is new and safe to remove again.
                publishedFiles.Add(destinationPath);
            }
        }
        catch (IOException exception) when (DriveExtensions.IsDiskFull(exception))
        {
            return DriveExtensions.DiskFull();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Installing {Title} failed while moving the extracted files into place: {Message}", Title, e.Message);
            return Fail(e);
        }

        if (operation.CancellationToken.IsCancellationRequested)
            return Fail("Retro Rewind installation was cancelled.");

        // The archive can be older than the latest version, so apply the updates that came after it.
        // This does not go through UpdateAsync, since that can start another install while this one is not finished yet.
        var installedVersion = GetCurrentVersion();
        if (installedVersion == null)
        {
            DeleteArchive();
            return Fail("The downloaded Retro Rewind files do not contain a valid version.");
        }

        var latest = await LatestServerVersion();
        if (latest.IsFailure)
            return latest.Error;
        if (installedVersion.ComparePrecedenceTo(latest.Value) >= 0)
            return Ok();

        try
        {
            return await ApplyUpdates(installedVersion, latest.Value, operation);
        }
        catch (IOException exception) when (DriveExtensions.IsDiskFull(exception))
        {
            return DriveExtensions.DiskFull();
        }
        catch (Exception e)
        {
            return e;
        }
    }

    private async Task BackupOldrksys()
    {
        var rrWfc = GetOldRksys();
        if (!_fileSystem.Directory.Exists(rrWfc))
            return;
        var rksysFiles = _fileSystem.Directory.GetFiles(rrWfc, "rksys.dat", SearchOption.AllDirectories);
        if (rksysFiles.Length == 0)
            return;
        var sourceFile = rksysFiles[0];
        var regionFolder = _fileSystem.Path.GetDirectoryName(sourceFile);
        var regionFolderName = _fileSystem.Path.GetFileName(regionFolder);
        var datFileData = await _fileSystem.File.ReadAllBytesAsync(sourceFile);
        if (regionFolderName == null)
            return;
        var destinationFolder = _fileSystem.Path.Combine(_paths.SaveFolderPath, regionFolderName);
        _fileSystem.Directory.CreateDirectory(destinationFolder);
        var destinationFile = _fileSystem.Path.Combine(destinationFolder, "rksys.dat");
        await _fileSystem.File.WriteAllBytesAsync(destinationFile, datFileData);
    }

    private bool HasOldRksys()
    {
        return !string.IsNullOrWhiteSpace(GetOldRksys());
    }

    private string GetOldRksys()
    {
        // todo, maybe we should check for the existence of the file instead of the folder? and also find the oldest one?
        var rrWfcPaths = new[]
        {
            _paths.SaveFolderPath,
            // Also consider the folder with upper-case `Save`
            _fileSystem.Path.Combine(_paths.RootFolderPath, "riivolution", "Save", "RetroWFC"),
            _fileSystem.Path.Combine(_dolphinPaths.LoadFolderPath, "Riivolution", "save", "RetroWFC"),
            _fileSystem.Path.Combine(_dolphinPaths.LoadFolderPath, "Riivolution", "Save", "RetroWFC"),
            _fileSystem.Path.Combine(_dolphinPaths.LoadFolderPath, "riivolution", "save", "RetroWFC"),
            _fileSystem.Path.Combine(_dolphinPaths.LoadFolderPath, "riivolution", "Save", "RetroWFC"),
        };

        foreach (var rrWfc in rrWfcPaths)
        {
            if (!_fileSystem.Directory.Exists(rrWfc))
                continue;
            var rksysFiles = _fileSystem.Directory.GetFiles(rrWfc, "rksys.dat", SearchOption.AllDirectories);
            if (rksysFiles.Length > 0)
                return rrWfc;
        }

        return string.Empty;
    }

    private async Task<OperationResult<SemVersion>> LatestServerVersion()
    {
        var response = await _api.CallApiAsync(api => api.GetVersionFile());
        if (!response.IsSuccess || String.IsNullOrWhiteSpace(response.Value))
            return Fail("Failed to check for updates");

        var result = response.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries).Last().Split(' ')[0];
        return SemVersion.Parse(result);
    }

    private async Task<OperationResult> UpdateCoreAsync(DistributionOperation operation)
    {
        try
        {
            var currentVersion = GetCurrentVersion();
            if (currentVersion == null)
                return await InstallCoreAsync(operation);

            var latest = await LatestServerVersion();
            if (latest.IsFailure)
                return latest.Error;

            if (currentVersion.ComparePrecedenceTo(latest.Value) >= 0)
                return Ok();

            //if current version is below 3.2.6 we need to do a full reinstall
            if (currentVersion.ComparePrecedenceTo(new SemVersion(3, 2, 6)) < 0)
                return await InstallCoreAsync(operation);
            return await ApplyUpdates(currentVersion, latest.Value, operation);
        }
        catch (IOException exception) when (DriveExtensions.IsDiskFull(exception))
        {
            return DriveExtensions.DiskFull();
        }
        catch (Exception e)
        {
            return e;
        }
    }

    private async Task<OperationResult> ApplyUpdates(SemVersion currentVersion, SemVersion targetVersion, DistributionOperation operation)
    {
        var allVersions = await GetAllVersionData();
        if (allVersions.IsFailure)
            return allVersions.Error;
        var updatesToApply = GetUpdatesToApply(currentVersion, allVersions.Value);
        if (updatesToApply.Count == 0 || updatesToApply[^1].Version.ComparePrecedenceTo(targetVersion) != 0)
            return Fail("The update list does not match the advertised Retro Rewind version.");

        var deletions = await GetFileDeletionList();
        if (deletions.IsFailure)
            return Fail(t("message_error.abort_rr.extra.failed_update_delete"));

        for (var i = 0; i < updatesToApply.Count; i++)
        {
            if (operation.CancellationToken.IsCancellationRequested)
                return Fail("Retro Rewind update was cancelled.");
            var update = updatesToApply[i];

            var pending = GetDeletionsToApply(currentVersion, update.Version, deletions.Value);
            var success = await DownloadAndApplyUpdate(update, updatesToApply.Count, i + 1, operation, pending);
            if (success.IsFailure)
                return success.Error;

            currentVersion = update.Version;
        }
        return Ok();
    }

    private string UpdateVersionFile(string root, SemVersion newVersion)
    {
        var folder = _fileSystem.Path.Combine(root, FolderName);
        _fileSystem.Directory.CreateDirectory(folder);
        var path = _fileSystem.Path.Combine(folder, "version.txt");
        _fileSystem.File.WriteAllText(path, newVersion.ToString());
        return path;
    }

    private async Task<OperationResult> DownloadAndApplyUpdate(
        UpdateData update,
        int totalUpdates,
        int currentUpdateIndex,
        DistributionOperation operation,
        List<DeletionData> deletions
    )
    {
        var tempZipPath = _fileSystem.Path.Combine(_fileSystem.Path.GetTempPath(), _fileSystem.Path.GetRandomFileName());
        try
        {
            operation.Report(new(Message: $"{t("action.update")} {currentUpdateIndex}/{totalUpdates}: {update.Description}"));
            var download = await downloads.DownloadDistributionAsync(update.Url, tempZipPath, operation, useExactPath: true);
            if (download.IsFailure)
                return download.Error;
            operation.Report(new(Percent: 100));
            operation.Report(new(Message: t("state.extracting")));
            var destinationDirectoryPath = _paths.RootFolderPath;
            _fileSystem.Directory.CreateDirectory(destinationDirectoryPath);
            return StageAndApplyUpdate(tempZipPath, destinationDirectoryPath, operation, deletions, update.Version);
        }
        finally
        {
            var cleanup = TryCatch(() => _fileSystem.File.Delete(tempZipPath));
            if (cleanup.IsFailure)
                _logger.LogWarning(
                    "Failed to delete the {Title} update archive {Path}: {Error}",
                    Title,
                    tempZipPath,
                    cleanup.Error.Message
                );
        }
    }

    private OperationResult ExtractZipFile(string path, string destinationDirectory, DistributionOperation operation)
    {
        using var archiveStream = _fileSystem.File.OpenRead(path);
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read);

        // 1) Compute total work units (weâ€™ll treat each entry as one â€œunitâ€)
        var entries = archive.Entries.Where(e => !e.FullName.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)).ToList();
        if (_fileSystem.LacksSpace(destinationDirectory, entries.Sum(entry => entry.Length)))
        {
            long required = 0;
            foreach (var entry in entries)
            {
                if (!PathSafety.TryGetPathWithinDirectory(destinationDirectory, entry.FullName, out var target))
                    return Fail("The file path is outside the destination directory.");
                var existing = _fileSystem.FileInfo.New(target);
                required += Math.Max(0, entry.Length - (existing.Exists ? existing.Length : 0));
            }
            if (_fileSystem.LacksSpace(destinationDirectory, required))
                return DriveExtensions.DiskFull();
        }
        var total = entries.Count;
        if (total == 0)
            return Ok();

        // Tell the UI what weâ€™re doing, and set a â€œgoalâ€ so it can estimate MB or items

        operation.Report(new(Message: t("state.extracting"), Goal: $"Extracting {total} files"));

        for (var i = 0; i < total; i++)
        {
            var entry = entries[i];
            if (!PathSafety.TryGetPathWithinDirectory(destinationDirectory, entry.FullName, out var destinationPath))
                return Fail("The file path is outside the destination directory. Please contact the developers.");

            // If itâ€™s a directory, create it
            if (entry.FullName.EndsWith(Path.AltDirectorySeparatorChar) || entry.FullName.EndsWith(Path.DirectorySeparatorChar))
            {
                _fileSystem.Directory.CreateDirectory(destinationPath);
            }
            else
            {
                // Ensure folder exists
                var dir = _fileSystem.Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(dir))
                    _fileSystem.Directory.CreateDirectory(dir);

                // Ensure read permission is set
                entry.ExternalAttributes |= Convert.ToInt32("644", 8) << 16;
                // Extract the file
                using var input = entry.Open();
                using var output = _fileSystem.File.Create(destinationPath);
                input.CopyTo(output);
            }

            // Report incremental progress (0â€“100)
            var percent = (int)(((i + 1) / (double)total) * 100);
            operation.Report(new(Percent: percent));
        }

        return Ok();
    }

    private OperationResult StageAndApplyUpdate(
        string archive,
        string root,
        DistributionOperation operation,
        List<DeletionData> deletions,
        SemVersion version
    )
    {
        var paths = new List<string>();
        foreach (var deletion in deletions)
        {
            if (!PathSafety.TryGetPathWithinDirectory(root, deletion.Path.TrimStart('/', '\\'), out var path))
                return Fail(t("message_error.abort_rr.extra.failed_update_delete"));
            paths.Add(path);
        }

        // Keep the installed version intact until the replacement files are ready on the same volume.
        var stage = _fileSystem.Path.Combine(root, _fileSystem.Path.GetRandomFileName());
        _fileSystem.Directory.CreateDirectory(stage);
        try
        {
            var extracted = ExtractZipFile(archive, stage, operation);
            if (extracted.IsFailure)
                return extracted;
            if (operation.CancellationToken.IsCancellationRequested)
                return Fail("Retro Rewind update was cancelled.");

            var checkpoint = UpdateVersionFile(stage, version);
            return PublishStagedUpdate(root, stage, paths, checkpoint);
        }
        finally
        {
            DeleteExtractionFolder(stage);
        }
    }

    private OperationResult PublishStagedUpdate(string root, string stage, List<string> deletions, string checkpoint)
    {
        var backup = _fileSystem.Path.Combine(root, _fileSystem.Path.GetRandomFileName());
        var undo = new Stack<Action>();
        var keepBackup = false;
        _fileSystem.Directory.CreateDirectory(backup);
        try
        {
            foreach (var path in deletions.OrderBy(path => path.Length))
                SetAside(path);

            foreach (
                var directory in _fileSystem.Directory.GetDirectories(stage, "*", SearchOption.AllDirectories).OrderBy(path => path.Length)
            )
            {
                var destination = Destination(directory);
                if (_fileSystem.Directory.Exists(destination))
                    continue;
                _fileSystem.Directory.CreateDirectory(destination);
                undo.Push(() => _fileSystem.Directory.Delete(destination));
            }

            foreach (var file in _fileSystem.Directory.GetFiles(stage, "*", SearchOption.AllDirectories))
            {
                if (_fileSystem.Path.PathsEqual(file, checkpoint))
                    continue;
                var destination = Destination(file);
                if (_fileSystem.File.Exists(destination))
                    SetAside(destination);
                _fileSystem.File.Move(file, destination);
                undo.Push(() => _fileSystem.File.Delete(destination));
            }

            // Only advance the version after all replacements have succeeded.
            _fileSystem.File.Move(checkpoint, Destination(checkpoint), overwrite: true);
            return Ok();
        }
        catch
        {
            while (undo.TryPop(out var restore))
            {
                var result = TryCatch(restore);
                if (result.IsFailure)
                {
                    keepBackup = true;
                    _logger.LogError("Failed to restore {Title} from {Backup}: {Error}", Title, backup, result.Error.Message);
                }
            }
            throw;
        }
        finally
        {
            if (!keepBackup)
                DeleteExtractionFolder(backup);
        }

        string Destination(string path) => _fileSystem.Path.Combine(root, _fileSystem.Path.GetRelativePath(stage, path));

        void SetAside(string path)
        {
            var file = _fileSystem.File.Exists(path);
            if (!file && !_fileSystem.Directory.Exists(path))
                return;

            var saved = _fileSystem.Path.Combine(backup, _fileSystem.Path.GetRelativePath(root, path));
            _fileSystem.Directory.CreateDirectory(_fileSystem.Path.GetDirectoryName(saved)!);
            if (file)
            {
                _fileSystem.File.Move(path, saved);
                undo.Push(() => _fileSystem.File.Move(saved, path));
            }
            else
            {
                _fileSystem.Directory.Move(path, saved);
                undo.Push(() => _fileSystem.Directory.Move(saved, path));
            }
        }
    }

    private struct DeletionData
    {
        public SemVersion Version;
        public string Path;
    }

    private async Task<OperationResult<List<DeletionData>>> GetFileDeletionList()
    {
        var deleteList = new List<DeletionData>();

        var deleteListOperation = await _api.CallApiAsync(api => api.GetDeletionFile());
        if (deleteListOperation.IsFailure)
            return Fail("Failed to get file deletion list");

        var lines = deleteListOperation.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        foreach (var line in lines)
        {
            var parts = line.Split(' ', 2);
            if (parts.Length < 2)
                continue;
            var deletionVersion = parts[0].Trim();
            var path = parts[1].Trim();
            if (string.IsNullOrWhiteSpace(deletionVersion) || string.IsNullOrWhiteSpace(path))
                continue;
            if (!SemVersion.TryParse(deletionVersion, out var parsedVersion))
                return Fail("Failed to parse version");

            var deletionData = new DeletionData { Version = parsedVersion, Path = path };
            deleteList.Add(deletionData);
        }

        return deleteList;
    }

    private struct UpdateData
    {
        public SemVersion Version;
        public string Url;
        public string Description;
    }

    private async Task<OperationResult<List<UpdateData>>> GetAllVersionData()
    {
        var versions = new List<UpdateData>();

        var allVersionsResult = await _api.CallApiAsync(api => api.GetVersionFile());
        if (allVersionsResult.IsFailure)
            return allVersionsResult.Error;
        var lines = allVersionsResult.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        foreach (var line in lines)
        {
            var parts = line.Split(' ', 4);
            if (parts.Length < 4)
                continue;
            var version = parts[0].Trim();
            var url = parts[1].Trim();
            var path = parts[2].Trim(); // Path unused in our program since on pc we manually decide where to extract
            var description = parts[3].Trim();
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(path))
                continue;
            // Fix old URLs using HTTP to the new endpoint
            var fixedUrl = url.Replace(RetroRewindEndpoints.LegacyBaseUrl, RetroRewindEndpoints.BaseUrl);
            if (!SemVersion.TryParse(version, out var _))
                continue;
            var parsedVersion = SemVersion.Parse(version);
            var updateData = new UpdateData
            {
                Version = parsedVersion,
                Url = fixedUrl,
                Description = description,
            };
            versions.Add(updateData);
        }
        return versions;
    }

    //todo: see if we can make this generic to the point we dont have to split up deletions and updates
    private static List<UpdateData> GetUpdatesToApply(SemVersion currentVersion, List<UpdateData> allVersions)
    {
        var updatesToApply = new List<UpdateData>();
        foreach (var update in allVersions)
        {
            if (update.Version.ComparePrecedenceTo(currentVersion) > 0)
                updatesToApply.Add(update);
        }
        return updatesToApply;
    }

    private static List<DeletionData> GetDeletionsToApply(
        SemVersion currentVersion,
        SemVersion targetVersion,
        List<DeletionData> allDeletions
    )
    {
        var deletionsToApply = new List<DeletionData>();
        allDeletions = allDeletions
            .OrderByDescending(d => d.Version, Comparer<SemVersion>.Create((a, b) => a.ComparePrecedenceTo(b)))
            .ToList();
        foreach (var deletion in allDeletions)
        {
            if (deletion.Version.ComparePrecedenceTo(currentVersion) > 0 && deletion.Version.ComparePrecedenceTo(targetVersion) <= 0)
                deletionsToApply.Add(deletion);
        }

        deletionsToApply.Reverse();
        return deletionsToApply;
    }

    private Task<OperationResult> RemoveCoreAsync(DistributionOperation _)
    {
        var result = TryCatch(
            () =>
            {
                if (_fileSystem.Directory.Exists(DistributionDataPath))
                    _fileSystem.Directory.Delete(DistributionDataPath, recursive: true);
                if (_fileSystem.File.Exists(RiivolutionDiscXmlPath))
                    _fileSystem.File.Delete(RiivolutionDiscXmlPath);
                // A backup that is left behind would otherwise be seen as an interrupted install the next time.
                DeleteBackup();
            },
            $"Failed to remove the current {Title} install"
        );

        return Task.FromResult(result);
    }

    /// <summary>
    /// Moves the current install (and its wiiDisc xml file) aside so it can be restored when the install fails.
    /// </summary>
    private OperationResult BackupCurrentInstall() =>
        TryCatch(
            () =>
            {
                // A backup can still be there when a previous install was interrupted. Whatever it holds that the
                // current install is missing is the only copy of it left, so that has to go back before we replace it.
                RestoreMissingFromBackup();
                DeleteBackup();

                if (_fileSystem.Directory.Exists(DistributionDataPath))
                    _fileSystem.Directory.Move(DistributionDataPath, BackupDataPath);
                if (_fileSystem.File.Exists(RiivolutionDiscXmlPath))
                    _fileSystem.File.Move(RiivolutionDiscXmlPath, BackupDiscXmlPath, overwrite: true);
            },
            $"Failed to back up the current {Title} install"
        );

    /// <summary>
    /// Puts back the parts of the backup that the current install is missing,
    /// which is what an interrupted or half finished backup leaves behind.
    /// </summary>
    private void RestoreMissingFromBackup()
    {
        if (!_fileSystem.Directory.Exists(DistributionDataPath) && _fileSystem.Directory.Exists(BackupDataPath))
            _fileSystem.Directory.Move(BackupDataPath, DistributionDataPath);
        if (!_fileSystem.File.Exists(RiivolutionDiscXmlPath) && _fileSystem.File.Exists(BackupDiscXmlPath))
            MoveDiscXmlBackupBack();
    }

    /// <summary>
    /// Restores the install exactly as it was before it was moved aside,
    /// so whatever the failed install added is removed as well.
    /// </summary>
    private OperationResult RestoreBackup(IEnumerable<string> publishedFiles) =>
        TryCatch(
            () =>
            {
                // Whatever the failed install left behind is worthless, only the backup is a real install.
                if (_fileSystem.Directory.Exists(DistributionDataPath))
                    _fileSystem.Directory.Delete(DistributionDataPath, recursive: true);
                if (_fileSystem.File.Exists(RiivolutionDiscXmlPath))
                    _fileSystem.File.Delete(RiivolutionDiscXmlPath);
                // These files did not exist before the install (it never overwrites), so this never touches user files like saves.
                foreach (var file in publishedFiles)
                {
                    if (_fileSystem.File.Exists(file))
                        _fileSystem.File.Delete(file);
                }

                // Only the parts that were there before have a backup, so this restores that exact state.
                if (_fileSystem.Directory.Exists(BackupDataPath))
                    _fileSystem.Directory.Move(BackupDataPath, DistributionDataPath);
                if (_fileSystem.File.Exists(BackupDiscXmlPath))
                    MoveDiscXmlBackupBack();
            },
            $"Failed to restore the previous {Title} install"
        );

    private void MoveDiscXmlBackupBack()
    {
        var xmlFolder = _fileSystem.Path.GetDirectoryName(RiivolutionDiscXmlPath);
        if (!string.IsNullOrEmpty(xmlFolder))
            _fileSystem.Directory.CreateDirectory(xmlFolder);
        _fileSystem.File.Move(BackupDiscXmlPath, RiivolutionDiscXmlPath, overwrite: true);
    }

    private void DeleteBackup()
    {
        if (_fileSystem.Directory.Exists(BackupDataPath))
            _fileSystem.Directory.Delete(BackupDataPath, recursive: true);
        if (_fileSystem.File.Exists(BackupDiscXmlPath))
            _fileSystem.File.Delete(BackupDiscXmlPath);
    }

    public async Task<OperationResult<WheelWizardStatus>> GetCurrentStatusAsync()
    {
        switch (_settingsManager.CheckExtensionConfiguration())
        {
            case ExtensionConfigurationInfo.MissingDolphin:
                return WheelWizardStatus.NoDolphinExtension;
            case ExtensionConfigurationInfo.MissingRecomp:
                return WheelWizardStatus.NoRecompExtension;
            case ExtensionConfigurationInfo.ExtensionFoundOrNotNeeded:
                break;
        }

        if (!_settingsManager.PathsSetupCorrectly())
            return WheelWizardStatus.ConfigNotFinished;

        var serverEnabled = await _api.CallApiAsync(api => api.Ping());
        var rrInstalled = GetCurrentVersion() != null;

        if (serverEnabled.IsFailure)
            return rrInstalled ? WheelWizardStatus.NoServerButInstalled : WheelWizardStatus.NoServer;

        if (!rrInstalled)
            return WheelWizardStatus.NotInstalled;

        var currentVersion = GetCurrentVersion();
        if (currentVersion == null)
            return WheelWizardStatus.NotInstalled;

        var latest = await LatestServerVersion();
        if (latest.IsFailure)
            return latest.Error;

        return currentVersion.ComparePrecedenceTo(latest.Value) < 0 ? WheelWizardStatus.OutOfDate : WheelWizardStatus.Ready;
    }

    /// <summary>
    /// The installed version, or <see langword="null"/> when Retro Rewind is missing or incomplete, which the
    /// normal install flow then reinstalls. An install cut short can leave version.txt without the game code.
    /// </summary>
    public SemVersion? GetCurrentVersion()
    {
        var versionFilePath = _fileSystem.Path.Combine(_paths.RootFolderPath, FolderName, "version.txt");
        if (!_fileSystem.File.Exists(versionFilePath))
            return null;
        if (!_fileSystem.File.Exists(_fileSystem.Path.Combine(_paths.RootFolderPath, FolderName, "Binaries", "Code.pul")))
            return null;

        var versionText = _fileSystem.File.ReadAllText(versionFilePath).Trim();
        var versionPattern = @"^\d+\.\d+\.\d+$";
        if (!Regex.IsMatch(versionText, versionPattern))
            return null;

        return SemVersion.Parse(versionText);
    }
}
