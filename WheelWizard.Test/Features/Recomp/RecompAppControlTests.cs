using System.ComponentModel;
using Microsoft.Extensions.Logging.Abstractions;
using Semver;
using Testably.Abstractions.Testing;
using WheelWizard.GitHub;
using WheelWizard.Recomp;
using WheelWizard.Recomp.Domain;
using WheelWizard.Shared;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Test.Features.Recomp;

public class RecompAppControlTests
{
    [Fact]
    public async Task CooperativeExitPreservesTheSetupWarning()
    {
        if (OperatingSystem.IsWindows())
            return;

        var script = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.AppImage");
        try
        {
            await File.WriteAllTextAsync(
                script,
                "#!/bin/sh\ntrap 'exit 1' TERM\necho 'local-build.sh: error: The C compiler cannot link a test program.' >&2\necho ready\nsleep 3\nexit 1\n"
            );
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            using var cancel = new CancellationTokenSource();
            var runner = new RecompProcessRunner(NullLogger<RecompProcessRunner>.Instance);
            var result = await runner.RunAsync(script, ["install"], null, _ => cancel.Cancel(), cancel.Token);

            Assert.True(cancel.IsCancellationRequested);
            Assert.True(result.IsFailure);
            Assert.Equal(MessageTranslation.Warning_RecompLinuxTools, result.Error.MessageTranslation);
        }
        finally
        {
            File.Delete(script);
        }
    }

    [Theory]
    [InlineData("--silent", "System.ComponentModel.Win32Exception (4551): blocked", true)]
    [InlineData("--repair-products", "System.ComponentModel.Win32Exception (1260): blocked", true)]
    [InlineData("--silent", " ---> System.ComponentModel.Win32Exception (4551): blocked", true)]
    [InlineData("--verify-inputs", " ---> System.ComponentModel.Win32Exception (1260): blocked", true)]
    [InlineData("--silent", " ---> System.ComponentModel.Win32Exception (4552): blocked", false)]
    [InlineData("--silent", "System.ComponentModel.Win32Exception (4552): blocked", false)]
    [InlineData("--launch", "System.ComponentModel.Win32Exception (4551): blocked", false)]
    public void OnlySetupPolicyBlocksAreWarnings(string command, string line, bool expected)
    {
        var warning = RecompProcessRunner.SetupWarning("Windows", "setup.exe", [command], line);
        Assert.Equal(expected, warning == MessageTranslation.Warning_RecompBlockedByAppControl);
    }

    [Theory]
    [InlineData("app-control-blocked", MessageTranslation.Warning_RecompBlockedByAppControl)]
    [InlineData("disk-full", MessageTranslation.Warning_NotEnoughDiskSpace)]
    public void SetupFailureCodesPreserveWarning(string code, MessageTranslation warning)
    {
        var failure = new RecompSetupResultEvent(false, null, null, "failed", code);
        Assert.Equal(warning, failure.ToError().MessageTranslation);
    }

    [Fact]
    public void MissingBuildToolsGivePlatformSpecificGuidance()
    {
        const string line = "local-build.sh: error: The C compiler cannot link a test program.";
        Assert.Equal(
            MessageTranslation.Warning_RecompLinuxTools,
            RecompProcessRunner.SetupWarning("Arch", "setup.AppImage", ["install"], line)
        );
        Assert.Equal(
            MessageTranslation.Warning_RecompSteamOs,
            RecompProcessRunner.SetupWarning("SteamOS", "setup.AppImage", ["install"], line)
        );
        Assert.Null(RecompProcessRunner.SetupWarning("Arch", "setup.AppImage", ["launch"], line));
        Assert.Equal(
            MessageTranslation.Warning_RecompMacTools,
            RecompProcessRunner.SetupWarning("macOS", "setup.run", ["install"], "fatal error: 'Foundation/NSCoder.h' file not found")
        );
    }

    [Theory]
    [InlineData("wiicompiled-setup: Xcode Command Line Tools are required to compile WiiCompiled.")]
    [InlineData("local-build-macos.command: could not resolve the macOS SDK")]
    [InlineData("local-build-macos.command: Apple clang++ not found")]
    public void MacBuildPrerequisitesAreNotReportable(string line) =>
        Assert.Equal(MessageTranslation.Warning_RecompMacTools, RecompProcessRunner.SetupWarning("macOS", "setup.run", ["install"], line));

