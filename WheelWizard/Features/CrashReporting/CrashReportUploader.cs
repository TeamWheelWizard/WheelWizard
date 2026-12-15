using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using WheelWizard.Branding;
using WheelWizard.Shared.Platform;

namespace WheelWizard.CrashReporting;

public interface ICrashReportUploader
{
    /// <summary>Uploads the report and returns its id (<c>RR-XXXXX-XXXXX</c>), which the user can share with us.</summary>
    Task<OperationResult<string>> UploadAsync(CrashReport report, CancellationToken cancellationToken = default);
}

public sealed partial class CrashReportUploader(
    IHttpClientFactory clients,
    IBrandingSingletonService branding,
    IRuntimeEnvironment environment,
    TimeProvider time,
    ILogger<CrashReportUploader> logger
) : ICrashReportUploader
{
    public const string HttpClientName = "CrashReports";

    /// <summary>
    /// The rr-crash-intake Worker. Hard-coded on purpose: a remotely configurable address could be pointed somewhere
    /// else to collect people's logs.
    /// </summary>
    public static readonly Uri Endpoint = new("https://rr-crash-intake.wheelwizard.workers.dev/v1/reports");
    public static readonly Uri PrivacyPolicyUrl = new("https://rr-crash-intake.wheelwizard.workers.dev/privacy");

    /// <summary>The intake refuses more than 256 KiB; stay a little under it.</summary>
    public const int MaxUploadBytes = 250 * 1024;

    private const int MaxShrinkPasses = 6;

    public async Task<OperationResult<string>> UploadAsync(CrashReport report, CancellationToken cancellationToken = default)
    {
        try
        {
            var body = BuildBody(report, time.GetUtcNow());
            if (body is null)
                return Fail(t("text.crash_upload_failed"));

            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
            request.Headers.Add("X-RR-Report", "1");
            request.Headers.Add("X-RR-Source", SourceName(report.Source));
            request.Headers.Add("X-RR-App-Version", HeaderVersion(branding.Branding.Version));
            request.Headers.Add("X-RR-OS", OperatingSystemName());
            if (report.Patches != PatchStatus.Unknown)
                request.Headers.Add("X-RR-Patches", report.Patches.ToString().ToLowerInvariant());
            if (ReasonPattern().IsMatch(report.Reason))
                request.Headers.Add("X-RR-Reason", report.Reason);

            using var client = clients.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.StatusCode != HttpStatusCode.Created)
            {
                logger.LogWarning("Crash report upload was refused with {Status}", (int)response.StatusCode);
                return Fail(t("text.crash_upload_failed"));
            }

            var payload = await response.Content.ReadFromJsonAsync<UploadResponse>(cancellationToken);
            if (payload?.Id is not { } id || !ReportIdPattern().IsMatch(id))
            {
                logger.LogWarning("Crash report upload returned an unexpected response");
                return Fail(t("text.crash_upload_failed"));
            }

            logger.LogInformation("Uploaded crash report {Id}", id);
            return Ok(id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Crash report upload failed");
            return Fail(t("text.crash_upload_failed"));
        }
    }

    /// <summary>
    /// The gzipped JSON document, shrunk until it fits: each pass halves every text file, keeping its end, which is
    /// where a crash log has the useful part. <see langword="null"/> when even that does not fit.
    /// </summary>
    public byte[]? BuildBody(CrashReport report, DateTimeOffset createdAt)
    {
        // Scrubbed before any shortening: a cut in the middle of the home folder would leave the account name unmatched.
        var files = report
            .Files.Select(file =>
                file.IsBinary ? file : file with { Content = Encoding.UTF8.GetBytes(Clean(Encoding.UTF8.GetString(file.Content))) }
            )
            .ToList();
        for (var pass = 0; pass <= MaxShrinkPasses; pass++)
        {
            var body = Gzip(Serialize(report, files, createdAt));
            if (body.Length <= MaxUploadBytes)
                return body;
            // The Patches list and the environment are small and only useful whole, so only the logs are shortened.
            files = files
                .Select(file =>
                    file.IsBinary || file.Name is CrashReportCollector.PatchListFileName or CrashReportEnvironment.FileName
                        ? file
                        : file with
                        {
                            Content = KeepEnd(file.Content, file.Content.Length / 2),
                        }
                )
                .ToList();
        }

        return null;
    }

    private string Clean(string text) =>
        HideHome(text, environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), environment.IsWindows);

    private byte[] Serialize(CrashReport report, IReadOnlyList<CrashReportFile> files, DateTimeOffset createdAt)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("schema", 1);
            json.WriteString("source", SourceName(report.Source));
            json.WriteString("createdAt", createdAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"));
            json.WriteString("wheelWizardVersion", branding.Branding.Version);
            json.WriteString("os", $"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}");
            json.WriteStartObject("summary");
            json.WriteString("reason", report.Reason);
            // Setup failures put the installer's error message here, which can name a path.
            json.WriteString("category", Clean(report.Category));
            if (report.Patches != PatchStatus.Unknown)
                json.WriteString("patches", report.Patches.ToString().ToLowerInvariant());
            if (report.Details is not null)
                json.WriteString("details", Clean(report.Details));
            if (report.Contact is not null)
                json.WriteString("contact", report.Contact);
            json.WriteEndObject();
            json.WriteStartArray("files");
            foreach (var file in files)
            {
                json.WriteStartObject();
                json.WriteString("name", file.Name);
                json.WriteString("encoding", file.IsBinary ? "base64" : "utf8");
                if (file.IsBinary)
                    json.WriteBase64String("content", file.Content);
                else
                    json.WriteString("content", Encoding.UTF8.GetString(file.Content));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Replaces the home folder with <c>~</c> everywhere in a log, since it usually carries the account name, often a
    /// real name. On Windows both slash styles and JSON-escaped paths are caught, in any letter case.
    /// </summary>
    public static string HideHome(string text, string home, bool windows)
    {
        home = home.TrimEnd('/', '\\');
        if (home.Length < 2)
            return text;
        // On Windows any separator may sit between the parts: C:\Users\Alice, C:/Users/Alice, C:\\Users\\Alice or a mix.
        var parts = windows ? home.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape) : [Regex.Escape(home)];
        // With home C:\Users\Al, C:\Users\Alice or C:\Users\Al-Smith is someone else's folder and stays as it is.
        var pattern = string.Join(@"[\\/]+", parts) + @"(?![\w-])";
        var options = RegexOptions.CultureInvariant | (windows ? RegexOptions.IgnoreCase : RegexOptions.None);
        return Regex.Replace(text, pattern, "~", options);
    }

    private static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize))
            gzip.Write(data);
        return output.ToArray();
    }

    private static byte[] KeepEnd(byte[] content, int length)
    {
        var marker = Encoding.UTF8.GetBytes("[... shortened to fit the upload ...]\n");
        return [.. marker, .. content.AsSpan(content.Length - length)];
    }

    public static string SourceName(CrashReportSource source) =>
        source switch
        {
            CrashReportSource.WiiCompiled => "wiicompiled",
            CrashReportSource.Dolphin => "dolphin",
            CrashReportSource.Problem => "problem",
            _ => "setup",
        };

    private string OperatingSystemName() =>
        environment.IsWindows ? "windows"
        : environment.IsMacOS ? "macos"
        : "linux";

    private static string HeaderVersion(string version)
    {
        var cleaned = HeaderVersionInvalidCharacters().Replace(version, "-");
        cleaned = cleaned.Length > 40 ? cleaned[..40] : cleaned;
        return cleaned.Length == 0 ? "unknown" : cleaned;
    }

    private sealed record UploadResponse(string? Id);

    [GeneratedRegex("^[a-z0-9_]{1,48}$")]
    private static partial Regex ReasonPattern();

    [GeneratedRegex("^RR-[0-9A-Z]{5}-[0-9A-Z]{5}$")]
    private static partial Regex ReportIdPattern();

    [GeneratedRegex("[^0-9A-Za-z.+_-]")]
    private static partial Regex HeaderVersionInvalidCharacters();
}
