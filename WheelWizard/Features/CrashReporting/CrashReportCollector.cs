using System.Buffers.Binary;
using System.IO.Abstractions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Tomlyn;
using Tomlyn.Model;
using WheelWizard.ApplicationData;
using WheelWizard.ApplicationLifecycle.Logging;
using WheelWizard.CustomDistributions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Recomp;
using WheelWizard.WiiManagement;

namespace WheelWizard.CrashReporting;

public interface ICrashReportCollector
{
    /// <summary>Records existing run folders and whether Patches contains files just before launch.</summary>
    WiiCompiledRunSnapshot SnapshotWiiCompiledRuns();

    /// <summary>
    /// The WiiCompiled run that crashed since <paramref name="before"/> was taken, or <see langword="null"/> when no new run
    /// wrote a crash summary. A crash from an earlier run is never picked up, however recent.
    /// </summary>
    CrashReport? FindWiiCompiledCrash(WiiCompiledRunSnapshot before);

    /// <summary>A report for a failed WiiCompiled install or update, made from Wheel Wizard's own log.</summary>
    CrashReport CollectSetupFailure(OperationError error);

    /// <summary>A report for an install that failed during the onboarding, with the setup details and Wheel Wizard's log.</summary>
    CrashReport CollectOnboardingFailure(OnboardingFailure failure, OperationError error);

    /// <summary>A "Report a problem" report: the user's own words plus the same setup details a crash report has.</summary>
    CrashReport CollectProblem(ProblemCategory category, string description, string? contact);

    /// <summary>
    /// Returns a report when Retro Rewind's <c>Crash.pul</c> changed since Wheel Wizard last looked, and remembers the
    /// new one either way, so each crash is offered once. The first look only records the current file: a crash from
    /// before this feature existed is not news.
    /// </summary>
    CrashReport? TakeNewDolphinCrash();
}