    [Theory]
    [InlineData("Disc assets are still in use. Close the game or wait for setup to finish, then retry.")]
    [InlineData("Mario Kart Wii is still running (RetroRewind.exe). Close the game, then retry the update.")]
    public void RunningGameReturnsBusyWarning(string message) =>
        Assert.Equal(
            MessageTranslation.Warning_RecompInstallationBusy,
            new RecompSetupResultEvent(false, null, null, message, null).ToError().MessageTranslation
        );

    private const string CacheFolder = "/ww/Recomp/Cache";

    [Theory]
    [InlineData(4551, true)]
    [InlineData(1260, true)]
    [InlineData(5, false)]
    [InlineData(193, false)]
    public void BlockedStart_IsRecognisedByItsErrorCode(int code, bool blocked) =>
        Assert.Equal(blocked, RecompProcessRunner.IsBlockedByApplicationControl(new Win32Exception(code)));

    [Fact]
    public async Task BlockedDownloadedSetup_ReportsTheBlockAndKeepsTheSetup()
    {
        var fixture = new Fixture();
        fixture
            .Runner.RunAsync(default!, default!, default, default, default)
            .ReturnsForAnyArgs(Task.FromResult<OperationResult<int>>(Blocked()));

        var result = await fixture.Hosts.EnsureSetupDownloadedAsync(fixture.Release, CacheFolder, null, CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(MessageTranslation.Warning_RecompBlockedByAppControl, result.Error.MessageTranslation);
        Assert.True(fixture.FileSystem.File.Exists(fixture.SetupPath));
    }

    [Fact]
    public async Task BlockedCachedSetup_IsNotDownloadedAgain()
    {
        var fixture = new Fixture();
        fixture.FileSystem.Directory.CreateDirectory(CacheFolder);
        fixture.FileSystem.File.WriteAllText(fixture.SetupPath, "setup");
        fixture
            .Runner.RunAsync(default!, default!, default, default, default)
            .ReturnsForAnyArgs(Task.FromResult<OperationResult<int>>(Blocked()));

        var result = await fixture.Hosts.EnsureSetupDownloadedAsync(fixture.Release, CacheFolder, null, CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(MessageTranslation.Warning_RecompBlockedByAppControl, result.Error!.MessageTranslation);
        await fixture.Downloader.DidNotReceiveWithAnyArgs().DownloadAsync(default!, default!, default, default);
        Assert.True(fixture.FileSystem.File.Exists(fixture.SetupPath));
    }

    [Fact]
    public async Task DownloadedSetupThatCannotStart_SaysWhy()
    {
        var fixture = new Fixture();
        fixture
            .Runner.RunAsync(default!, default!, default, default, default)
            .ReturnsForAnyArgs(Task.FromResult<OperationResult<int>>(Fail("The file is not a valid application.")));

        var result = await fixture.Hosts.EnsureSetupDownloadedAsync(fixture.Release, CacheFolder, null, CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Null(result.Error.MessageTranslation);
        Assert.Equal(
            "The downloaded WiiCompiled setup did not report release v0.9.12. The file is not a valid application.",
            result.Error.Message
        );
        Assert.False(fixture.FileSystem.File.Exists(fixture.SetupPath));
    }

    private static OperationError Blocked() =>
        new()
        {
            Message = "blocked",
            Exception = new Win32Exception(4551),
            MessageTranslation = MessageTranslation.Warning_RecompBlockedByAppControl,
        };

    private sealed class Fixture
    {
        public MockFileSystem FileSystem { get; } = new();
        public IRecompProcessRunner Runner { get; } = Substitute.For<IRecompProcessRunner>();
        public IRecompSetupDownloader Downloader { get; } = Substitute.For<IRecompSetupDownloader>();
        public RecompRelease Release { get; } = new("v0.9.12", SemVersion.Parse("0.9.12"), "https://example.com/setup");
        public RecompSetupHostAcquirer Hosts { get; }
        public string SetupPath => FileSystem.Path.Combine(CacheFolder, RecompPlatform.CachedSetupFileName(Release.TagName));

        public Fixture()
        {
            Downloader
                .DownloadAsync(default!, default!, default, default)
                .ReturnsForAnyArgs(call =>
                {
                    var path = call.ArgAt<string>(1);
                    FileSystem.Directory.CreateDirectory(FileSystem.Path.GetDirectoryName(path)!);
                    FileSystem.File.WriteAllText(path, "setup");
                    return Task.FromResult(Ok());
                });
            Hosts = new(
                Runner,
                Downloader,
                Substitute.For<IGitHubSingletonService>(),
                FileSystem,
                NullLogger<RecompSetupHostAcquirer>.Instance
            );
        }
    }
}
