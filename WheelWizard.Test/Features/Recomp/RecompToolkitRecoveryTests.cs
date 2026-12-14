using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.GitHub;
using WheelWizard.GitHub.Domain;
using WheelWizard.Recomp;
using WheelWizard.Recomp.Domain;
using WheelWizard.Shared;

namespace WheelWizard.Test.Features.Recomp;

public class RecompToolkitRecoveryTests
{
    [Fact]
    public async Task Install_AppliesTheReleaseAgain_WhenTheRepairCannotUseTheToolkit()
    {
        var fixture = new Fixture(RecompSetupResultEvent.ToolkitIntegrityCode);

        var result = await fixture.Service.InstallAsync();

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(1, fixture.Runner.Count("--repair-products"));
        Assert.Equal(1, fixture.Runner.Count("--silent"));
        Assert.Equal(fixture.CachedSetup, fixture.Runner.SilentSetup);
    }

    [Fact]
    public async Task Install_ReportsCompletionOnlyAfterTheRecheck()
    {
        var fixture = new Fixture(RecompSetupResultEvent.ToolkitIntegrityCode);
        var reports = new List<RecompInstallProgress>();

        var result = await fixture.Service.InstallAsync(new SynchronousProgress(reports.Add));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Single(reports, report => report.Percent == 100);
        Assert.Equal(100, reports[^1].Percent);
    }

    private sealed class SynchronousProgress(Action<RecompInstallProgress> report) : IProgress<RecompInstallProgress>
    {
        public void Report(RecompInstallProgress value) => report(value);
    }

    [Fact]
    public async Task Install_ReportsAFailedReleaseSetup_WithoutTryingAgain()
    {
        var fixture = new Fixture(RecompSetupResultEvent.ToolkitIntegrityCode, silentSucceeds: false);

        var result = await fixture.Service.InstallAsync();

        Assert.True(result.IsFailure);
        Assert.Equal("The release setup failed.", result.Error.Message);
        Assert.Equal(1, fixture.Runner.Count("--repair-products"));
        Assert.Equal(1, fixture.Runner.Count("--silent"));
    }

    [Fact]
    public async Task Install_ReportsOtherRepairFailures_WithoutApplyingTheRelease()
    {
        var fixture = new Fixture(code: null);

        var result = await fixture.Service.InstallAsync();

        Assert.True(result.IsFailure);
        Assert.Equal("The repair failed.", result.Error.Message);
        Assert.Equal(0, fixture.Runner.Count("--silent"));
    }

    [Fact]
    public async Task Launch_NeverAppliesTheRelease()
    {
        var fixture = new Fixture(RecompSetupResultEvent.ToolkitIntegrityCode);

        var result = await fixture.Service.ReconcileForLaunchAsync();

        Assert.True(result.IsFailure);
        Assert.Equal(0, fixture.Runner.Count("--silent"));
    }

    [Fact]
    public void Parser_ReadsTheFailureCode()
    {
        var parsed = Assert.IsType<RecompSetupResultEvent>(
            RecompSetupOutputParser.Parse("""{"type":"result","success":false,"error":"e","code":"toolkit-integrity"}""")
        );
        Assert.True(parsed.NeedsReleaseSetup);

        var plain = Assert.IsType<RecompSetupResultEvent>(
            RecompSetupOutputParser.Parse("""{"type":"result","success":false,"error":"e"}""")
        );
        Assert.False(plain.NeedsReleaseSetup);
    }

    private sealed class Fixture
    {
        private const string Tag = "v0.9.10";
        private const string Install = "/ww/Recomp/Install";
        private const string Cache = "/ww/Recomp/Cache";

        public MockFileSystem FileSystem { get; } = new(options => options.SimulatingOperatingSystem(SimulationMode.Linux));
        public FakeRunner Runner { get; }
        public RecompInstallService Service { get; }
        public string CachedSetup { get; } = Cache + "/" + RecompPlatform.CachedSetupFileName(Tag);

