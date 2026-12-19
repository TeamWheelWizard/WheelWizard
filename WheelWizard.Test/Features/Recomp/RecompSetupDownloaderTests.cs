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

    [Theory]
    [InlineData("resume")]
    [InlineData("changed")]
    [InlineData("no tag")]
    [InlineData("invalid range")]
    public async Task InterruptedResponsesOnlyResumeMatchingDownloads(string scenario)
    {
        using var handler = new InterruptedHandler(scenario);
        using var client = new HttpClient(handler);
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(RecompSetupDownloader.HttpClientName).Returns(client);
        var files = new MockFileSystem();
        var destination = files.Path.GetFullPath("setup.exe");
        var downloader = new RecompSetupDownloader(factory, files, NullLogger<RecompSetupDownloader>.Instance);

        var result = await downloader.DownloadAsync("https://example.test/setup", destination);

        Assert.True(result.IsSuccess);
        byte[] expected = scenario == "resume" ? [1, 2, 3, 4] : [5, 6, 7, 8];
        Assert.Equal(expected, files.File.ReadAllBytes(destination));
        Assert.False(files.File.Exists(destination + ".part"));
    }

    private sealed class InterruptedHandler(string scenario) : HttpMessageHandler
    {
        private int _requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage();
            response.Headers.ETag = new("\"v1\"");
            if (++_requests == 1)
            {
                if (scenario == "no tag")
                    response.Headers.ETag = null;
                response.Content = new ByteArrayContent([1, 2]);
                response.Content.Headers.ContentLength = 4;
            }
            else if (scenario == "no tag" || _requests == 3)
            {
                Assert.Null(request.Headers.Range);
                response.Content = new ByteArrayContent([5, 6, 7, 8]);
            }
            else
            {
                Assert.Equal("bytes=2-", request.Headers.Range?.ToString());
                Assert.Equal("\"v1\"", request.Headers.IfRange?.ToString());
                response.StatusCode = System.Net.HttpStatusCode.PartialContent;
                response.Content = new ByteArrayContent([3, 4]);
                response.Content.Headers.ContentRange = new(scenario == "invalid range" ? 1 : 2, 3, 4);
                if (scenario == "changed")
                    response.Headers.ETag = new("\"v2\"");
            }
            return Task.FromResult(response);
        }
    }

    private sealed class FailingHandler(Exception failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(failure);
    }
}
