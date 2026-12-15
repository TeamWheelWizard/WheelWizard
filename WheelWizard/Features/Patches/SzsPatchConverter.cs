using WheelWizard.Features.Archives;
using static WheelWizard.Features.Patches.PatchConversionHelpers;

namespace WheelWizard.Features.Patches;

public sealed class SzsPatchConverter(ISzsArchiveDecoder archiveDecoder) : ISzsPatchConverter
{
    private static readonly System.IO.Abstractions.IPath NativePath = new Testably.Abstractions.RealFileSystem().Path;

    public OperationResult<PatchConversionAnalysis> AnalyzeAgainstBaseline(BaselineEntry baseline, string moddedName, byte[] moddedBytes)
    {
        // #todo: test conversion against real baselines, including changed, added, removed and unsupported archive members.
        if (!string.Equals(baseline.Kind, "szs", StringComparison.OrdinalIgnoreCase))
            return Fail("The selected baseline is not an SZS file.");

        var warnings = new List<string>();
        var skipped = new List<string>();
        var archiveTag = baseline.ArchiveTag;

        if (!StripExtension(moddedName).Equals(archiveTag, StringComparison.OrdinalIgnoreCase))
            warnings.Add(t("warning.file_name_differs_from_archive_tag", new { archiveTag = archiveTag })!);

        var wholeFileHash = HashBytes64(moddedBytes);
        var wholeFileMatches = moddedBytes.Length == baseline.WholeFileSize && wholeFileHash == baseline.WholeFileHash;
        var baselineMode = baseline.Mode ?? string.Empty;

        if (baselineMode == "raw")
        {
            if (wholeFileMatches)
            {
                warnings.Add(t("warning.szs_matches_baseline"));
                return new PatchConversionAnalysis
                {
                    CleanName = baseline.RelativePath,
                    ModdedName = moddedName,
                    Mode = "whole-file",
                    ArchiveTag = archiveTag,
                    Warnings = warnings,
                    Skipped = skipped,
                };
            }

            warnings.Add(t("warning.whole_file_baseline"));

            return new PatchConversionAnalysis
            {
                CleanName = baseline.RelativePath,
                ModdedName = moddedName,
                Mode = "whole-file",
                ArchiveTag = archiveTag,
                Entries =
                [
                    new PatchConversionEntry(
                        $"{archiveTag}.szs",
                        baseline.RelativePath,
                        moddedBytes.ToArray(),
                        t("text.whole_file_override")
                    ),
                ],
                Warnings = warnings,
                Skipped = skipped,
            };
        }

        var moddedU8Result = archiveDecoder.TryDecodeU8Archive(moddedBytes);
        if (moddedU8Result.IsFailure)
            return moddedU8Result.Error;

        var moddedFiles = BuildModdedMembers(moddedU8Result.Value);
        var baselineMembers = BuildBaselineMembers(baseline);
        var entries = new List<PatchConversionEntry>();

        foreach (var (logicalPath, moddedEntry) in moddedFiles)
        {
            baselineMembers.TryGetValue(logicalPath, out var baselineMember);

            if (IsBlockedLooseRawOverrideExtension(logicalPath))
            {
                skipped.Add(t("warning.unsupported_loose_override_extension", new { fileName = logicalPath })!);
                continue;
            }

            if (baselineMember != null)
            {
                var moddedHash = HashBytes64(moddedEntry);

                if (baselineMember.Size == moddedEntry.Length && baselineMember.Hash == moddedHash)
                    continue;
            }

            entries.Add(
                new(
                    BuildTaggedPatchName(logicalPath, archiveTag),
                    logicalPath,
                    moddedEntry.ToArray(),
                    baselineMember == null ? t("text.new_archive_member") : t("text.modified_archive_member")
                )
            );
        }

        foreach (var logicalPath in baselineMembers.Keys)
        {
            if (!moddedFiles.ContainsKey(logicalPath))
            {
                var deletionPath = $"{logicalPath}.delete";
                entries.Add(new(BuildTaggedPatchName(deletionPath, archiveTag), deletionPath, [], "Deleted archive member"));
            }
        }

        if (entries.Count == 0 && skipped.Count == 0)
            warnings.Add(t("warning.no_szs_differences"));

        return new PatchConversionAnalysis
        {
            CleanName = baseline.RelativePath,
            ModdedName = moddedName,
            Mode = "tagged-archive",
            ArchiveTag = archiveTag,
            Entries = entries.OrderBy(entry => entry.ExportPath, StringComparer.OrdinalIgnoreCase).ToArray(),
            Warnings = warnings,
            Skipped = skipped,
        };
    }

