using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.Shared.Downloads;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Test.Shared.Downloads;

public sealed class DownloadServiceTests
{
    private readonly MockFileSystem _files = new();
    private readonly string _destination = Path.GetFullPath("downloads/archive.zip");

    [Fact]
    public async Task DiskFullIsAWarningAndPreservesExistingFiles()
    {
        _files.Directory.CreateDirectory(Path.GetDirectoryName(_destination)!);
        _files.File.WriteAllBytes(_destination, [9]);
        var service = Create((_, _) => throw new IOException("disk", unchecked((int)0x80070070)));
        var result = await service.DownloadAsync("https://example.test/file", _destination, true);

        Assert.True(result.IsFailure);
        Assert.NotNull(result.Error.MessageTranslation);
        Assert.Equal(new byte[] { 9 }, _files.File.ReadAllBytes(_destination));
    }

    [Fact]
    public async Task HeaderTimeoutIsNotReportable()
    {
        var service = Create((_, _) => throw new TaskCanceledException("timeout", new TimeoutException()));
        var result = await service.DownloadAsync("https://example.test/file", _destination, true);
        Assert.True(result.IsFailure);
        Assert.Equal(MessageTranslation.Warning_DownloadInterrupted, result.Error.MessageTranslation);
    }

    [Fact]
    public async Task TruncatedResponsesCannotReplaceTheDestination()
    {
        _files.Directory.CreateDirectory(Path.GetDirectoryName(_destination)!);
        _files.File.WriteAllBytes(_destination, [9]);
        var attempts = 0;
        var service = Create(
            (_, _) =>
            {
                attempts++;
                var response = Response([1]);
                response.Content.Headers.ContentLength = 2;
                return Task.FromResult(response);
            }
        );
        var result = await service.DownloadAsync("https://example.test/file", _destination, true);
        Assert.True(attempts > 1);
        Assert.True(result.IsFailure);
        Assert.Equal(MessageTranslation.Warning_DownloadInterrupted, result.Error.MessageTranslation);
        Assert.Equal(new byte[] { 9 }, _files.File.ReadAllBytes(_destination));
        Assert.Single(_files.Directory.GetFiles(Path.GetDirectoryName(_destination)!));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TlsReadFailureIsRetriedAsAnInterruption(int failures)
    {
        var attempts = 0;
        var error = new IOException(
            "The decryption operation failed, see inner exception.",
            new Win32Exception(unchecked((int)0x80090330))
        );
        var service = Create((_, _) => Task.FromResult(++attempts <= failures ? FailingResponse(error) : Response([4])));

        var result = await service.DownloadAsync("https://example.test/file", _destination, true);

        Assert.Equal(2, attempts);
        Assert.Equal(failures == 1, result.IsSuccess);
        if (result.IsFailure)
            Assert.Equal(MessageTranslation.Warning_DownloadInterrupted, result.Error.MessageTranslation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalFileErrorsAreNotInterruptions(bool wrapsWin32Error)
    {
        var attempts = 0;
        var error = new IOException("file in use", wrapsWin32Error ? new Win32Exception(32) : null);
        var service = Create(
            (_, _) =>
            {
                attempts++;
                return Task.FromResult(FailingResponse(error));
            }
        );

        var result = await service.DownloadAsync("https://example.test/file", _destination, true);

        Assert.Equal(1, attempts);
        Assert.Null(result.Error!.MessageTranslation);
        Assert.Same(error, result.Error.Exception);
    }

    [Fact]
    public async Task Download_UsesExactPathAndReportsBytes()
    {
        var progress = new List<DownloadProgress>();
        var service = Create((_, _) => Task.FromResult(Response([1, 2, 3])));
        var result = await service.DownloadAsync("https://example.test/file", _destination, true, new Reporter(progress.Add));

        Assert.True(result.IsSuccess);
        Assert.Equal(_destination, result.Value);
        Assert.Equal(new byte[] { 1, 2, 3 }, _files.File.ReadAllBytes(result.Value));
        Assert.Equal(3, progress[^1].BytesReceived);
        Assert.Equal(100, progress[^1].Percentage);
        Assert.Single(_files.Directory.GetFiles(Path.GetDirectoryName(_destination)!));
    }

    [Fact]
    public async Task Download_RetriesHttpFailure_ThenSucceeds()
    {
        var attempts = 0;
        var service = Create(
            (_, _) => Task.FromResult(++attempts == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Response([4]))
        );

        var result = await service.DownloadAsync("https://example.test/file", _destination, true);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, attempts);
        Assert.Equal(new byte[] { 4 }, _files.File.ReadAllBytes(_destination));
    }

    [Fact]
    public async Task Download_FailurePreservesExistingDestination()
    {
        _files.Directory.CreateDirectory(Path.GetDirectoryName(_destination)!);
        _files.File.WriteAllBytes(_destination, [9]);
        var attempts = 0;
        var service = Create(
            (_, _) =>
            {
                attempts++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
        );

        var result = await service.DownloadAsync("https://example.test/file", _destination, true);

        Assert.True(result.IsFailure);
        Assert.Equal(2, attempts);
        Assert.Equal(new byte[] { 9 }, _files.File.ReadAllBytes(_destination));
        Assert.Single(_files.Directory.GetFiles(Path.GetDirectoryName(_destination)!));
    }

    [Fact]
    public async Task Download_CancellationPreservesExistingDestinationAndDoesNotRetry()
    {
        _files.Directory.CreateDirectory(Path.GetDirectoryName(_destination)!);
        _files.File.WriteAllBytes(_destination, [9]);
        using var cancellation = new CancellationTokenSource();
        var attempts = 0;
        var service = Create(
            (_, token) =>
            {
                attempts++;
                cancellation.Cancel();
                return Task.FromCanceled<HttpResponseMessage>(token);
            }
        );

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.DownloadAsync("https://example.test/file", _destination, true, cancellationToken: cancellation.Token)
        );

        Assert.Equal(1, attempts);
        Assert.Equal(new byte[] { 9 }, _files.File.ReadAllBytes(_destination));
        Assert.Single(_files.Directory.GetFiles(Path.GetDirectoryName(_destination)!));
    }

    [Fact]
    public async Task Download_ResolvesServerFilenameAndRedirectExtension()
    {
        var service = Create(
            (_, _) =>
            {
                var response = Response([1]);
                response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = "release" };
                response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://cdn.example.test/release.7z");
                return Task.FromResult(response);
            }
        );

        var result = await service.DownloadAsync("https://example.test/file", _destination);

        Assert.True(result.IsSuccess);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(_destination)!, "release.7z"), result.Value);
    }

    [Fact]
    public async Task Download_DiscardsServerDirectoriesAndStaysInsideDestinationFolder()
    {
        var service = Create(
            (_, _) =>
            {
                var response = Response([1]);
                response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
                {
                    FileName = "../outside.zip",
                };
                return Task.FromResult(response);
            }
        );

        var result = await service.DownloadAsync("https://example.test/file", _destination);

        Assert.True(result.IsSuccess);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(_destination)!, "outside.zip"), result.Value);
        Assert.False(_files.File.Exists(Path.GetFullPath("outside.zip")));
    }

    [Fact]
    public async Task Download_CancellationDuringWriteRemovesPartialFile()
    {
        _files.Directory.CreateDirectory(Path.GetDirectoryName(_destination)!);
        _files.File.WriteAllBytes(_destination, [9]);
        using var cancellation = new CancellationTokenSource();
        var service = Create((_, _) => Task.FromResult(Response(new byte[20000])));
        var progress = new Reporter(value =>
        {
            if (value.BytesReceived > 0)
                cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.DownloadAsync("https://example.test/file", _destination, true, progress, cancellation.Token)
        );

        Assert.Equal(new byte[] { 9 }, _files.File.ReadAllBytes(_destination));
        Assert.Single(_files.Directory.GetFiles(Path.GetDirectoryName(_destination)!));
    }

    private DownloadService Create(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(DownloadService.ClientName).Returns(_ => new HttpClient(new Handler(send)));
        return new(
            factory,
            _files,
            System.TimeProvider.System,
            new DownloadOptions(2, TimeSpan.Zero),
            NullLogger<DownloadService>.Instance
        );
    }

    private static HttpResponseMessage Response(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static HttpResponseMessage FailingResponse(Exception error)
    {
        var stream = Substitute.For<Stream>();
        stream.CanRead.Returns(true);
        stream.ReadAsync(Arg.Any<Memory<byte>>(), Arg.Any<CancellationToken>()).Returns(_ => ValueTask.FromException<int>(error));
        return new(HttpStatusCode.OK) { Content = new StreamContent(stream) };
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private sealed class Reporter(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}
