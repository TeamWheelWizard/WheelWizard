using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace WheelWizard.Recomp;

public interface IRecompRetroWfcPayloadProbe
{
    /// <summary>
    /// True when the payload endpoint answered with a success status. Never throws: any failure, including
    /// a timeout, simply reads as unreachable.
    /// </summary>
    Task<bool> IsReachableAsync(CancellationToken cancellationToken = default);

    Task<string?> GetCurrentSha256Async(string payloadGame, CancellationToken cancellationToken);
}

/// <inheritdoc />
public sealed class RecompRetroWfcPayloadProbe(IHttpClientFactory httpClientFactory, ILogger<RecompRetroWfcPayloadProbe> logger)
    : IRecompRetroWfcPayloadProbe
{
    private const string Endpoint = "https://rwfc.net/api/wfc/payload?g=";
    public const string PayloadUri = Endpoint + "RMCPD00";

    // A dead endpoint times out rather than refusing, so a short cap is what keeps the home page and the
    // install flow from stalling on every status refresh while the service is down.
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(6);

    // A status refresh and the install that follows it should not each pay for their own probe.
    private static readonly TimeSpan ResultLifetime = TimeSpan.FromSeconds(60);

    private readonly object _cacheLock = new();
    private DateTimeOffset _cachedAtUtc = DateTimeOffset.MinValue;
    private bool _cachedResult;

    public async Task<bool> IsReachableAsync(CancellationToken cancellationToken = default)
    {
        lock (_cacheLock)
        {
            if (DateTimeOffset.UtcNow - _cachedAtUtc < ResultLifetime)
                return _cachedResult;
        }

        var reachable = await ProbeAsync(cancellationToken);

        lock (_cacheLock)
        {
            _cachedResult = reachable;
            _cachedAtUtc = DateTimeOffset.UtcNow;
        }

        return reachable;
    }

    // each play needs a fresh comparison. setup still downloads and verifies the signed payload itself.
    public async Task<string?> GetCurrentSha256Async(string payloadGame, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ProbeTimeout);
            using var client = httpClientFactory.CreateClient(nameof(RecompRetroWfcPayloadProbe));
            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint + payloadGame);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != HttpStatusCode.OK)
                throw new InvalidDataException("Unexpected Retro-WFC payload response.");

            await response.Content.LoadIntoBufferAsync(16 * 1024 * 1024, timeout.Token);
            var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token);
            if (
                bytes.Length < 0x144
                || !bytes.AsSpan().StartsWith("WWFC/Payload"u8)
                || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12)) != bytes.Length
                || Encoding.ASCII.GetString(bytes, 0x138, 12).TrimEnd('\0') != payloadGame
            )
                throw new InvalidDataException("Unexpected Retro-WFC payload header.");
            return Convert.ToHexString(SHA256.HashData(bytes));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
            when (exception is HttpRequestException or IOException or OperationCanceledException or InvalidDataException)
        {
            logger.LogWarning(exception, "Could not check the current Retro-WFC payload for {Game}", payloadGame);
            return null;
        }
    }

    private async Task<bool> ProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(ProbeTimeout);

            // the install prompt only needs the response headers
            var client = httpClientFactory.CreateClient(RecompSetupDownloader.HttpClientName);
            using var response = await client.GetAsync(PayloadUri, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token);
            if (response.IsSuccessStatusCode)
                return true;

            logger.LogWarning("The Retro-WFC payload endpoint answered {StatusCode}", (int)response.StatusCode);
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("The Retro-WFC payload endpoint is unreachable: {Message}", exception.Message);
            return false;
        }
    }
}