        public Fixture(string? code, bool silentSucceeds = true)
        {
            var host = Install + "/WiiCompiled-Setup.exe";
            Runner = new FakeRunner(Install, code, silentSucceeds);

            var environment = Substitute.For<IRecompEnvironment>();
            environment.GameFilePath.Returns("/games/mkw.iso");
            environment.InstallFolderPath.Returns(Install);
            environment.InstalledSetupFilePath.Returns(host);
            environment.InstallStateFilePath.Returns(Install + "/install-state.json");
            environment.CacheFolderPath.Returns(Cache);
            environment.RetroRewindFolderPath.Returns("/rr");

            var gitHub = Substitute.For<IGitHubSingletonService>();
            gitHub
                .GetReleasesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>())
                .Returns(
                    Task.FromResult<OperationResult<List<GithubRelease>>>(
                        new List<GithubRelease>
                        {
                            new()
                            {
                                TagName = Tag,
                                Assets =
                                [
                                    new() { Name = RecompPlatform.ReleaseAssetName, BrowserDownloadUrl = "https://example.invalid/setup" },
                                ],
                            },
                        }
                    )
                );
            var probe = Substitute.For<IRecompRetroWfcPayloadProbe>();
            probe.IsReachableAsync(Arg.Any<CancellationToken>()).Returns(true);

            var hosts = new RecompSetupHostAcquirer(
                Runner,
                Substitute.For<IRecompSetupDownloader>(),
                gitHub,
                FileSystem,
                NullLogger<RecompSetupHostAcquirer>.Instance
            );
            Service = new RecompInstallService(environment, Runner, hosts, probe, FileSystem, NullLogger<RecompInstallService>.Instance);

            Write("/games/mkw.iso", "disc");
            Write(host, "installed setup");
            Write(CachedSetup, "release setup");
            Write(
                Install + "/install-state.json",
                JsonSerializer.Serialize(
                    new RecompInstallState
                    {
                        SchemaVersion = 1,
                        SetupVersion = Tag,
                        InstallDir = Install,
                        RetroRewindInstalled = true,
                        RetroWfcPayloadMode = "downloaded",
                    }
                )
            );
        }

        private void Write(string path, string content)
        {
            FileSystem.Directory.CreateDirectory(FileSystem.Path.GetDirectoryName(path)!);
            FileSystem.File.WriteAllText(path, content);
        }
    }

    /// <summary>Answers like a setup whose installed toolkit fails its integrity check until the release is applied.</summary>
    private sealed class FakeRunner(string installDir, string? repairFailureCode, bool silentSucceeds) : IRecompProcessRunner
    {
        private readonly List<IReadOnlyList<string>> _calls = [];
        private bool _healed;

        public string? SilentSetup { get; private set; }

        public int Count(string argument) => _calls.Count(arguments => arguments.Contains(argument));

        public Task<OperationResult<int>> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            Action<string>? onStandardOutputLine,
            CancellationToken cancellationToken = default
        )
        {
            _calls.Add(arguments);
            void Emit(object value) => onStandardOutputLine?.Invoke(JsonSerializer.Serialize(value));

            if (arguments.Contains("--version"))
            {
                onStandardOutputLine?.Invoke("0.9.10");
                return Exit(0);
            }

            if (arguments.Contains("--check-products"))
            {
                Emit(
                    new
                    {
                        type = "products",
                        setupVersion = "0.9.10",
                        installDir,
                        rebuildRequired = false,
                        @base = _healed
                            ? new { status = "current", detail = "" }
                            : new { status = "blocked", detail = "The toolkit is missing or incomplete." },
                        retroRewind = new { status = "current", detail = "" },
                    }
                );
                return Exit(_healed ? 0 : 2);
            }

            if (arguments.Contains("--repair-products"))
            {
                Emit(
                    repairFailureCode is null
                        ? new
                        {
                            type = "result",
                            success = false,
                            error = "The repair failed.",
                        }
                        : (object)
                            new
                            {
                                type = "result",
                                success = false,
                                error = "The repair failed.",
                                code = repairFailureCode,
                            }
                );
                return Exit(1);
            }

            if (arguments.Contains("--silent"))
            {
                SilentSetup = fileName;
                if (!silentSucceeds)
                {
                    Emit(
                        new
                        {
                            type = "result",
                            success = false,
                            error = "The release setup failed.",
                        }
                    );
                    return Exit(1);
                }

                _healed = true;
                Emit(
                    new
                    {
                        type = "result",
                        success = true,
                        version = "0.9.10",
                        installDir,
                    }
                );
                return Exit(0);
            }

            return Exit(1);
        }

        private static Task<OperationResult<int>> Exit(int code) => Task.FromResult<OperationResult<int>>(code);
    }
}
