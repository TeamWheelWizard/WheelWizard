using System.IO.Abstractions;
using System.Security.Cryptography;
using System.Text;
using IniParser.Model.Configuration;
using IniParser.Parser;
using Microsoft.Extensions.Logging;
using WheelWizard.ApplicationData;
using WheelWizard.CustomDistributions;
using WheelWizard.DiscImages;
using WheelWizard.Dolphin.Paths;
using WheelWizard.DolphinInstaller;
using WheelWizard.Models.Enums;
using WheelWizard.Mods;
using WheelWizard.Recomp;
using WheelWizard.Settings;
using WheelWizard.Shared.Binary;
using WheelWizard.Shared.Platform;
using WheelWizard.WiiManagement;
using WheelWizard.WiiManagement.GameLicense;
using WheelWizard.WiiManagement.MiiManagement;

namespace WheelWizard.CrashReporting;

public interface ICrashReportEnvironment
{
    /// <summary>
    /// A plain-text overview of the setup a crash happened on: install id, Retro Rewind files, game file, licenses,
    /// mods and, for Dolphin, its version and settings. Never names the player, their Miis or friend codes; folder paths
    /// are sent with the home folder replaced by <c>~</c>, so the account name stays out.
    /// A part that cannot be read says so instead of failing the report.
    /// </summary>
    /// <param name="retroRewindFolder">The RetroRewind6 folder the game ran from, when it differs from Wheel Wizard's.</param>
    string Describe(CrashReportSource source, string? retroRewindFolder = null);

    /// <summary>The random id every report from this install carries; shown to the user so they can ask for a copy.</summary>
    string InstallId();
}

