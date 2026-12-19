using System.IO.Abstractions;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using WheelWizard.Shared.Downloads;
using WheelWizard.Shared.IO;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Recomp;

/// <summary>
/// Downloads the recomp setup executable from a GitHub release asset.
/// </summary>
public interface IRecompSetupDownloader
{
    /// <summary>
    /// Downloads <paramref name="url"/> to <paramref name="destinationFilePath"/>, reporting 0-100 progress.
    /// The file is written to a temporary sibling first so a cancelled or failed download never leaves a
    /// truncated setup executable in the cache.
    /// </summary>
    Task<OperationResult> DownloadAsync(
        string url,
        string destinationFilePath,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default
    );
}

/// <inheritdoc />
public sealed class RecompSetupDownloader(
    IHttpClientFactory httpClientFactory,
    IFileSystem fileSystem,
    ILogger<RecompSetupDownloader> logger
) : IRecompSetupDownloader
{
    /// <summary>
    /// The name of the configured <see cref="HttpClient"/> used for setup downloads.
    /// </summary>
    public const string HttpClientName = "RecompSetup";

    private const int BufferSize = 81920;

    // HttpClient.Timeout stops covering the body once headers arrive (ResponseHeadersRead),
    // so without this cap a stalled connection would hang the download forever.
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(15);

    public async Task<OperationResult> DownloadAsync(
        string url,
        string destinationFilePath,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var partialFilePath = destinationFilePath + ".part";
        try
        {
            var directory = fileSystem.Path.GetDirectoryName(destinationFilePath);
            if (!string.IsNullOrWhiteSpace(directory))
                fileSystem.Directory.CreateDirectory(directory);

            timeoutSource.CancelAfter(DownloadTimeout);
            var token = timeoutSource.Token;
            using var client = httpClientFactory.CreateClient(HttpClientName);
            EntityTagHeaderValue? validator = null;
            long offset = 0;
            long? size = null;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    if (offset > 0 && validator is not null)
                    {
                        request.Headers.Range = new RangeHeaderValue(offset, null);
                        request.Headers.IfRange = new RangeConditionHeaderValue(validator);
                    }

                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                    if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && request.Headers.Range != null)
                    {
                        validator = null;
                        throw new HttpIOException(HttpRequestError.ResponseEnded, "The download changed. Restarting it.");
                    }
                    response.EnsureSuccessStatusCode();
                    var append = response.StatusCode == HttpStatusCode.PartialContent;
                    if (append)
                    {
                        var range = response.Content.Headers.ContentRange;
                        if (
                            request.Headers.Range is null
                            || range?.Unit != "bytes"
                            || range.From != offset
                            || range.Length != size
                            || range.To != size - 1
                            || !Equals(response.Headers.ETag, validator)
                        )
                        {
                            validator = null;
                            throw new HttpIOException(HttpRequestError.ResponseEnded, "Unexpected setup download range.");
                        }
                    }
                    else
                    {
                        offset = 0;
                        size = response.Content.Headers.ContentLength;
                        validator = size > 0 && response.Headers.ETag is { IsWeak: false } tag ? tag : null;
                    }

                    await using var destination = fileSystem.FileStream.New(
                        partialFilePath,
                        append ? FileMode.Append : FileMode.Create,
                        FileAccess.Write,
                        FileShare.None
                    );
                    if (fileSystem.LacksSpace(string.IsNullOrEmpty(directory) ? "." : directory, size - offset))
                        return DriveExtensions.DiskFull();

                    await using var source = await response.Content.ReadAsStreamAsync(token);
                    var buffer = new byte[BufferSize];
                    int read;
                    while ((read = await source.ReadAsync(buffer, token)) > 0)
                    {
                        await destination.WriteAsync(buffer.AsMemory(0, read), token);
                        offset += read;
                        if (size is > 0)
                            progress?.Report((int)Math.Min(offset * 100 / size.Value, 99));
                    }
                    if (offset == 0 || (size.HasValue && offset != size))
                        throw new HttpIOException(HttpRequestError.ResponseEnded, "Incomplete setup download.");
                    break;
                }
                catch (Exception e) when (attempt < 2 && DownloadService.IsInterrupted(e))
                {
                    logger.LogWarning(e, "WiiCompiled download interrupted, retrying");
                    await Task.Delay(TimeSpan.FromSeconds(attempt + 1), token);
                }
            }

            token.ThrowIfCancellationRequested();
            fileSystem.File.Move(partialFilePath, destinationFilePath, overwrite: true);

            progress?.Report(100);
            return Ok();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
            when (timeoutSource.IsCancellationRequested || exception.InnerException is TimeoutException)
        {
            logger.LogWarning("Downloading the recomp setup from {Url} timed out", url);
            return Fail("The WiiCompiled setup download timed out.", MessageTranslation.Warning_RecompDownloadTimeout);
        }
        catch (IOException exception) when (DriveExtensions.IsDiskFull(exception))
        {
            return DriveExtensions.DiskFull();
        }
        catch (Exception exception) when (DownloadService.IsInterrupted(exception))
        {
            logger.LogWarning(exception, "WiiCompiled setup download interrupted");
            return Fail("WiiCompiled setup download interrupted.", MessageTranslation.Warning_DownloadInterrupted);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to download the recomp setup from {Url}", url);
            return Fail(exception);
        }
        finally
        {
            DeletePartialFile(partialFilePath);
        }
    }

    private void DeletePartialFile(string partialFilePath)
    {
        try
        {
            if (fileSystem.File.Exists(partialFilePath))
                fileSystem.File.Delete(partialFilePath);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to clean up the partial recomp setup download");
        }
    }
}