    public int EstimateDifference(BaselineEntry baseline, byte[] moddedBytes)
    {
        var wholeFileHash = HashBytes64(moddedBytes);
        if (moddedBytes.Length == baseline.WholeFileSize && wholeFileHash == baseline.WholeFileHash)
            return 0;

        var baselineMode = baseline.Mode ?? string.Empty;
        if (baselineMode == "raw")
            return 1;

        var moddedU8Result = archiveDecoder.TryDecodeU8Archive(moddedBytes);
        if (moddedU8Result.IsFailure)
            return 1;

        var moddedFiles = BuildModdedMembers(moddedU8Result.Value);
        var baselineMembers = BuildBaselineMembers(baseline);
        var differences = 0;

        foreach (var (logicalPath, moddedEntry) in moddedFiles)
        {
            baselineMembers.TryGetValue(logicalPath, out var baselineMember);
            if (baselineMember == null)
            {
                differences++;
                continue;
            }

            var moddedHash = HashBytes64(moddedEntry);
            if (baselineMember.Size != moddedEntry.Length || baselineMember.Hash != moddedHash)
                differences++;
        }

        foreach (var logicalPath in baselineMembers.Keys)
        {
            if (!moddedFiles.ContainsKey(logicalPath))
                differences++;
        }

        return differences;
    }

    private static Dictionary<string, BaselineMember> BuildBaselineMembers(BaselineEntry baseline)
    {
        var members = new Dictionary<string, BaselineMember>(StringComparer.Ordinal);
        if (baseline.Members == null)
            return members;

        foreach (var member in baseline.Members)
        {
            if (member.Length < 3)
                continue;

            var logicalPath = ReadJsonString(member[0]);
            if (!TryGetJsonElement(member[1], out var sizeElement) || !sizeElement.TryGetInt32(out var size))
                continue;

            var hash = ReadJsonString(member[2]);
            if (!string.IsNullOrEmpty(logicalPath) && !string.IsNullOrEmpty(hash))
                members[NormalizeArchivePath(logicalPath)] = new(size, hash);
        }

        return members;
    }

    // Stock archives keep their files under a "." folder, but repacked mods often don't. The game treats both
    // the same, so compare without it; otherwise every member becomes both a replacement and a deletion.
    private static Dictionary<string, byte[]> BuildModdedMembers(DecodedArchive archive)
    {
        var members = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (logicalPath, bytes) in archive.Files)
            members[NormalizeArchivePath(logicalPath)] = bytes;
        return members;
    }

    private static string NormalizeArchivePath(string logicalPath) =>
        string.Join('/', logicalPath.Split('/').Where(segment => segment.Length > 0 && segment != "."));

    private static string BuildTaggedPatchName(string logicalPath, string archiveTag)
    {
        var segments = logicalPath.Split('/').Where(segment => segment.Length > 0 && segment != ".").ToArray();
        if (segments.Length == 0)
            throw new InvalidOperationException("Cannot build a tagged override for an empty archive path.");

        var fileName = segments[^1];
        var prefixes = string.Concat(segments[..^1].Select(segment => $"[{segment}]"));
        return $"{prefixes}{fileName}.{archiveTag}";
    }

    private static bool IsBlockedLooseRawOverrideExtension(string path)
    {
        var extension = NativePath.GetExtension(path);
        return extension.Equals(".kcl", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".kmp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".slt", StringComparison.OrdinalIgnoreCase);
    }

    private static string StripExtension(string fileName)
    {
        var extension = NativePath.GetExtension(fileName);
        return string.IsNullOrEmpty(extension) ? fileName : fileName[..^extension.Length];
    }
}
