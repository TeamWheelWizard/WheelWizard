using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Refit;
using Testably.Abstractions.Testing;
using WheelWizard.GitHub;
using WheelWizard.GitHub.Domain;
using WheelWizard.Recomp;
using WheelWizard.Recomp.Domain;
using WheelWizard.Shared;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Test.Features.Recomp;

public class RecompToolkitRecoveryTests
{
    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "rate limit exceeded", null, true)]
    [InlineData(HttpStatusCode.Forbidden, "Forbidden", "0", true)]
    [InlineData(HttpStatusCode.Forbidden, "Forbidden", "15", true, """{"message":"You have exceeded a secondary rate limit."}""")]
    [InlineData(HttpStatusCode.TooManyRequests, null, null, true)]
    [InlineData(HttpStatusCode.Forbidden, "Forbidden", "15", false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null, "0", false)]
    public async Task Install_ExplainsRateLimitsWhenNoHostCanRepair(
        HttpStatusCode status,
        string? reason,
        string? remaining,
        bool rateLimited,
        string? body = null
    )
    {
        var fixture = new Fixture(code: null);
        fixture.FileSystem.File.Delete("/ww/Recomp/Install/WiiCompiled-Setup.exe");
        await fixture.FailReleaseLookupAsync(status, reason, remaining, body);

        var result = await fixture.Service.InstallAsync();

        Assert.True(result.IsFailure);
        if (rateLimited)
        {
            Assert.Contains("GitHub's request limit", result.Error.Message);
            Assert.Contains("try again later", result.Error.Message);
        }
        else
            Assert.Equal("Could not verify a current WiiCompiled setup release or installed repair host.", result.Error.Message);
    }

    [Fact]
    public async Task Install_StillUsesTheInstalledHostWhenRateLimited()
    {
        var fixture = new Fixture(code: null);
        await fixture.FailReleaseLookupAsync(HttpStatusCode.TooManyRequests, null, null);

        var result = await fixture.Service.InstallAsync();

        Assert.True(result.IsFailure);
        Assert.StartsWith("GitHub's request limit prevented Wheel Wizard from checking for WiiCompiled updates", result.Error.Message);
        Assert.Contains("the installed version v0.9.10, which failed: The repair failed.", result.Error.Message);
        Assert.EndsWith("Please try again later.", result.Error.Message);
        Assert.Equal(1, fixture.Runner.Count("--repair-products"));
    }

    [Fact]
    public async Task Install_SaysTheInstalledHostRanWhenGitHubIsUnreachable()
    {
        var fixture = new Fixture(code: null);
        fixture.FailReleaseLookup(new HttpRequestException("No such host is known. (api.github.com:443)"));

        var result = await fixture.Service.InstallAsync();

        Assert.True(result.IsFailure);
        Assert.Equal(
            "Wheel Wizard could not check for WiiCompiled updates, so it used the installed version v0.9.10, which failed: The repair failed. Check your internet connection and try again.",
            result.Error.Message
        );
        Assert.Equal(1, fixture.Runner.Count("--repair-products"));
        Assert.Equal(0, fixture.Runner.Count("--silent"));
    }

    [Fact]
    public void InstalledHostFailure_LeavesALowSpaceWarningAlone()
    {
        const string warning =
            "Not enough free space on D:\\. Local recompilation needs approximately 16.0 GiB free, but only 5.2 GiB is available.";

        var error = new RecompSetupResultEvent(false, null, null, warning, "disk-full").ToError();
        Assert.Null(error.MessageTranslation);
        var explained = RecompSetupHostAcquirer.ExplainInstalledHostFailure(
            error,
            new OperationError { Message = "Could not verify a current WiiCompiled setup release or installed repair host." },
            "0.9.10"
        );

        Assert.Equal(warning, explained.Message);
        Assert.True(RecompSetupHostAcquirer.IsSetupSpaceWarning(explained.Message));
    }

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
        Assert.Equal(1, fixture.Runner.Count("--repair-products"));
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

    [Fact]
    public async Task ProductCheckPreservesDiskWarning()
    {
        var fixture = new Fixture(code: null);
        fixture.Runner.CheckDiskFull = true;
        var result = await fixture.Service.CheckProductsAsync();
        Assert.True(result.IsFailure);
        Assert.Equal(MessageTranslation.Warning_NotEnoughDiskSpace, result.Error.MessageTranslation);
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
        private readonly IGitHubSingletonService _gitHub = Substitute.For<IGitHubSingletonService>();

        public async Task FailReleaseLookupAsync(HttpStatusCode status, string? reason, string? remaining, string? body = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/");
            using var response = new HttpResponseMessage(status) { ReasonPhrase = reason };
            if (body is not null)
                response.Content = new StringContent(body);
            if (remaining is not null)
                response.Headers.Add("X-RateLimit-Remaining", remaining);
            var error = await ApiException.Create(request, request.Method, response, new RefitSettings());
            _gitHub
                .GetReleasesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>())
                .Returns(Task.FromResult<OperationResult<List<GithubRelease>>>(error));
        }

        public void FailReleaseLookup(Exception exception) =>
            _gitHub
                .GetReleasesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>())
                .Returns(Task.FromResult<OperationResult<List<GithubRelease>>>(exception));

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

            _gitHub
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
                _gitHub,
                FileSystem,
                NullLogger<RecompSetupHostAcquirer>.Instance
            );
            Service = new RecompInstallService(environment, Runner, hosts, probe, FileSystem, NullLogger<RecompInstallService>.Instance);

            Write("/games/mkw.iso", "disc");
            Write(Install + "/GameAssets/DATA/sys/boot.bin", "RMCP01");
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

        public bool CheckDiskFull { get; set; }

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
                if (CheckDiskFull)
                {
                    Emit(
                        new
                        {
                            type = "result",
                            success = false,
                            error = "full",
                            code = "disk-full",
                        }
                    );
                    return Exit(1);
                }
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