public sealed class CrashReportCollector(
    IFileSystem fileSystem,
    IRecompPaths recompPaths,
    IDolphinPaths dolphinPaths,
    ICustomDistributionPaths distributionPaths,
    IApplicationDataLocation applicationData,
    ICrashReportEnvironment environment,
    ILogger<CrashReportCollector> logger
) : ICrashReportCollector
{
    public const string CrashSummaryFileName = "crash_summary.json";
    public const string PatchListFileName = "patches.txt";
    public const int MaxListedPatchFiles = 4000;
    public const int MaxProblemLength = 500;
    public const int MaxContactLength = 40;
    public const string StateFolderName = "crash-reports";
    public const string DolphinCrashStateFileName = "dolphin-last-crash.sha256";
    public const string NoDolphinCrashMarker = "none";

    // The upload is capped at 256 KiB of gzip; text compresses roughly 8:1, and the uploader shrinks further if needed.
    private const int ConsoleLogTailBytes = 768 * 1024;
    private const int CrashLogBytes = 256 * 1024;
    private const int WheelWizardLogTailBytes = 256 * 1024;
    private const int OsReportTailBytes = 256 * 1024;
    private const int MaxCrashLogs = 6;
    private const int MaxCrashPulBytes = 64 * 1024;

    private string WheelWizardLogsFolderPath => fileSystem.Path.Combine(applicationData.DirectoryPath, LogFileFactory.LogsFolderName);

    public WiiCompiledRunSnapshot SnapshotWiiCompiledRuns()
    {
        var runs = SnapshotRuns();
        if (!runs.IsAvailable)
            return runs;

        try
        {
            // A hand-edited root can differ from the folder where Wheel Wizard prepares mods.
            var configPath = recompPaths.ConfigFilePath;
            var directory = fileSystem.Path.GetDirectoryName(configPath);
            if (string.IsNullOrEmpty(directory) || !fileSystem.File.Exists(configPath))
                return runs;

            var config = Toml.ToModel(fileSystem.File.ReadAllText(configPath));
            if (
                !config.TryGetValue("paths", out var section)
                || section is not TomlTable paths
                || !paths.TryGetValue("retro_rewind_root", out var value)
                || value is not string root
                || string.IsNullOrWhiteSpace(root)
            )
                return runs;

            var resolved = fileSystem.Path.GetFullPath(root, directory);
            if (!fileSystem.Directory.Exists(resolved))
                return runs;
            // Keep the folder even if the check below fails, so the crash can still list what is readable.
            runs = runs with
            {
                PatchesFolder = fileSystem.Path.Combine(resolved, "Patches"),
            };
            return runs with { Patches = CheckPatches(runs.PatchesFolder, 0) };
        }
        catch (Exception)
        {
            logger.LogWarning("Could not check the Patches folder");
            return runs;
        }
    }

    private PatchStatus CheckPatches(string folder, int depth)
    {
        var status = PatchStatus.None;
        try
        {
            foreach (var entry in fileSystem.Directory.EnumerateFileSystemEntries(folder))
            {
                var attributes = fileSystem.File.GetAttributes(entry);
                if (!attributes.HasFlag(FileAttributes.Directory))
                    return PatchStatus.Present;

                // Don't follow directory links or treat a partial scan as an empty folder.
                if (attributes.HasFlag(FileAttributes.ReparsePoint) || depth >= 32)
                {
                    status = PatchStatus.Unknown;
                    continue;
                }

                var nested = CheckPatches(entry, depth + 1);
                if (nested == PatchStatus.Present)
                    return nested;
                if (nested == PatchStatus.Unknown)
                    status = nested;
            }
        }
        catch (DirectoryNotFoundException)
        {
            return depth == 0 ? PatchStatus.None : PatchStatus.Unknown;
        }
        return status;
    }

    private WiiCompiledRunSnapshot SnapshotRuns()
    {
        try
        {
            var logsFolder = WiiCompiledLogsFolderPath();
            if (logsFolder is null)
                return WiiCompiledRunSnapshot.Empty;
            // Listing straight away instead of asking Directory.Exists first: Exists also says false when access fails,
            // and only a folder that is really missing may count as "no runs yet".
            return new(fileSystem.Directory.EnumerateDirectories(logsFolder).ToHashSet(StringComparer.OrdinalIgnoreCase));
        }
        catch (DirectoryNotFoundException)
        {
            return WiiCompiledRunSnapshot.Empty;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not list WiiCompiled's run folders");
            return WiiCompiledRunSnapshot.Unavailable;
        }
    }

    public CrashReport? FindWiiCompiledCrash(WiiCompiledRunSnapshot before)
    {
        // Without a usable snapshot an earlier run's crash could pass for this launch's and hide the real launch error.
        if (!before.IsAvailable)
            return null;
        try
        {
            var logsFolder = WiiCompiledLogsFolderPath();
            if (logsFolder is null || !fileSystem.Directory.Exists(logsFolder))
                return null;

            // Every run gets a folder of its own (product, start time and process id), so a crash of this launch can only
            // be in a folder that did not exist before it. File times alone cannot tell a quick relaunch apart.
            var runFolder = fileSystem
                .Directory.EnumerateDirectories(logsFolder)
                .Where(folder => !before.RunFolders.Contains(folder))
                .Select(folder => (Folder: folder, Summary: fileSystem.FileInfo.New(fileSystem.Path.Combine(folder, CrashSummaryFileName))))
                .Where(run => run.Summary.Exists)
                .OrderByDescending(run => run.Summary.LastWriteTimeUtc)
                .Select(run => run.Folder)
                .FirstOrDefault();
            if (runFolder is null)
                return null;

            var summaryPath = fileSystem.Path.Combine(runFolder, CrashSummaryFileName);
            var summaryBytes = ReadHead(summaryPath, CrashLogBytes);
            var (category, details) = ParseSummary(summaryBytes);

            // The summary makes the report; the other logs are extras, so one that cannot be read is left out on its own.
            // Dropping the whole report would lose it for good, as the next launch counts this run as an old one.
            var files = new List<CrashReportFile> { new(CrashSummaryFileName, summaryBytes, IsBinary: false) };
            AddOptional(
                "crash logs",
                () =>
                {
                    foreach (
                        var crashLog in fileSystem
                            .Directory.EnumerateFiles(runFolder, "crash_*.txt")
                            .Order(StringComparer.Ordinal)
                            .Take(MaxCrashLogs)
                    )
                        AddOptional(
                            crashLog,
                            () => files.Add(new(fileSystem.Path.GetFileName(crashLog), ReadHead(crashLog, CrashLogBytes), IsBinary: false))
                        );
                }
            );
            AddOptional(
                "console.log",
                () => AddTail(files, fileSystem.Path.Combine(runFolder, "console.log"), "console.log", ConsoleLogTailBytes)
            );
            AddOptional("the Patches file list", () => AddPatchList(files, before.PatchesFolder));
            AddEnvironment(files, CrashReportSource.WiiCompiled, fileSystem.Path.GetDirectoryName(before.PatchesFolder));
            AddOptional("Wheel Wizard's log", () => AddWheelWizardLog(files));

            return new(CrashReportSource.WiiCompiled, ToReason(category), category, details, runFolder, files, before.Patches);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not look for a WiiCompiled crash report");
            return null;
        }
    }

    public CrashReport CollectSetupFailure(OperationError error)
    {
        var files = new List<CrashReportFile>();
        try
        {
            AddWheelWizardLog(files);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not read Wheel Wizard's log for a setup report");
        }

        var details = error.Exception?.ToString();
        return new(CrashReportSource.Setup, "setup_failed", error.Message, details, WheelWizardLogsFolderPath, files);
    }

    public CrashReport CollectOnboardingFailure(OnboardingFailure failure, OperationError error)
    {
        var files = new List<CrashReportFile>();
        AddEnvironment(files, CrashReportSource.Setup);
        AddOptional("Wheel Wizard's log", () => AddWheelWizardLog(files));
        return new(CrashReportSource.Setup, failure.Slug(), error.Message, error.Exception?.ToString(), WheelWizardLogsFolderPath, files);
    }

    public CrashReport CollectProblem(ProblemCategory category, string description, string? contact)
    {
        var files = new List<CrashReportFile>();
        AddEnvironment(files, CrashReportSource.Problem);
        AddOptional("the Patches file list", () => AddPatchList(files, distributionPaths.PatchesFolderPath));
        AddOptional("Wheel Wizard's log", () => AddWheelWizardLog(files));
        var slug = category.Slug();
        return new(
            CrashReportSource.Problem,
            slug,
            slug,
            Trim(description, MaxProblemLength),
            WheelWizardLogsFolderPath,
            files,
            Contact: string.IsNullOrWhiteSpace(contact) ? null : Trim(contact, MaxContactLength)
        );
    }

    private static string Trim(string text, int max)
    {
        text = text.Trim();
        return text.Length <= max ? text : text[..max];
    }

    public CrashReport? TakeNewDolphinCrash()
    {
        try
        {
            var nandFolder = dolphinPaths.WiiFolderPath;
            if (string.IsNullOrWhiteSpace(nandFolder))
                return null;
            var crashPath = fileSystem.Path.GetRrCrashFilePath(nandFolder);
            var stateFolder = fileSystem.Path.Combine(applicationData.DirectoryPath, StateFolderName);
            var statePath = fileSystem.Path.Combine(stateFolder, DolphinCrashStateFileName);
            if (!fileSystem.File.Exists(crashPath))
            {
                // Remember that there was no crash yet, so the first Crash.pul that shows up counts as new.
                if (!fileSystem.File.Exists(statePath))
                {
                    fileSystem.Directory.CreateDirectory(stateFolder);
                    fileSystem.File.WriteAllText(statePath, NoDolphinCrashMarker);
                }
                return null;
            }
            if (fileSystem.FileInfo.New(crashPath).Length > MaxCrashPulBytes)
                return null;

            var crash = fileSystem.File.ReadAllBytes(crashPath);
            var hash = Convert.ToHexString(SHA256.HashData(crash));
            // No state file at all means this is the first look, and an existing Crash.pul is from before; keep it as the baseline.
            var previous = fileSystem.File.Exists(statePath) ? fileSystem.File.ReadAllText(statePath).Trim() : null;
            if (string.Equals(previous, hash, StringComparison.OrdinalIgnoreCase))
                return null;

            if (previous is null)
            {
                RememberDolphinCrash(stateFolder, statePath, hash);
                return null;
            }

            var files = new List<CrashReportFile> { new("Crash.pul", crash, IsBinary: true) };
            // Pulsar only creates OSReport.txt once something was logged, so it is often missing.
            AddTail(files, fileSystem.Path.GetRrOsReportFilePath(nandFolder), "OSReport.txt", OsReportTailBytes);
            AddOptional("the Patches file list", () => AddPatchList(files, distributionPaths.PatchesFolderPath));
            AddEnvironment(files, CrashReportSource.Dolphin);
            AddWheelWizardLog(files);

            var (osError, patches) = ReadPulsarCrash(crash);
            var reason = osError is { } error ? $"os_error_{error}" : "dolphin_crash";
            var report = new CrashReport(
                CrashReportSource.Dolphin,
                reason,
                "Retro Rewind crashed in Dolphin",
                null,
                fileSystem.Path.GetDirectoryName(crashPath),
                files,
                patches
            );
            // Only now: if collecting failed above, the crash stays new and is offered on the next launch.
            RememberDolphinCrash(stateFolder, statePath, hash);
            return report;
        }
        catch (Exception exception)
        {
            // A broken check must never stop the game from launching.
            logger.LogWarning(exception, "Could not check Retro Rewind's Crash.pul");
            return null;
        }
    }

    /// <summary>The runtime writes one folder per run into Logs beside its Config.toml.</summary>
    private string? WiiCompiledLogsFolderPath()
    {
        var configFolder = fileSystem.Path.GetDirectoryName(recompPaths.ConfigFilePath);
        return string.IsNullOrEmpty(configFolder) ? null : fileSystem.Path.Combine(configFolder, "Logs");
    }

    private void RememberDolphinCrash(string stateFolder, string statePath, string hash)
    {
        fileSystem.Directory.CreateDirectory(stateFolder);
        fileSystem.File.WriteAllText(statePath, hash);
    }

    /// <summary>Crash.pul starts with the magic <c>PULD</c>, the region, the file version and the OS error, all big-endian.</summary>
    private static (uint? Error, PatchStatus Patches) ReadPulsarCrash(ReadOnlySpan<byte> crash)
    {
        if (crash.Length < 16 || !crash.StartsWith("PULD"u8))
            return (null, PatchStatus.Unknown);

        var error = BinaryPrimitives.ReadUInt32BigEndian(crash[12..]);
        var version = BinaryPrimitives.ReadUInt32BigEndian(crash[8..]);
        // Pulsar::Debug::CrashExtra follows the ten stack frames. Use the crash-time state, even on a later launch.
        const int extra = 0x3E8;
        if (version is not (2 or 3) || crash.Length < extra + 28 || BinaryPrimitives.ReadUInt32BigEndian(crash[extra..]) != version)
            return (error, PatchStatus.Unknown);

        var enabled = (BinaryPrimitives.ReadUInt32BigEndian(crash[(extra + 20)..]) & 1) != 0;
        var count = BinaryPrimitives.ReadUInt32BigEndian(crash[(extra + 24)..]);
        if (!enabled)
            return (error, count == 0 ? PatchStatus.Disabled : PatchStatus.Unknown);
        return (error, count > 0 ? PatchStatus.Indexed : PatchStatus.None);
    }

    private (string Category, string? Details) ParseSummary(byte[] summary)
    {
        try
        {
            using var document = JsonDocument.Parse(summary);
            var root = document.RootElement;
            var category = root.TryGetProperty("category", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            var details = root.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            return (string.IsNullOrWhiteSpace(category) ? "a fatal error occurred" : category, details);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "WiiCompiled wrote an unreadable crash summary");
            return ("a fatal error occurred", null);
        }
    }

    /// <summary>The intake only accepts <c>[a-z0-9_]{1,48}</c> as a reason, which also keeps the reports groupable.</summary>
    public static string ToReason(string category)
    {
        var builder = new StringBuilder(48);
        foreach (var c in category.ToLowerInvariant())
        {
            if (builder.Length == 48)
                break;
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
                builder.Append(c);
            else if (builder.Length > 0 && builder[^1] != '_')
                builder.Append('_');
        }

        var reason = builder.ToString().Trim('_');
        return reason.Length == 0 ? "crash" : reason;
    }

    private void AddOptional(string what, Action add)
    {
        try
        {
            add();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not add {What} to the crash report", what);
        }
    }

    private void AddEnvironment(List<CrashReportFile> files, CrashReportSource source, string? retroRewindFolder = null) =>
        AddOptional(
            "the environment",
            () =>
                files.Add(
                    new(
                        CrashReportEnvironment.FileName,
                        Encoding.UTF8.GetBytes(environment.Describe(source, retroRewindFolder)),
                        IsBinary: false
                    )
                )
        );

    /// <summary>
    /// Lists the files in Patches by path and size, so a crash can be matched to the game files a player replaced.
    /// Paths are relative to Patches, so nothing about the player's own folders is sent.
    /// </summary>
    private void AddPatchList(List<CrashReportFile> files, string? folder)
    {
        if (string.IsNullOrEmpty(folder) || !fileSystem.Directory.Exists(folder))
            return;

        var entries = new List<(string Path, long Size)>();
        var complete = ListPatchFiles(folder, folder, 0, entries);
        if (entries.Count == 0 && complete)
            return;

        var text = new StringBuilder();
        text.Append(entries.Count).Append(" file(s) in Patches when this report was made");
        text.Append(complete ? "\n" : " (not the full list: a folder link, a very deep folder or too many files)\n");
        foreach (var (path, size) in entries.OrderBy(entry => entry.Path, StringComparer.Ordinal))
            text.Append(path).Append('\t').Append(size).Append('\n');
        files.Add(new(PatchListFileName, Encoding.UTF8.GetBytes(text.ToString()), IsBinary: false));
    }

    /// <summary>Returns false when part of the folder was skipped, the same cases <see cref="CheckPatches"/> calls unknown.</summary>
    private bool ListPatchFiles(string root, string folder, int depth, List<(string Path, long Size)> entries)
    {
        var complete = true;
        try
        {
            foreach (var entry in fileSystem.Directory.EnumerateFileSystemEntries(folder))
            {
                var attributes = fileSystem.File.GetAttributes(entry);
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    if (attributes.HasFlag(FileAttributes.ReparsePoint) || depth >= 32)
                        complete = false;
                    else
                        complete &= ListPatchFiles(root, entry, depth + 1, entries);
                    continue;
                }

                if (entries.Count >= MaxListedPatchFiles)
                    return false;
                var path = fileSystem.Path.GetRelativePath(root, entry).Replace('\\', '/');
                entries.Add((path, fileSystem.FileInfo.New(entry).Length));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Keep what was listed; one unreadable folder should not drop the whole list.
            return false;
        }
        return complete;
    }

    private void AddWheelWizardLog(List<CrashReportFile> files)
    {
        var folder = WheelWizardLogsFolderPath;
        if (!fileSystem.Directory.Exists(folder))
            return;
        var newest = fileSystem
            .Directory.EnumerateFiles(folder, "log*.txt")
            .Select(fileSystem.FileInfo.New)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .FirstOrDefault();
        if (newest is not null)
            AddTail(files, newest.FullName, "wheelwizard.log", WheelWizardLogTailBytes);
    }

    private void AddTail(List<CrashReportFile> files, string path, string name, int maxBytes)
    {
        if (fileSystem.File.Exists(path))
            files.Add(new(name, ReadTail(path, maxBytes), IsBinary: false));
    }

    private byte[] ReadHead(string path, int maxBytes)
    {
        // The game or the logger may still hold these files open for writing.
        using var stream = fileSystem.File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[(int)Math.Min(stream.Length, maxBytes)];
        stream.ReadExactly(buffer);
        if (stream.Length <= maxBytes)
            return buffer;
        return [.. buffer, .. Encoding.UTF8.GetBytes($"\n[... {stream.Length - maxBytes} more bytes not included ...]\n")];
    }

    private byte[] ReadTail(string path, int maxBytes)
    {
        using var stream = fileSystem.File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = stream.Length;
        if (length <= maxBytes)
        {
            var whole = new byte[length];
            stream.ReadExactly(whole);
            return whole;
        }

        stream.Seek(length - maxBytes, SeekOrigin.Begin);
        var tail = new byte[maxBytes];
        stream.ReadExactly(tail);
        // Start at a line boundary so the first line is not cut in half.
        var newline = Array.IndexOf(tail, (byte)'\n');
        var start = newline >= 0 && newline < 4096 ? newline + 1 : 0;
        return [.. Encoding.UTF8.GetBytes($"[... {length - maxBytes + start} earlier bytes not included ...]\n"), .. tail.AsSpan(start)];
    }
}
