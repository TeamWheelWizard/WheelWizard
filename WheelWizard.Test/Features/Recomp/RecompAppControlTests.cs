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