public sealed class CrashReportEnvironment(
    IFileSystem fileSystem,
    IApplicationDataLocation applicationData,
    ICustomDistributionPaths distributionPaths,
    ISettingsManager settings,
    IDiscImageService discImages,
    IMiiDbService miiDb,
    IMiiRepositoryService miiRepository,
    IModManager mods,
    IDolphinPaths dolphinPaths,
    IDolphinVersionService dolphinVersions,
    IGameNandLocator gameNand,
    IRrRatingReader ratings,
    IRecompPaths recompPaths,
    IRuntimeEnvironment runtime,
    ILogger<CrashReportEnvironment> logger
) : ICrashReportEnvironment
{
    public const string FileName = "environment.txt";
    public const string InstallIdFileName = "install-id";

    private const int RksysSize = 0x2BC000;
    private const string RksysMagic = "RKSD0006";
    private const int RksysCrcOffset = 0x27FFC;
    private const int RkpdSize = 0x8CC0;
    private const string RkpdMagic = "RKPD";
    private const int Licenses = 4;
    private const int MaxHashedFiles = 32;
    private const long MaxHashedBytes = 16 * 1024 * 1024;

    // The Dolphin settings that change how the game runs, not the player's paths or names.
    private static readonly (string Section, string Key)[] DolphinSettings =
    [
        ("Core", "CPUCore"),
        ("Core", "MMU"),
        ("Core", "CPUThread"),
        ("Core", "GFXBackend"),
        ("Core", "OverclockEnable"),
        ("Core", "Overclock"),
        ("Core", "FastmemArena"),
        ("Core", "SyncOnSkipIdle"),
        ("Interface", "UsePanicHandlers"),
    ];

    public string Describe(CrashReportSource source, string? retroRewindFolder = null)
    {
        var text = new StringBuilder();
        Section(text, "install", section => section.Append("id: ").Append(InstallId()).Append('\n'));
        Section(text, "paths", section => DescribePaths(section, retroRewindFolder ?? distributionPaths.RetroRewindFolderPath));
        Section(
            text,
            "retro rewind",
            section => DescribeRetroRewind(section, source, retroRewindFolder ?? distributionPaths.RetroRewindFolderPath)
        );
        Section(text, "game file", DescribeGameFile);
        Section(text, "storage", DescribeStorage);
        Section(text, "licenses", DescribeLicenses);
        Section(text, "mods", DescribeMods);
        // A problem report is about the setup in use, which is Dolphin unless WiiCompiled mode is on.
        if (source == CrashReportSource.Dolphin || source == CrashReportSource.Problem && !settings.IsRecompModeActive())
            Section(text, "dolphin", DescribeDolphin);
        return text.ToString();
    }

    private void Section(StringBuilder text, string title, Action<StringBuilder> describe)
    {
        text.Append('[').Append(title).Append("]\n");
        var section = new StringBuilder();
        try
        {
            describe(section);
            text.Append(section);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not describe {Section} for a crash report", title);
            text.Append(section).Append("could not be read: ").Append(exception.GetType().Name).Append('\n');
        }
        text.Append('\n');
    }

    /// <summary>A random id kept for this install, so several reports from one player can be told apart from many players.</summary>
    public string InstallId()
    {
        var folder = fileSystem.Path.Combine(applicationData.DirectoryPath, CrashReportCollector.StateFolderName);
        var path = fileSystem.Path.Combine(folder, InstallIdFileName);
        if (fileSystem.File.Exists(path) && Guid.TryParse(fileSystem.File.ReadAllText(path).Trim(), out var existing))
            return existing.ToString("N");

        var id = Guid.NewGuid().ToString("N");
        fileSystem.Directory.CreateDirectory(folder);
        fileSystem.File.WriteAllText(path, id);
        return id;
    }

    /// <summary>Where everything lives, so a mixup between copies or installs shows at a glance.</summary>
    private void DescribePaths(StringBuilder text, string retroRewindFolder)
    {
        text.Append("mode: ").Append(settings.IsRecompModeActive() ? "wiicompiled" : "dolphin").Append('\n');
        AppendPath(text, "Wheel Wizard data", () => applicationData.DirectoryPath);
        AppendPath(text, "Retro Rewind", () => retroRewindFolder);
        AppendPath(text, "saves", () => distributionPaths.SaveFolderPath);
        AppendPath(text, "game file", () => settings.Get<string>(settings.GAME_LOCATION));
        AppendPath(text, "game NAND", () => gameNand.Current.FolderPath);
        AppendPath(text, "Dolphin", () => dolphinPaths.ExecutablePath);
        AppendPath(text, "Dolphin user folder", () => dolphinPaths.UserFolderPath);
        AppendPath(text, "Dolphin NAND", () => dolphinPaths.WiiFolderPath);
        if (settings.IsRecompModeActive())
            AppendPath(text, "WiiCompiled config", () => recompPaths.ConfigFilePath);
    }

    private void AppendPath(StringBuilder text, string name, Func<string?> read)
    {
        text.Append(name).Append(": ");
        try
        {
            var path = read();
            text.Append(string.IsNullOrWhiteSpace(path) ? "not set" : Clean(WithoutHome(path), 260));
        }
        catch (Exception exception)
        {
            text.Append("could not be read: ").Append(exception.GetType().Name);
        }
        text.Append('\n');
    }

    /// <summary>The home folder usually carries the account name, often a real name, so it becomes <c>~</c>.</summary>
    private string WithoutHome(string path)
    {
        var home = runtime.GetFolderPath(System.Environment.SpecialFolder.UserProfile).TrimEnd('/', '\\');
        if (home.Length < 2)
            return path;
        // Windows takes both slashes, so C:/Users/name must match C:\Users\name too.
        var comparable = runtime.IsWindows ? path.Replace('/', '\\') : path;
        if (runtime.IsWindows)
            home = home.Replace('/', '\\');
        var comparison = runtime.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!comparable.StartsWith(home, comparison))
            return path;
        var rest = path[home.Length..];
        return rest.Length == 0 ? "~"
            : rest[0] is '/' or '\\' ? "~" + rest
            : path;
    }

    private void DescribeRetroRewind(StringBuilder text, CrashReportSource source, string folder)
    {
        if (!fileSystem.Directory.Exists(folder))
        {
            text.Append("folder: missing\n");
            return;
        }

        var versionPath = fileSystem.Path.Combine(folder, "version.txt");
        var version = fileSystem.File.Exists(versionPath) ? Clean(fileSystem.File.ReadAllText(versionPath), 32) : "no version.txt";
        text.Append("version: ").Append(version).Append('\n');

        // The Binaries are small and hold Pulsar's code and configs, so a hash shows a stale or edited build.
        var binaries = fileSystem.Path.Combine(folder, "Binaries");
        if (fileSystem.Directory.Exists(binaries))
        {
            foreach (
                var file in fileSystem
                    .DirectoryInfo.New(binaries)
                    .EnumerateFiles()
                    .OrderBy(f => f.Name, StringComparer.Ordinal)
                    .Take(MaxHashedFiles)
            )
                AppendHashed(text, "Binaries/" + file.Name, file);
        }
        else
            text.Append("Binaries: missing\n");

        // Only Dolphin loads Retro Rewind through Riivolution; WiiCompiled never reads the XML.
        var xml = fileSystem.FileInfo.New(distributionPaths.XmlFilePath);
        if (source == CrashReportSource.Dolphin && xml.Exists)
            AppendHashed(text, "riivolution/" + xml.Name, xml);

        // Counting the rest is cheap and still shows a folder that is missing files; Patches has its own list.
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var directory in fileSystem.DirectoryInfo.New(folder).EnumerateDirectories().OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            if (directory.Name is "Binaries" or "Patches" || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;
            long count = 0,
                bytes = 0;
            foreach (var file in directory.EnumerateFiles("*", options))
            {
                count++;
                bytes += file.Length;
            }
            text.Append("folder ")
                .Append(Clean(directory.Name, 64))
                .Append(": ")
                .Append(count)
                .Append(" files, ")
                .Append(bytes)
                .Append(" bytes\n");
        }
    }

    private void AppendHashed(StringBuilder text, string name, IFileInfo file)
    {
        text.Append(Clean(name, 96)).Append(": ").Append(file.Length).Append(" bytes");
        if (file.Length <= MaxHashedBytes)
        {
            using var stream = fileSystem.File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            text.Append(", sha256 ").Append(Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant());
        }
        text.Append('\n');
    }

    private void DescribeGameFile(StringBuilder text)
    {
        var path = settings.Get<string>(settings.GAME_LOCATION);
        if (string.IsNullOrWhiteSpace(path) || !fileSystem.File.Exists(path))
        {
            text.Append("file: missing\n");
            return;
        }

        text.Append("size: ").Append(fileSystem.FileInfo.New(path).Length).Append(" bytes\n");
        var info = discImages.ReadInfo(path);
        if (info.IsFailure)
        {
            // The error can quote the file's path, so it is left out.
            text.Append("header: unreadable\n");
            return;
        }

        var disc = info.Value;
        text.Append("format: ").Append(disc.Format).Append('\n');
        text.Append("game id: ").Append(Clean(disc.GameId, 8)).Append(", revision ").Append(disc.Revision).Append('\n');
        text.Append("internal name: ").Append(Clean(disc.InternalName, 64)).Append('\n');
    }

    /// <summary>Whether each license's Mii can be found; the game cannot draw a license whose Mii is gone.</summary>
    /// <summary>
    /// Which NAND the game reads Miis, ratings and friends from, and for WiiCompiled whether Dolphin's NAND still matches.
    /// Wheel Wizard showing other data than the game almost always means the two read different copies.
    /// </summary>
    private void DescribeStorage(StringBuilder text)
    {
        var nand = gameNand.Current;
        text.Append("game NAND: ")
            .Append(
                nand.Kind switch
                {
                    GameNandKind.Dolphin => "Dolphin's NAND",
                    GameNandKind.WiiCompiledShared => "Dolphin's NAND, shared with WiiCompiled",
                    GameNandKind.WiiCompiledCopy => "WiiCompiled's copy of Dolphin's NAND",
                    _ => "WiiCompiled's private NAND",
                }
            )
            .Append('\n');

        var dolphinNand = nand.Kind is GameNandKind.WiiCompiledCopy or GameNandKind.WiiCompiledPrivate ? dolphinPaths.WiiFolderPath : null;
        foreach (var (name, pathIn) in NandFiles())
        {
            var hash = HashOrNull(pathIn(nand.FolderPath));
            text.Append(name).Append(": ").Append(hash is null ? "missing" : "sha256 " + hash[..16]);
            if (!string.IsNullOrWhiteSpace(dolphinNand))
            {
                var dolphinHash = HashOrNull(pathIn(dolphinNand));
                text.Append(", Dolphin's NAND ")
                    .Append(
                        dolphinHash is null ? "has none"
                        : dolphinHash == hash ? "same"
                        : "differs"
                    );
            }
            text.Append('\n');
        }
    }

    private (string Name, Func<string, string> PathIn)[] NandFiles() =>
        [
            ("Mii database", folder => fileSystem.Path.GetMiiDbFilePath(folder)),
            ("RRRating.pul", folder => fileSystem.Path.GetRrRatingFilePath(folder)),
            ("RRRating.pul (old location)", folder => fileSystem.Path.GetLegacyRrRatingFilePath(folder)),
            ("RRFriend.pul", folder => fileSystem.Path.GetRrFriendFilePath(folder)),
        ];

    private string? HashOrNull(string path)
    {
        if (!fileSystem.File.Exists(path))
            return null;
        using var stream = fileSystem.File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>The rating file the game reads, the same way Wheel Wizard picks it for the license page.</summary>
    private byte[]? ReadRatingFile()
    {
        var folder = gameNand.Current.FolderPath;
        var path = fileSystem.Path.GetRrRatingFilePath(folder);
        if (!fileSystem.File.Exists(path))
            path = fileSystem.Path.GetLegacyRrRatingFilePath(folder);
        return fileSystem.File.Exists(path) ? fileSystem.File.ReadAllBytes(path) : null;
    }

    private void DescribeLicenses(StringBuilder text)
    {
        var databaseChecksum = miiRepository.HasValidChecksum();
        text.Append("Mii database: ")
            .Append(
                databaseChecksum switch
                {
                    null => "missing",
                    true => "checksum ok",
                    false => "checksum BAD",
                }
            )
            .Append('\n');

        // A locked or vanished rating file must not hide the save checks below.
        byte[]? ratingFile = null;
        var ratingUnreadable = false;
        try
        {
            ratingFile = ReadRatingFile();
        }
        catch (Exception)
        {
            ratingUnreadable = true;
        }

        var found = false;
        foreach (var region in Enum.GetValues<MarioKartWiiEnums.Regions>().Where(r => r != MarioKartWiiEnums.Regions.None))
        {
            var gameId = GameRegion.GetGameId(region);
            var path = fileSystem.Path.Combine(distributionPaths.SaveFolderPath, gameId, "rksys.dat");
            if (!fileSystem.File.Exists(path))
                continue;
            found = true;

            var data = fileSystem.File.ReadAllBytes(path);
            text.Append("save ").Append(gameId).Append(": ");
            if (data.Length != RksysSize || Encoding.ASCII.GetString(data, 0, RksysMagic.Length) != RksysMagic)
            {
                text.Append("not a Mario Kart Wii save (").Append(data.Length).Append(" bytes)\n");
                continue;
            }

            var checksumOk = BigEndianBinary.BufferToUint32(data, RksysCrcOffset) == Crc.ComputeCrc32(data, 0, RksysCrcOffset);
            text.Append(checksumOk ? "checksum ok\n" : "checksum BAD\n");
            for (var slot = 0; slot < Licenses; slot++)
            {
                var offset = RksysMagic.Length + slot * RkpdSize;
                text.Append("  license ").Append(slot + 1).Append(": ");
                if (Encoding.ASCII.GetString(data, offset, RkpdMagic.Length) != RkpdMagic)
                {
                    text.Append("empty\n");
                    continue;
                }

                var avatarId = BigEndianBinary.BufferToUint32(data, offset + 0x28);
                var mii = avatarId == 0 ? null : miiDb.GetByAvatarId(avatarId);
                text.Append(
                        mii switch
                        {
                            null => "no Mii set",
                            { IsSuccess: true } => "Mii found",
                            _ => "Mii NOT found (" + Clean(mii.Error.Message, 80) + ")",
                        }
                    )
                    .Append(", save VR ")
                    .Append(BigEndianBinary.BufferToUint16(data, offset + 0xB0))
                    .Append(" BR ")
                    .Append(BigEndianBinary.BufferToUint16(data, offset + 0xB2));

                // Wheel Wizard shows the rating file's VR when it has this license, like the game does.
                var profileId = BigEndianBinary.BufferToUint32(data, offset + 0x5C);
                var rating = ratingFile is null ? null : ratings.ReadRatingFromFile(ratingFile, profileId);
                text.Append(
                        ratingUnreadable ? ", RRRating.pul unreadable"
                        : ratingFile is null ? ", no RRRating.pul"
                        : rating is { } r ? $", RRRating.pul VR {r.vr} BR {r.br}"
                        : ", not in RRRating.pul"
                    )
                    .Append('\n');
            }
        }

        if (!found)
            text.Append("no rksys.dat\n");
    }

    private void DescribeMods(StringBuilder text)
    {
        var all = mods.Mods.ToList();
        var enabled = all.Where(mod => mod.IsEnabled).OrderBy(mod => mod.Priority).ToList();
        text.Append(enabled.Count).Append(" of ").Append(all.Count).Append(" enabled\n");
        foreach (var mod in enabled)
        {
            text.Append("priority ").Append(mod.Priority).Append(": ").Append(Clean(mod.Title, 80));
            if (mod.ModID > 0)
                text.Append(" (GameBanana ").Append(mod.ModID).Append(')');
            text.Append('\n');
        }
    }

    private void DescribeDolphin(StringBuilder text)
    {
        var (status, version) = dolphinVersions.CheckConfiguredDolphin();
        text.Append("version: ").Append(version is null ? "unknown" : Clean(version, 64)).Append(" (").Append(status).Append(")\n");
        text.Append("flatpak: ")
            .Append(dolphinPaths.Layout.IsFlatpakDolphinFilePath(dolphinPaths.ExecutablePath) ? "yes" : "no")
            .Append(", wheel wizard flatpak: ")
            .Append(dolphinPaths.Layout.IsFlatpakSandboxed() ? "yes" : "no")
            .Append('\n');

        var iniPath = fileSystem.Path.Combine(dolphinPaths.ConfigFolderPath, "Dolphin.ini");
        if (!fileSystem.File.Exists(iniPath))
        {
            text.Append("Dolphin.ini: missing\n");
            return;
        }

        var parser = new IniDataParser(
            new IniParserConfiguration
            {
                AllowDuplicateKeys = true,
                AllowDuplicateSections = true,
                OverrideDuplicateKeys = true,
                SkipInvalidLines = true,
            }
        );
        var ini = parser.Parse(fileSystem.File.ReadAllText(iniPath));
        foreach (var (section, key) in DolphinSettings)
        {
            var value = ini.Sections.ContainsSection(section) ? ini[section][key] : null;
            text.Append(key).Append(": ").Append(value is null ? "default" : Clean(value, 32)).Append('\n');
        }
    }

    /// <summary>One line of at most <paramref name="max"/> characters, so a value cannot break the file's layout.</summary>
    private static string Clean(string? value, int max)
    {
        var builder = new StringBuilder();
        foreach (var c in (value ?? "").Trim())
        {
            if (builder.Length == max)
                break;
            builder.Append(char.IsControl(c) ? ' ' : c);
        }
        return builder.ToString();
    }
}
