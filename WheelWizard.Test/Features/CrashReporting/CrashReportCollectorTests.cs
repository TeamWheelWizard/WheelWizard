using System.IO.Abstractions;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.CrashReporting;
using WheelWizard.CustomDistributions;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Recomp;
using WheelWizard.Shared;

namespace WheelWizard.Test.Features.CrashReporting;

public class CrashReportCollectorTests
{
    private const string RunsFolder = "/wiicompiled/Logs";
    private const string ConfigPath = "/wiicompiled/Config.toml";
    private const string CrashPulPath = "/dolphin/Wii/shared2/Pulsar/RetroRewind6/Crash.pul";
    private const string OsReportPath = "/dolphin/Wii/shared2/Pulsar/RetroRewind6/OSReport.txt";
    private const string DolphinPatchesFolder = "/rr/RetroRewind6/Patches";
    private static readonly DateTimeOffset LaunchedAt = new(2026, 12, 12, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void WiiCompiledCrash_MissingConfigKeepsCrashWithUnknownStatus()
    {
        var fixture = new Fixture();
        fixture.Fs.File.Delete(ConfigPath);
        var before = fixture.Collector.SnapshotWiiCompiledRuns();
        fixture.WriteRun("new", "{}", LaunchedAt);

        Assert.Equal(PatchStatus.Unknown, fixture.Collector.FindWiiCompiledCrash(before)?.Patches);
    }

    [Theory]
    [InlineData("[paths]\nretro_rewind_root = '/custom'", PatchStatus.Present)]
    [InlineData("[paths]\nretro_rewind_root = \"../custom\" # user override", PatchStatus.Present)]
    [InlineData("[paths]\nretro_rewind_root = '/empty'", PatchStatus.None)]
    [InlineData("[paths]\nretro_rewind_root = '/missing'", PatchStatus.Unknown)]
    [InlineData("[paths]\nretro_rewind_root = ''", PatchStatus.Unknown)]
    [InlineData("[paths]\nretro_rewind_root = 5", PatchStatus.Unknown)]
    [InlineData("[paths]\nretro_rewind_root = \"/cus\\x74om\"", PatchStatus.Unknown)]
    [InlineData("[paths]\nretro_rewind_root = '/custom'\nretro_rewind_root = '/empty'", PatchStatus.Unknown)]
    [InlineData("[[paths]]\nretro_rewind_root = '/custom'", PatchStatus.Unknown)]
    [InlineData("retro_rewind_root = '/custom'", PatchStatus.Unknown)]
    public void WiiCompiledCrash_UsesTheRootInTheAppliedConfig(string toml, PatchStatus expected)
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/empty");
        fixture.Fs.Directory.CreateDirectory("/custom/Patches");
        fixture.Fs.File.WriteAllText("/custom/Patches/kart.szs", "model");
        fixture.Fs.File.WriteAllText(ConfigPath, toml);

        Assert.Equal(expected, fixture.Collector.SnapshotWiiCompiledRuns().Patches);
    }

    [Fact]
    public void WiiCompiledCrash_UnreadablePatchesDoNotHideTheCrashOrCountAsEmpty()
    {
        var fixture = new Fixture();
        var directory = Substitute.For<IDirectory>();
        directory.EnumerateDirectories(RunsFolder).Returns(Array.Empty<string>());
        directory.Exists("/").Returns(true);
        directory.EnumerateFileSystemEntries("/Patches").Returns(_ => throw new UnauthorizedAccessException());
        var fileSystem = Substitute.For<IFileSystem>();
        fileSystem.Directory.Returns(directory);
        fileSystem.File.Returns(fixture.Fs.File);
        fileSystem.Path.Returns(fixture.Fs.Path);

        var before = fixture.CollectorOver(fileSystem).SnapshotWiiCompiledRuns();
        directory.Received(1).EnumerateFileSystemEntries("/Patches");
        fixture.WriteRun("new", "{}", LaunchedAt);

        Assert.Equal(PatchStatus.Unknown, fixture.Collector.FindWiiCompiledCrash(before)?.Patches);
    }

