using System.IO.Abstractions;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.CrashReporting;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Recomp;

namespace WheelWizard.Test.Features.CrashReporting;

public class CrashReportCollectorTests
{
    private const string RunsFolder = "/wiicompiled/Logs";
    private const string CrashPulPath = "/dolphin/Wii/shared2/Pulsar/RetroRewind6/Crash.pul";
    private const string OsReportPath = "/dolphin/Wii/shared2/Pulsar/RetroRewind6/OSReport.txt";
    private static readonly DateTimeOffset LaunchedAt = new(2026, 12, 12, 20, 0, 0, TimeSpan.Zero);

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
        Assert.Equal(["crash_summary.json", "crash_seh.txt", "console.log", "wheelwizard.log"], report.Files.Select(file => file.Name));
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
        Assert.Equal(["crash_summary.json", "crash_seh.txt", "wheelwizard.log"], report.Files.Select(file => file.Name));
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
        Assert.Equal(["Crash.pul"], report.Files.Select(file => file.Name));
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
        Assert.Null(fixture.Collector.TakeNewDolphinCrash());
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

        public MockFileSystem Fs { get; } = new(options => options.SimulatingOperatingSystem(SimulationMode.Linux));
        public CrashReportCollector Collector { get; }

        public Fixture()
        {
            Fs.Directory.CreateDirectory(RunsFolder);
            Fs.Directory.CreateDirectory("/dolphin/Wii/shared2/Pulsar/RetroRewind6");
            Fs.Directory.CreateDirectory("/whwz/logs");
            _recompPaths.ConfigFilePath.Returns("/wiicompiled/Config.toml");
            _dolphinPaths.WiiFolderPath.Returns("/dolphin/Wii");
            _applicationData.DirectoryPath.Returns("/whwz");
            Collector = CollectorOver(Fs);
        }

        public CrashReportCollector CollectorOver(IFileSystem fileSystem) =>
            new(fileSystem, _recompPaths, _dolphinPaths, _applicationData, NullLogger<CrashReportCollector>.Instance);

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
