using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.GitHub;
using WheelWizard.Recomp;
using WheelWizard.Recomp.Domain;
using WheelWizard.Shared;
using WheelWizard.Shared.Platform;

namespace WheelWizard.Test.Features.Recomp;

public class RecompUninstallTests
{
    [Theory]
    [InlineData("error")]
    [InlineData("nonzero")]
    [InlineData("cancelled-result")]
    [InlineData("cancelled-throw")]
    [InlineData("cancelled-after-success")]
    public async Task Linux_BackendFailureOrCancellation_KeepsAllFrontendFiles_AndReleasesGate(string outcome)
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        var recovered = false;
        fixture
            .Runner.RunAsync(
                Arg.Any<string>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string?>(),
                Arg.Any<Action<string>?>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(_ =>
            {
                if (recovered)
                {
                    // Like the real setup: its uninstall removes only the games it built.
                    fixture.FileSystem.Directory.Delete(fixture.Backend + "/Install", true);
                    return Task.FromResult(Ok(0));
                }
                if (outcome.StartsWith("cancelled"))
                    cancellation.Cancel();
                if (outcome == "cancelled-throw")
                    throw new OperationCanceledException(cancellation.Token);
                return Task.FromResult<OperationResult<int>>(
                    outcome switch
                    {
                        "nonzero" => Ok(7),
                        "cancelled-after-success" => Ok(0),
                        _ => Fail("backend refused uninstall"),
                    }
                );
            });
        var files = fixture.Snapshot();

        if (outcome is "cancelled-throw" or "cancelled-after-success")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service.UninstallAsync(cancellation.Token));
        else
            Assert.True((await fixture.Service.UninstallAsync(cancellation.Token)).IsFailure);