    [Fact]
    public void WiiCompiledCrash_LinkedPatchFilesCountAsPresent()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/Patches");
        fixture.Fs.File.WriteAllText("/kart.szs", "model");
        fixture.Fs.File.CreateSymbolicLink("/Patches/kart.szs", "/kart.szs");

        Assert.Equal(PatchStatus.Present, fixture.Collector.SnapshotWiiCompiledRuns().Patches);
    }

    [Fact]
    public void WiiCompiledCrash_LinkedDirectoriesDoNotCountAsEmpty()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/Patches");
        fixture.Fs.Directory.CreateDirectory("/models");
        fixture.Fs.Directory.CreateSymbolicLink("/Patches/models", "/models");

        Assert.Equal(PatchStatus.Unknown, fixture.Collector.SnapshotWiiCompiledRuns().Patches);
    }

    [Fact]
    public void WiiCompiledCrash_PartialScanIsUnknownUnlessAFileWasFound()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/Patches" + string.Concat(Enumerable.Repeat("/a", 33)));
        Assert.Equal(PatchStatus.Unknown, fixture.Collector.SnapshotWiiCompiledRuns().Patches);

        fixture.Fs.File.WriteAllText("/Patches/kart.szs", "model");
        Assert.Equal(PatchStatus.Present, fixture.Collector.SnapshotWiiCompiledRuns().Patches);
    }

    [Fact]
    public void WiiCompiledCrash_ReportsPatchPresenceAtLaunchEvenIfFilesChange()
    {
        var fixture = new Fixture();
        Assert.Equal(PatchStatus.None, fixture.Collector.SnapshotWiiCompiledRuns().Patches);
        fixture.Fs.Directory.CreateDirectory("/Patches/models");
        Assert.Equal(PatchStatus.None, fixture.Collector.SnapshotWiiCompiledRuns().Patches);
        fixture.Fs.File.WriteAllText("/Patches/models/kart.szs", "model");
        var before = fixture.Collector.SnapshotWiiCompiledRuns();
        fixture.Fs.File.Delete("/Patches/models/kart.szs");
        fixture.WriteRun("new", "{}", LaunchedAt);

        Assert.Equal(PatchStatus.Present, fixture.Collector.FindWiiCompiledCrash(before)?.Patches);
    }

    [Fact]
    public void WiiCompiledCrash_ListsThePatchFilesByRelativePathAndSize()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/Patches/models");
        fixture.Fs.File.WriteAllText("/Patches/models/kart.szs", "model");
        fixture.Fs.File.WriteAllText("/Patches/1.Common.music.szs", "ab");
        var before = fixture.Collector.SnapshotWiiCompiledRuns();
        fixture.WriteRun("new", "{}", LaunchedAt);

        var list = fixture.Collector.FindWiiCompiledCrash(before)?.Files.Single(file => file.Name == "patches.txt");

        Assert.NotNull(list);
        Assert.Equal(
            "2 file(s) in Patches when this report was made\n1.Common.music.szs\t2\nmodels/kart.szs\t5\n",
            Encoding.UTF8.GetString(list.Content)
        );
    }

    [Fact]
    public void WiiCompiledCrash_WithEmptyPatches_HasNoPatchList()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/Patches/models");
        var before = fixture.Collector.SnapshotWiiCompiledRuns();
        fixture.WriteRun("new", "{}", LaunchedAt);

        Assert.DoesNotContain(fixture.Collector.FindWiiCompiledCrash(before)!.Files, file => file.Name == "patches.txt");
    }

    [Fact]
    public void WiiCompiledCrash_PatchListSaysWhenItIsCut()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/Patches");
        for (var i = 0; i <= CrashReportCollector.MaxListedPatchFiles; i++)
            fixture.Fs.File.WriteAllText($"/Patches/{i:D5}.szs", "");
        var before = fixture.Collector.SnapshotWiiCompiledRuns();
        fixture.WriteRun("new", "{}", LaunchedAt);

        var list = Encoding.UTF8.GetString(
            fixture.Collector.FindWiiCompiledCrash(before)!.Files.Single(file => file.Name == "patches.txt").Content
        );

        Assert.StartsWith(
            $"{CrashReportCollector.MaxListedPatchFiles} file(s) in Patches when this report was made (not the full list",
            list
        );
    }

    [Fact]
    public void DolphinCrash_ListsThePatchFiles()
    {
        var fixture = new Fixture();
        fixture.Collector.TakeNewDolphinCrash();
        fixture.Fs.Directory.CreateDirectory(DolphinPatchesFolder);
        fixture.Fs.File.WriteAllText($"{DolphinPatchesFolder}/Award.szs", "podium");
        fixture.Fs.File.WriteAllBytes(CrashPulPath, CrashPul(2));

        var list = fixture.Collector.TakeNewDolphinCrash()?.Files.Single(file => file.Name == "patches.txt");

        Assert.NotNull(list);
        Assert.Equal("1 file(s) in Patches when this report was made\nAward.szs\t6\n", Encoding.UTF8.GetString(list.Content));
    }

    [Theory]
    [InlineData(3, 3, 1, 32, PatchStatus.Indexed)]
    [InlineData(3, 3, 0, 0, PatchStatus.Disabled)]
    [InlineData(2, 2, 1, 0, PatchStatus.None)]
    [InlineData(3, 3, 0, 1, PatchStatus.Unknown)]
    [InlineData(3, 2, 1, 1, PatchStatus.Unknown)]
    [InlineData(4, 4, 1, 1, PatchStatus.Unknown)]
    public void DolphinCrash_UsesTheDumpForPatchStatus(byte version, byte extra, byte flags, byte count, PatchStatus expected)
    {
        var fixture = new Fixture();
        fixture.Collector.TakeNewDolphinCrash();
        var crash = CrashPul(2);
        Array.Resize(ref crash, 0x448);
        crash[11] = version;
        crash[0x3EB] = extra;
        crash[0x3FF] = flags;
        crash[0x403] = count;
        fixture.Fs.File.WriteAllBytes(CrashPulPath, crash);

        Assert.Equal(expected, fixture.Collector.TakeNewDolphinCrash()?.Patches);
    }

    [Fact]
    public void WiiCompiledCrash_UsesTheRunThatCrashedAfterLaunch_AndLeavesMemoryDumpsOut()
    {
        var fixture = new Fixture();
        fixture.WriteRun("retro_rewind_1_pid1", """{"schema":1,"category":"an old crash"}""", LaunchedAt.AddHours(-1));
        var before = fixture.Collector.SnapshotWiiCompiledRuns();
        var run = fixture.WriteRun(
            "retro_rewind_2_pid2",
            """{"schema":1,"category":"a native crash occurred","details":"Exception 0xC0000005"}""",
            LaunchedAt.AddMinutes(3)
        );
        fixture.Fs.File.WriteAllText($"{run}/crash_seh.txt", "[runtime] fatal log");
        fixture.Fs.File.WriteAllText($"{run}/console.log", "booting\ncrashed");
        fixture.Fs.File.WriteAllBytes($"{run}/mem1.bin", new byte[1024]);
        fixture.Fs.File.WriteAllBytes($"{run}/mem1.bin.mem2", new byte[1024]);
        fixture.Fs.File.WriteAllText("/whwz/logs/log20261212.txt", "wheel wizard log");

        var report = fixture.Collector.FindWiiCompiledCrash(before);

        Assert.NotNull(report);
        Assert.Equal(CrashReportSource.WiiCompiled, report.Source);
        Assert.Equal("a native crash occurred", report.Category);
        Assert.Equal("Exception 0xC0000005", report.Details);
        Assert.Equal("a_native_crash_occurred", report.Reason);
        Assert.Equal(run, report.LocalFolderPath);
        Assert.Equal(
            ["crash_summary.json", "crash_seh.txt", "console.log", "environment.txt", "wheelwizard.log"],
            report.Files.Select(file => file.Name)
        );
        Assert.All(report.Files, file => Assert.False(file.IsBinary));
    }

    [Fact]
    public void WiiCompiledCrash_FromARunBeforeTheLaunch_IsNotPickedUp_EvenWhenItIsSecondsOld()
    {
        var fixture = new Fixture();
        // A relaunch right after a crash: the previous run's summary is newer than any clock slack could tell apart.
        fixture.WriteRun("retro_rewind_1_pid1", """{"schema":1,"category":"an old crash"}""", LaunchedAt.AddSeconds(1));
        var before = fixture.Collector.SnapshotWiiCompiledRuns();
        fixture.Fs.Directory.CreateDirectory($"{RunsFolder}/retro_rewind_2_pid2");

        Assert.Null(fixture.Collector.FindWiiCompiledCrash(before));
    }

    [Fact]
    public void WiiCompiledCrash_WithoutAUsableSnapshot_IsNotPickedUp()
    {
        var fixture = new Fixture();
        fixture.WriteRun("retro_rewind_1_pid1", """{"schema":1,"category":"an old crash"}""", LaunchedAt.AddSeconds(1));

        Assert.Null(fixture.Collector.FindWiiCompiledCrash(WiiCompiledRunSnapshot.Unavailable));
    }

    [Fact]
    public void WiiCompiledCrash_WhenTheRunsFolderCouldNotBeRead_IsNotPickedUpAfterAccessRecovers()
    {
        var fixture = new Fixture();
        fixture.WriteRun("retro_rewind_1_pid1", """{"schema":1,"category":"an old crash"}""", LaunchedAt.AddSeconds(1));
        // Like the real Directory.Exists, a denied folder reads as missing while listing it throws.
        var denied = true;
        var directory = Substitute.For<IDirectory>();
        directory.Exists(Arg.Any<string?>()).Returns(call => !denied && fixture.Fs.Directory.Exists(call.Arg<string?>()));
        directory
            .EnumerateDirectories(Arg.Any<string>())
            .Returns(call =>
                denied ? throw new UnauthorizedAccessException() : fixture.Fs.Directory.EnumerateDirectories(call.Arg<string>())
            );
        var fileSystem = Substitute.For<IFileSystem>();
        fileSystem.Directory.Returns(directory);
        fileSystem.File.Returns(fixture.Fs.File);
        fileSystem.FileInfo.Returns(fixture.Fs.FileInfo);
        fileSystem.Path.Returns(fixture.Fs.Path);
        var collector = fixture.CollectorOver(fileSystem);

        var before = collector.SnapshotWiiCompiledRuns();
        denied = false;

        Assert.False(before.IsAvailable);
        Assert.Null(collector.FindWiiCompiledCrash(before));
    }

    [Fact]
    public void WiiCompiledCrash_FirstRunEver_IsPickedUp()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.Delete(RunsFolder);
        var before = fixture.Collector.SnapshotWiiCompiledRuns();
        fixture.Fs.Directory.CreateDirectory(RunsFolder);
        fixture.WriteRun("retro_rewind_1_pid1", """{"schema":1,"category":"a native crash occurred"}""", LaunchedAt.AddSeconds(5));

        Assert.True(before.IsAvailable);
        Assert.NotNull(fixture.Collector.FindWiiCompiledCrash(before));
    }

    [Fact]
    public void WiiCompiledCrash_KeepsTheEndOfALongConsoleLog()
    {
        var fixture = new Fixture();
        var before = fixture.Collector.SnapshotWiiCompiledRuns();
        var run = fixture.WriteRun("retro_rewind_2_pid2", """{"schema":1,"category":"x"}""", LaunchedAt.AddMinutes(1));
        var log = new StringBuilder();
        while (log.Length < 2 * 1024 * 1024)
            log.Append("a line of console output that keeps going\n");
        log.Append("the last line before the crash\n");
        fixture.Fs.File.WriteAllText($"{run}/console.log", log.ToString());

        var report = fixture.Collector.FindWiiCompiledCrash(before);

        var console = Encoding.UTF8.GetString(Assert.Single(report!.Files, file => file.Name == "console.log").Content);
        Assert.StartsWith("[... ", console);
        Assert.EndsWith("the last line before the crash\n", console);
        Assert.True(console.Length < 800 * 1024);
    }

    [Fact]
    public void WiiCompiledCrash_WithAnUnreadableConsoleLog_IsReportedWithTheOtherFiles()
    {
        var fixture = new Fixture();
        var before = fixture.Collector.SnapshotWiiCompiledRuns();
        var run = fixture.WriteRun("retro_rewind_2_pid2", """{"schema":1,"category":"x"}""", LaunchedAt.AddMinutes(1));
        fixture.Fs.File.WriteAllText($"{run}/crash_seh.txt", "[runtime] fatal log");
        fixture.Fs.File.WriteAllText($"{run}/console.log", "booting");
        fixture.Fs.File.WriteAllText("/whwz/logs/log20261212.txt", "wheel wizard log");

        CrashReport? report;
        using (fixture.Fs.File.Open($"{run}/console.log", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            report = fixture.Collector.FindWiiCompiledCrash(before);

        Assert.NotNull(report);
        Assert.Equal(["crash_summary.json", "crash_seh.txt", "environment.txt", "wheelwizard.log"], report.Files.Select(file => file.Name));
    }

    [Fact]
    public void UnreadableSummary_StillReportsTheCrash()
    {
        var fixture = new Fixture();
        var before = fixture.Collector.SnapshotWiiCompiledRuns();
        fixture.WriteRun("retro_rewind_2_pid2", "{not json", LaunchedAt.AddMinutes(1));

        var report = fixture.Collector.FindWiiCompiledCrash(before);

        Assert.NotNull(report);
        Assert.Equal("a_fatal_error_occurred", report.Reason);
    }

    [Fact]
    public void DolphinCrash_FirstLookOnlyRemembersTheFile()
    {
        var fixture = new Fixture();
        fixture.Fs.File.WriteAllBytes(CrashPulPath, CrashPul(error: 2));

        Assert.Null(fixture.Collector.TakeNewDolphinCrash());
        Assert.True(fixture.Fs.File.Exists("/whwz/crash-reports/dolphin-last-crash.sha256"));
    }

    [Fact]
    public void DolphinCrash_IsOfferedOnceWhenCrashPulChanges()
    {
        var fixture = new Fixture();
        fixture.Fs.File.WriteAllBytes(CrashPulPath, CrashPul(error: 2));
        fixture.Collector.TakeNewDolphinCrash();
        Assert.Null(fixture.Collector.TakeNewDolphinCrash());

        fixture.Fs.File.WriteAllBytes(CrashPulPath, CrashPul(error: 3));
        fixture.Fs.File.WriteAllText(OsReportPath, "OSReport output");
        var report = fixture.Collector.TakeNewDolphinCrash();

        Assert.NotNull(report);
        Assert.Equal(CrashReportSource.Dolphin, report.Source);
        Assert.Equal("os_error_3", report.Reason);
        var crashPul = Assert.Single(report.Files, file => file.Name == "Crash.pul");
        Assert.True(crashPul.IsBinary);
        Assert.Equal(CrashPul(error: 3), crashPul.Content);
        Assert.Contains(report.Files, file => file.Name == "OSReport.txt");
        Assert.Null(fixture.Collector.TakeNewDolphinCrash());
    }

    [Fact]
    public void DolphinCrash_ThatCouldNotBeCollected_IsOfferedOnTheNextLaunch()
    {
        var fixture = new Fixture();
        fixture.Fs.File.WriteAllBytes(CrashPulPath, CrashPul(error: 2));
        fixture.Collector.TakeNewDolphinCrash();
        fixture.Fs.File.WriteAllBytes(CrashPulPath, CrashPul(error: 3));
        fixture.Fs.File.WriteAllText(OsReportPath, "OSReport output");

        using (fixture.Fs.File.Open(OsReportPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Null(fixture.Collector.TakeNewDolphinCrash());

        var report = fixture.Collector.TakeNewDolphinCrash();
        Assert.NotNull(report);
        Assert.Equal("os_error_3", report.Reason);
    }

    [Fact]
    public void DolphinCrash_WithoutOsReport_StillReportsCrashPul()
    {
        var fixture = new Fixture();
        fixture.Fs.File.WriteAllBytes(CrashPulPath, CrashPul(error: 2));
        fixture.Collector.TakeNewDolphinCrash();
        fixture.Fs.File.WriteAllBytes(CrashPulPath, CrashPul(error: 6));

        var report = fixture.Collector.TakeNewDolphinCrash();

        Assert.NotNull(report);
        Assert.Equal(["Crash.pul", "environment.txt"], report.Files.Select(file => file.Name));
    }

    [Fact]
    public void DolphinCrash_WithoutCrashPul_IsNothing()
    {
        var fixture = new Fixture();

        Assert.Null(fixture.Collector.TakeNewDolphinCrash());
        Assert.Null(fixture.Collector.TakeNewDolphinCrash());
    }

    [Fact]
    public void DolphinCrash_FirstEverCrash_IsOffered()
    {
        var fixture = new Fixture();
        Assert.Null(fixture.Collector.TakeNewDolphinCrash());

        fixture.Fs.File.WriteAllBytes(CrashPulPath, CrashPul(error: 2));
        var report = fixture.Collector.TakeNewDolphinCrash();

        Assert.NotNull(report);
        Assert.Equal("os_error_2", report.Reason);
        Assert.Equal(PatchStatus.Unknown, report.Patches);
        Assert.Null(fixture.Collector.TakeNewDolphinCrash());
    }

    [Fact]
    public void WiiCompiledCrash_DescribesTheRetroRewindFolderItRanFrom()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory("/custom/Patches");
        fixture.Fs.File.WriteAllText(ConfigPath, "[paths]\nretro_rewind_root = '/custom'");
        var before = fixture.Collector.SnapshotWiiCompiledRuns();
        fixture.WriteRun("new", "{}", LaunchedAt);

        var report = fixture.Collector.FindWiiCompiledCrash(before);

        Assert.Equal(
            "[install]\nid: test\n",
            Encoding.UTF8.GetString(Assert.Single(report!.Files, f => f.Name == "environment.txt").Content)
        );
        fixture.Environment.Received(1).Describe(CrashReportSource.WiiCompiled, "/custom");
    }

    [Fact]
    public void Crash_WhoseEnvironmentFails_IsStillReported()
    {
        var fixture = new Fixture();
        fixture.Environment.Describe(Arg.Any<CrashReportSource>(), Arg.Any<string?>()).Returns(_ => throw new IOException("busy"));
        fixture.Fs.File.WriteAllBytes(CrashPulPath, CrashPul(error: 2));
        fixture.Collector.TakeNewDolphinCrash();
        fixture.Fs.File.WriteAllBytes(CrashPulPath, CrashPul(error: 6));

        var report = fixture.Collector.TakeNewDolphinCrash();

        Assert.NotNull(report);
        Assert.Equal(["Crash.pul"], report.Files.Select(file => file.Name));
    }

    [Fact]
    public void Problem_CarriesTheUsersWordsAndTheSetup()
    {
        var fixture = new Fixture();
        fixture.Fs.Directory.CreateDirectory(DolphinPatchesFolder);
        fixture.Fs.File.WriteAllText($"{DolphinPatchesFolder}/kart.szs", "x");

        var report = fixture.Collector.CollectProblem(ProblemCategory.Miis, "  my new Mii is missing  " + new string('!', 600), "  ");

        Assert.Equal(CrashReportSource.Problem, report.Source);
        Assert.Equal("miis", report.Reason);
        Assert.Equal(CrashReportCollector.MaxProblemLength, report.Details!.Length);
        Assert.StartsWith("my new Mii is missing", report.Details);
        Assert.Null(report.Contact);
        Assert.Equal(["environment.txt", "patches.txt"], report.Files.Select(file => file.Name));
        fixture.Environment.Received(1).Describe(CrashReportSource.Problem, null);
    }

    [Fact]
    public void OnboardingFailure_CarriesTheErrorAndTheSetup()
    {
        var fixture = new Fixture();
        var error = OperationError.Fail(new IOException("disk full"));

        var report = fixture.Collector.CollectOnboardingFailure(OnboardingFailure.RetroRewind, error);

        Assert.Equal(CrashReportSource.Setup, report.Source);
        Assert.Equal("onboarding_retro_rewind", report.Reason);
        Assert.Equal("disk full", report.Category);
        Assert.Contains("IOException", report.Details);
        Assert.Equal(["environment.txt"], report.Files.Select(file => file.Name));
        fixture.Environment.Received(1).Describe(CrashReportSource.Setup, null);
    }

    [Theory]
    [InlineData("a native crash occurred", "a_native_crash_occurred")]
    [InlineData("Missing translated function", "missing_translated_function")]
    [InlineData("  --  ", "crash")]
    [InlineData("the game exited with an error status (code 3)!", "the_game_exited_with_an_error_status_code_3")]
    public void ToReason_MakesAnIntakeSafeSlug(string category, string expected) =>
        Assert.Equal(expected, CrashReportCollector.ToReason(category));

    [Fact]
    public void ToReason_IsCappedAt48Characters() => Assert.Equal(48, CrashReportCollector.ToReason(new string('a', 100)).Length);

    private static byte[] CrashPul(uint error)
    {
        var bytes = new byte[0x200];
        "PULD"u8.CopyTo(bytes);
        bytes[11] = 3; // file version
        bytes[12] = (byte)(error >> 24);
        bytes[13] = (byte)(error >> 16);
        bytes[14] = (byte)(error >> 8);
        bytes[15] = (byte)error;
        return bytes;
    }

    private sealed class Fixture
    {
        private readonly IRecompPaths _recompPaths = Substitute.For<IRecompPaths>();
        private readonly IDolphinPaths _dolphinPaths = Substitute.For<IDolphinPaths>();
        private readonly IApplicationDataLocation _applicationData = Substitute.For<IApplicationDataLocation>();
        private readonly ICustomDistributionPaths _distributionPaths = Substitute.For<ICustomDistributionPaths>();
        public ICrashReportEnvironment Environment { get; } = Substitute.For<ICrashReportEnvironment>();

        public MockFileSystem Fs { get; } = new(options => options.SimulatingOperatingSystem(SimulationMode.Linux));
        public CrashReportCollector Collector { get; }

        public Fixture()
        {
            Fs.Directory.CreateDirectory(RunsFolder);
            Fs.Directory.CreateDirectory("/dolphin/Wii/shared2/Pulsar/RetroRewind6");
            Fs.Directory.CreateDirectory("/whwz/logs");
            _recompPaths.ConfigFilePath.Returns(ConfigPath);
            Fs.File.WriteAllText(ConfigPath, "[paths]\nretro_rewind_root = '/'");
            _dolphinPaths.WiiFolderPath.Returns("/dolphin/Wii");
            _applicationData.DirectoryPath.Returns("/whwz");
            _distributionPaths.PatchesFolderPath.Returns(DolphinPatchesFolder);
            Environment.Describe(Arg.Any<CrashReportSource>(), Arg.Any<string?>()).Returns("[install]\nid: test\n");
            Collector = CollectorOver(Fs);
        }

        public CrashReportCollector CollectorOver(IFileSystem fileSystem) =>
            new(
                fileSystem,
                _recompPaths,
                _dolphinPaths,
                _distributionPaths,
                _applicationData,
                Environment,
                NullLogger<CrashReportCollector>.Instance
            );

        public string WriteRun(string name, string summary, DateTimeOffset writtenAt)
        {
            var folder = $"{RunsFolder}/{name}";
            Fs.Directory.CreateDirectory(folder);
            Fs.File.WriteAllText($"{folder}/crash_summary.json", summary);
            Fs.File.SetLastWriteTimeUtc($"{folder}/crash_summary.json", writtenAt.UtcDateTime);
            return folder;
        }
    }
}
