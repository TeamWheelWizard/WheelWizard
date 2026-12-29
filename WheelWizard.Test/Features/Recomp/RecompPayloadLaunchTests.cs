using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.GitHub;
using WheelWizard.Recomp;
using WheelWizard.Recomp.Domain;
using WheelWizard.Shared;
using WheelWizard.Shared.Platform;

namespace WheelWizard.Test.Features.Recomp;

public class RecompPayloadLaunchTests
{
    [Theory]
    [InlineData(true, "RMCP01", "RMCPD00")]
    [InlineData(false, "RMCE01", "RMCED00")]
    [InlineData(true, "RMCJ01", "RMCJD00")]
    public async Task EachPlayChecksTheInstalledRegionAndRepairsOnlyChangedBytes(bool windows, string disc, string game)
    {
        var fixture = new Fixture(windows, disc, game);
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsSuccess);
        Assert.Equal(0, fixture.Repairs);
        Assert.True((await fixture.Service.LaunchAsync()).IsSuccess);

        fixture.Served[^1]++;
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsSuccess);
        Assert.Equal(1, fixture.Repairs);
        Assert.True((await fixture.Service.LaunchAsync()).IsSuccess);
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsSuccess);
        Assert.Equal(1, fixture.Repairs);
        Assert.Equal(4, fixture.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SuccessfulSetupUsingOldBytesCannotAuthorizeLaunch(bool windows)
    {
        var fixture = new Fixture(windows) { UseCachedPayload = true };
        fixture.Served[^1]++;
        var result = await fixture.Service.ReconcileForLaunchAsync();
        Assert.True(result.IsFailure);
        Assert.Contains("Retro-WFC", result.Error.Message);
        Assert.Equal(1, fixture.Repairs);
        Assert.True((await fixture.Service.LaunchAsync()).IsFailure);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnreachableServiceAllowsInstalledGameButDoesNotCacheTheOutage(bool windows)
    {
        var fixture = new Fixture(windows) { Unreachable = true };
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsSuccess);
        Assert.True((await fixture.Service.LaunchAsync()).IsSuccess);
        Assert.Equal(0, fixture.Repairs);
        fixture.Unreachable = false;
        fixture.Served[^1]++;
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsSuccess);
        Assert.Equal(1, fixture.Repairs);
    }

    [Theory]
    [InlineData("0.9.5", "/workspace/generated", "/install")]
    [InlineData("0.9.6", "/install", "/workspace/generated")]
    public async Task PlayUsesTheCacheForTheInstalledSetupVersion(string version, string cacheRoot, string staleRoot)
    {
        var fixture = new Fixture(false, version: version, cacheRoot: cacheRoot);
        fixture.WriteState(null);
        fixture.WritePayload(staleRoot);
        fixture.Served[^1]++;

        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsSuccess);
        Assert.True((await fixture.Service.LaunchAsync()).IsSuccess);
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsSuccess);
        Assert.True((await fixture.Service.LaunchAsync()).IsSuccess);
        Assert.Equal(1, fixture.Repairs);
    }

    [Fact]
    public async Task AnEarlierBuildOrMissingRecordCannotVouchForTheSharedInstallation()
    {
        var fixture = new Fixture(false);
        fixture.WriteState(null);
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsSuccess);
        Assert.Equal(1, fixture.Repairs);
        fixture.WriteBackend("another build");
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsSuccess);
        Assert.Equal(2, fixture.Repairs);
    }

    [Fact]
    public async Task CancellationIsNotAnOutage()
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = new Fixture(true) { OnRequest = cancellation.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fixture.Service.ReconcileForLaunchAsync(cancellationToken: cancellation.Token)
        );
        Assert.True((await fixture.Service.LaunchAsync()).IsFailure);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangedInstallationInvalidatesTheLaunch(bool windows)
    {
        var fixture = new Fixture(windows);
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsSuccess);
        if (windows)
            fixture.WriteState(new string('0', 64));
        else
            fixture.WriteBackend("other build");
        Assert.True((await fixture.Service.LaunchAsync()).IsFailure);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlayPreservesAnOfflineOnlyInstallation(bool windows)
    {
        var fixture = new Fixture(windows);
        fixture.WriteState(null, skipped: true);
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsSuccess);
        Assert.True((await fixture.Service.LaunchAsync()).IsSuccess);
        Assert.Equal(0, fixture.Requests);
        Assert.Equal(0, fixture.Repairs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASecondRolloutDuringSetupRequiresAnotherUpdate(bool windows)
    {
        var fixture = new Fixture(windows);
        fixture.Served[^1]++;
        fixture.OnRequest = () =>
        {
            if (fixture.Requests == 2)
                fixture.Served[^1]++;
        };
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsFailure);
        Assert.True((await fixture.Service.LaunchAsync()).IsFailure);
    }

    [Fact]
    public async Task AnOutageDuringRepairDoesNotEraseAKnownMismatch()
    {
        var fixture = new Fixture(true) { UseCachedPayload = true };
        fixture.Served[^1]++;
        fixture.OnRequest = () => fixture.Unreachable = fixture.Requests > 1;
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsFailure);
        Assert.True((await fixture.Service.LaunchAsync()).IsFailure);
    }

    [Fact]
    public async Task MissingDiscHeaderCannotSelectTheWrongPayload()
    {
        var fixture = new Fixture(true, "RMC");
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsFailure);
        Assert.Equal(0, fixture.Requests);
    }

    [Fact]
    public async Task AnErrorPageDoesNotTriggerARebuild()
    {
        var fixture = new Fixture(true);
        fixture.Served[0] = 0;
        Assert.True((await fixture.Service.ReconcileForLaunchAsync()).IsSuccess);
        Assert.Equal(0, fixture.Repairs);
    }

    private sealed class Fixture : HttpMessageHandler, IRecompProcessRunner
    {
        private const string Root = "/install";
        private readonly string _version;
        private readonly string _cacheRoot;
        private readonly MockFileSystem _files = new(options => options.SimulatingOperatingSystem(SimulationMode.Linux));
        private readonly string _game;
        private readonly string _statePath;
        private readonly bool _windows;
        public IRecompInstallService Service { get; }
        public byte[] Served { get; } = new byte[1024];
        public int Repairs { get; private set; }
        public int Requests { get; private set; }
        public bool UseCachedPayload { get; init; }
        public bool Unreachable { get; set; }
        public Action? OnRequest { get; set; }

        public Fixture(
            bool windows,
            string disc = "RMCP01",
            string game = "RMCPD00",
            string version = "0.9.15",
            string cacheRoot = Root
        )
        {
            _version = version;
            _cacheRoot = cacheRoot;
            _windows = windows;
            _game = game;
            "WWFC/Payload"u8.CopyTo(Served);
            BinaryPrimitives.WriteInt32BigEndian(Served.AsSpan(12), Served.Length);
            Encoding.ASCII.GetBytes(game, Served.AsSpan(0x138));
            _statePath = windows ? Root + "/install-state.json" : "/ww/install-state.json";
            var environment = Substitute.For<IRecompEnvironment>();
            environment.InstallFolderPath.Returns(Root);
            environment.InstalledSetupFilePath.Returns("/ww/setup");
            environment.InstallStateFilePath.Returns(_statePath);
            environment.BackendStateFilePath.Returns(Root + "/install-state.json");
            environment.RetroRewindFolderPath.Returns("/rr");
            var hosts = new RecompSetupHostAcquirer(
                this,
                Substitute.For<IRecompSetupDownloader>(),
                Substitute.For<IGitHubSingletonService>(),
                _files,
                NullLogger<RecompSetupHostAcquirer>.Instance
            );
            var factory = Substitute.For<IHttpClientFactory>();
            factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(this, disposeHandler: false));
            var probe = new RecompRetroWfcPayloadProbe(factory, NullLogger<RecompRetroWfcPayloadProbe>.Instance);
            Service = windows
                ? new RecompInstallService(environment, this, hosts, probe, _files, NullLogger<RecompInstallService>.Instance)
                : new RecompLinuxInstallService(
                    environment,
                    this,
                    hosts,
                    new RecompLinuxProductInspector(_files, NullLogger<RecompLinuxProductInspector>.Instance),
                    probe,
                    _files,
                    NullLogger<RecompLinuxInstallService>.Instance,
                    Substitute.For<IRuntimeEnvironment>()
                );
            Write("/ww/setup", "host");
            Write((windows ? Root + "/GameAssets" : "/workspace/Assets") + "/DATA/sys/boot.bin", disc);
            WriteState(Convert.ToHexStringLower(SHA256.HashData(Served)));
            if (!windows)
            {
                WriteBackend("initial");
                Write("/rr/Binaries/Code.pul", "code");
                Write("/base/game", "base");
                Write("/retro/game", "retro");
                Write(
                    "/retro/local-build.json",
                    JsonSerializer.Serialize(new { CodePulSha256 = Convert.ToHexString(SHA256.HashData("code"u8)) })
                );
                WritePayload(_cacheRoot);
            }
        }

        public void WriteState(string? hash, bool skipped = false) =>
            Write(
                _statePath,
                JsonSerializer.Serialize(
                    new RecompInstallState
                    {
                        SchemaVersion = 1,
                        SetupVersion = _version,
                        InstallDir = Root,
                        RetroRewindInstalled = true,
                        RetroWfcPayloadMode = skipped ? "skipped" : "downloaded",
                        RetroWfcPayloadSha256 = hash,
                        RetroWfcPayloadBuiltUtc = _windows ? null : "initial",
                    }
                )
            );

        public void WriteBackend(string built) =>
            Write(
                Root + "/install-state.json",
                JsonSerializer.Serialize(
                    new
                    {
                        Workspace = "/workspace",
                        Products = new[]
                        {
                            new
                            {
                                Profile = "base",
                                InstallDirectory = "/base",
                                ExecutableName = "game",
                                BuiltUtc = built,
                            },
                            new
                            {
                                Profile = "retro-rewind",
                                InstallDirectory = "/retro",
                                ExecutableName = "game",
                                BuiltUtc = built,
                            },
                        },
                    }
                )
            );

        private void Write(string path, string text)
        {
            _files.Directory.CreateDirectory(_files.Path.GetDirectoryName(path)!);
            _files.File.WriteAllText(path, text);
        }

        public void WritePayload(string cacheRoot)
        {
            var folder = cacheRoot + "/retro-wfc-payload/binary";
            _files.Directory.CreateDirectory(folder);
            _files.File.WriteAllBytes($"{folder}/payload.{_game}.bin", Served.ToArray());
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal($"https://rwfc.net/api/wfc/payload?g={_game}", request.RequestUri?.AbsoluteUri);
            Assert.True(request.Headers.CacheControl?.NoCache);
            OnRequest?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new HttpResponseMessage(Unreachable ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Served),
                }
            );
        }

        public Task<OperationResult<int>> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            Action<string>? onStandardOutputLine,
            CancellationToken cancellationToken = default
        )
        {
            if (arguments.Contains("--version"))
                onStandardOutputLine!(_version);
            else if (arguments.Contains("--check-products"))
                onStandardOutputLine!(
                    """{"type":"products","setupVersion":"0.9.15","installDir":"/install","rebuildRequired":false,"base":{"status":"current","detail":""},"retroRewind":{"status":"current","detail":""}}"""
                );
            else if (arguments.Contains(_windows ? "--repair-products" : "install"))
            {
                Repairs++;
                Assert.Contains("--download-retro-wfc-payload", arguments);
                if (!_windows)
                    WriteBackend($"repair {Repairs}");
                if (!UseCachedPayload)
                {
                    if (_windows)
                        WriteState(Convert.ToHexStringLower(SHA256.HashData(Served)));
                    else
                        WritePayload(_cacheRoot);
                }
                onStandardOutputLine!($$"""{"type":"result","success":true,"version":"{{_version}}","installDir":"/install"}""");
            }
            else
                Assert.Contains(_windows ? "--launch-retro" : "launch-retro", arguments);
            return Task.FromResult<OperationResult<int>>(0);
        }
    }
}