        fixture.AssertFiles(files);
        Assert.False(fixture.Service.OperationInFlight);
        recovered = true;
        Assert.True((await fixture.Service.UninstallAsync()).IsSuccess);
        Assert.False(fixture.FileSystem.File.Exists(fixture.Host));
        Assert.Equal("private save", fixture.FileSystem.File.ReadAllText(fixture.Backend + "/NAND/title/save"));
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, false, true)]
    public async Task Uninstall_KeepsSharedBackendAndNand_WithOrWithoutStandaloneOrManagedHost(
        bool mac,
        bool standalone,
        bool missingHost,
        bool bundled
    )
    {
        // Linux used to delete ~/.local/share/WiiCompiled outright, taking a standalone install's saves with it.
        using var fixture = new Fixture(mac: mac, bundled: bundled);
        var sharedFiles = fixture
            .Snapshot(fixture.Backend)
            .Where(pair =>
                !pair.Key.StartsWith(fixture.Backend + "/Install/", StringComparison.Ordinal)
                && pair.Key != fixture.Backend + "/install-state.json"
            )
            .Concat(fixture.Snapshot(fixture.NandCopy))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        var standaloneApp = mac
            ? "/Applications/WiiCompiled.app/Contents/MacOS/WiiCompiled"
            : "/home/user/Applications/WiiCompiled.AppImage";
        if (standalone)
            fixture.Write(standaloneApp, "standalone runtime");
        if (missingHost)
            fixture.FileSystem.File.Delete(fixture.Host);
        Assert.True(fixture.Service.PreservesSharedDataOnUninstall);
        Assert.Equal(!missingHost, fixture.Service.IsInstalled);

        fixture
            .Runner.RunAsync(
                Arg.Any<string>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string?>(),
                Arg.Any<Action<string>?>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(_ =>
            {
                fixture.FileSystem.Directory.Delete(fixture.Backend + "/Install/Base", true);
                fixture.FileSystem.Directory.Delete(fixture.Backend + "/Install/RetroRewind", true);
                fixture.Write(fixture.Backend + "/install-state.json", """{"SchemaVersion":1,"Products":[]}""");
                return Task.FromResult(Ok(0));
            });
        var result = await fixture.Service.UninstallAsync();
        if (missingHost)
        {
            Assert.True(result.IsFailure);
            fixture.AssertFiles(sharedFiles);
            return;
        }
        Assert.True(result.IsSuccess);
        await fixture
            .Runner.Received(1)
            .RunAsync(
                fixture.Host,
                Arg.Is<IReadOnlyList<string>>(args => args.SequenceEqual(new[] { "uninstall" })),
                null,
                null,
                CancellationToken.None
            );
        fixture.AssertFiles(sharedFiles);
        Assert.Equal(standalone, fixture.FileSystem.File.Exists(standaloneApp));
        // A bundled (Flatpak extension) host belongs to the sandbox and is never deleted.
        Assert.Equal(bundled, fixture.FileSystem.File.Exists(fixture.Host));
        if (!bundled)
            Assert.False(fixture.FileSystem.Directory.Exists(fixture.HostFolder));
        Assert.False(fixture.FileSystem.Directory.Exists(fixture.Cache));
        Assert.False(fixture.FileSystem.File.Exists(fixture.State));
        Assert.False(fixture.FileSystem.Directory.Exists(fixture.Backend + "/Install/Base"));
        Assert.False(fixture.FileSystem.Directory.Exists(fixture.Backend + "/Install/RetroRewind"));
        Assert.False(fixture.Service.IsInstalled);
        fixture.AssertRetroRewind();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledBeforeUninstall_KeepsFiles_AndDoesNotStartBackend(bool mac)
    {
        using var fixture = new Fixture(mac: mac);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var files = fixture.Snapshot();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service.UninstallAsync(cancellation.Token));

        fixture.AssertFiles(files);
        Assert.Empty(fixture.Runner.ReceivedCalls());
        Assert.False(fixture.Service.OperationInFlight);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(true, "not json")]
    [InlineData(true, """{"Products":[]}""")]
    [InlineData(true, """{"Products":[{"Profile":"base","InstallDirectory":"/Applications"}]}""")]
    [InlineData(false, null)]
    [InlineData(false, """{"Products":[]}""")]
    public async Task KeepsRecoveryFiles_WhenRecordsCannotIdentifyManagedProducts(bool mac, string? contents)
    {
        using var fixture = new Fixture(mac: mac);
        var path = fixture.Backend + "/install-state.json";
        if (contents is null)
            fixture.FileSystem.File.Delete(path);
        else
            fixture.Write(path, contents);
        var files = fixture.Snapshot();
        Assert.True((await fixture.Service.UninstallAsync()).IsFailure);
        Assert.Empty(fixture.Runner.ReceivedCalls());
        fixture.AssertFiles(files);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeepsRecoveryFiles_WhenBackendLeavesGamesBehind(bool mac)
    {
        using var fixture = new Fixture(mac: mac);
        fixture
            .Runner.RunAsync(
                Arg.Any<string>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<string?>(),
                Arg.Any<Action<string>?>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(Task.FromResult(Ok(0)));
        var files = fixture.Snapshot();
        Assert.True((await fixture.Service.UninstallAsync()).IsFailure);
        fixture.AssertFiles(files);
    }

    [Fact]
    public async Task Windows_Success_StillRemovesPortableInstallationAndUserData()
    {
        using var fixture = new Fixture(windows: true);
        Assert.False(fixture.Service.PreservesSharedDataOnUninstall);

        Assert.True((await fixture.Service.UninstallAsync()).IsSuccess);

        Assert.False(fixture.FileSystem.Directory.Exists(fixture.Backend));
        Assert.False(fixture.FileSystem.Directory.Exists(fixture.UserData));
        Assert.False(fixture.FileSystem.Directory.Exists(fixture.Cache));
        Assert.False(fixture.FileSystem.Directory.Exists(fixture.NandCopy));
        Assert.False(fixture.FileSystem.File.Exists(fixture.Marker));
        Assert.Empty(fixture.Runner.ReceivedCalls());
        fixture.AssertRetroRewind();
    }

    private sealed class Fixture : IDisposable
    {
        public MockFileSystem FileSystem { get; } = new(options => options.SimulatingOperatingSystem(SimulationMode.Linux));
        public IRecompProcessRunner Runner { get; } = Substitute.For<IRecompProcessRunner>();
        public IRecompInstallService Service { get; }
        public string Backend => "/support/WiiCompiled";
        public string HostFolder { get; }
        public string Host { get; }
        public string State { get; }
        public string Cache => "/ww/Recomp/Cache";
        public string NandCopy => "/ww/Recomp/Nand";
        public string UserData => "/ww/Recomp/UserData";
        public string Marker => "/ww/Recomp/portable.txt";

        public Fixture(bool mac = false, bool bundled = false, bool windows = false)
        {
            HostFolder =
                windows ? Backend
                : bundled ? "/app/extensions/backends/wiicompiled/bin"
                : "/ww/Recomp/Install";
            State = (windows ? Backend : "/ww/Recomp/Install") + "/install-state.json";
            Host =
                HostFolder
                + (
                    bundled ? "/wiicompiled-setup"
                    : mac ? "/WiiCompiled-Setup-macos.run"
                    : windows ? "/WiiCompiled-Setup.exe"
                    : "/WiiCompiled-Setup.AppImage"
                );
            var environment = Substitute.For<IRecompEnvironment>();
            environment.InstallFolderPath.Returns(Backend);
            environment.UserDataFolderPath.Returns(windows ? UserData : Backend);
            environment.InstalledSetupFilePath.Returns(Host);
            environment.InstallStateFilePath.Returns(State);
            environment.BackendStateFilePath.Returns(Backend + "/install-state.json");
            environment.CacheFolderPath.Returns(Cache);
            environment.NandCopyFolderPath.Returns(NandCopy);
            environment.PortableMarkerFilePath.Returns(Marker);
            var runtime = Substitute.For<IRuntimeEnvironment>();
            runtime.IsMacOS.Returns(mac);
            runtime.IsLinux.Returns(!mac && !windows);
            runtime.IsWindows.Returns(windows);
            var hosts = new RecompSetupHostAcquirer(
                Runner,
                Substitute.For<IRecompSetupDownloader>(),
                Substitute.For<IGitHubSingletonService>(),
                FileSystem,
                NullLogger<RecompSetupHostAcquirer>.Instance
            );
            var probe = Substitute.For<IRecompRetroWfcPayloadProbe>();
            Service = windows
                ? new RecompInstallService(environment, Runner, hosts, probe, FileSystem, NullLogger<RecompInstallService>.Instance)
                : new RecompLinuxInstallService(
                    environment,
                    Runner,
                    hosts,
                    new RecompLinuxProductInspector(FileSystem, NullLogger<RecompLinuxProductInspector>.Instance),
                    probe,
                    FileSystem,
                    NullLogger<RecompLinuxInstallService>.Instance,
                    runtime
                );
            Write(Host, "setup host");
            Write(
                State,
                JsonSerializer.Serialize(
                    new RecompInstallState
                    {
                        SchemaVersion = 1,
                        SetupVersion = "0.3.0",
                        InstallDir = Backend,
                    }
                )
            );
            Write(Cache + "/setup", "cached setup");
            Write(NandCopy + "/title/save", "copied save");
            Write(Backend + "/BuildWorkspace/disc", "extracted assets");
            Write(Backend + "/Products/Base/game", "base product");
            Write(Backend + "/Products/RetroRewind/game", "retro product");
            Write(Backend + "/Config.toml", "[paths]\nnand_root = '/ww/Recomp/Nand'");
            Write(Backend + "/NAND/title/save", "private save");
            Write(Backend + "/Install/Base/WiiCompiled.app/Contents/MacOS/WiiCompiled", "managed base");
            Write(Backend + "/Install/RetroRewind/RetroRewind.app/Contents/MacOS/RetroRewind", "managed retro");
            Write(
                Backend + "/install-state.json",
                JsonSerializer.Serialize(
                    new
                    {
                        SchemaVersion = 1,
                        Products = new[]
                        {
                            new
                            {
                                Profile = "base",
                                InstallDirectory = Backend + "/Install/Base",
                                ExecutableName = "WiiCompiled.app/Contents/MacOS/WiiCompiled",
                            },
                            new
                            {
                                Profile = "retro-rewind",
                                InstallDirectory = Backend + "/Install/RetroRewind",
                                ExecutableName = "RetroRewind.app/Contents/MacOS/RetroRewind",
                            },
                        },
                    }
                )
            );
            if (windows)
            {
                Write(UserData + "/NAND/title/save", "private save");
                Write(Marker, "");
            }
            Write("/ww/RetroRewind6/Binaries/Code.pul", "shared mod");
            SetBackendSuccess();
        }

        private void SetBackendSuccess() =>
            Runner
                .RunAsync(
                    Arg.Any<string>(),
                    Arg.Any<IReadOnlyList<string>>(),
                    Arg.Any<string?>(),
                    Arg.Any<Action<string>?>(),
                    Arg.Any<CancellationToken>()
                )
                .Returns(Task.FromResult(Ok(0)));

        public void Write(string path, string content)
        {
            FileSystem.Directory.CreateDirectory(FileSystem.Path.GetDirectoryName(path)!);
            FileSystem.File.WriteAllText(path, content);
        }

        public Dictionary<string, string> Snapshot(string root = "/") =>
            FileSystem
                .Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, path => FileSystem.File.ReadAllText(path));

        public void AssertFiles(Dictionary<string, string> files)
        {
            foreach (var (path, content) in files)
            {
                Assert.True(FileSystem.File.Exists(path), path);
                Assert.Equal(content, FileSystem.File.ReadAllText(path));
            }
        }

        public void AssertRetroRewind() => Assert.Equal("shared mod", FileSystem.File.ReadAllText("/ww/RetroRewind6/Binaries/Code.pul"));

        public void Dispose() => Service.Dispose();
    }
}
