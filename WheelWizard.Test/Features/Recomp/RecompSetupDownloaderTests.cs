using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.Recomp;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Test.Features.Recomp;

public class RecompSetupDownloaderTests
{
    [Theory]
    [InlineData("timeout")]
    [InlineData("http")]
    [InlineData("unexpected cancellation")]
    public async Task OnlyDownloadTimeoutsReturnAWarning(string reason)
    {
        Exception failure = reason switch
        {
            "timeout" => new TaskCanceledException("Timed out", new TimeoutException()),
            "http" => new HttpRequestException("Bad response"),
            _ => new OperationCanceledException(),
        };
        using var client = new HttpClient(new FailingHandler(failure));
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(RecompSetupDownloader.HttpClientName).Returns(client);
        var files = new MockFileSystem();
        var destination = files.Path.GetFullPath("setup.exe");
        var downloader = new RecompSetupDownloader(factory, files, NullLogger<RecompSetupDownloader>.Instance);

        var result = await downloader.DownloadAsync("https://example.test/setup", destination);

        Assert.True(result.IsFailure);
        if (reason == "timeout")
            Assert.Equal(MessageTranslation.Warning_RecompDownloadTimeout, result.Error.MessageTranslation);
        else
            Assert.Null(result.Error.MessageTranslation);
    }

    [Fact]
    public async Task CallerCancellationStillPropagates()
    {
        using var client = new HttpClient(new FailingHandler(new OperationCanceledException()));
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(RecompSetupDownloader.HttpClientName).Returns(client);
        var files = new MockFileSystem();
        var downloader = new RecompSetupDownloader(factory, files, NullLogger<RecompSetupDownloader>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () =>
                downloader.DownloadAsync(
                    "https://example.test/setup",
                    files.Path.GetFullPath("setup.exe"),
                    cancellationToken: new CancellationToken(true)
                )
        );
    }

    private sealed class FailingHandler(Exception failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(failure);
    }
}
