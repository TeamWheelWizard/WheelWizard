using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using WheelWizard.Branding;
using WheelWizard.CrashReporting;
using WheelWizard.Shared.Platform;

namespace WheelWizard.Test.Features.CrashReporting;

public class CrashReportUploaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 21, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Upload_SendsGzipWithValidatedHeaders_AndReturnsTheId()
    {
        var handler = new RecordingHandler(HttpStatusCode.Created, """{"id":"RR-ABCDE-12345"}""");
        var uploader = CreateUploader(handler);

        var report = Report(CrashReportSource.WiiCompiled, "a_native_crash_occurred") with { Patches = PatchStatus.Present };
        var result = await uploader.UploadAsync(report);

        Assert.True(result.IsSuccess);
        Assert.Equal("RR-ABCDE-12345", result.Value);
        var request = handler.Request!;
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(CrashReportUploader.Endpoint, request.RequestUri);
        Assert.Equal("application/gzip", request.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("1", request.Headers.GetValues("X-RR-Report").Single());
        Assert.Equal("wiicompiled", request.Headers.GetValues("X-RR-Source").Single());
        Assert.Equal("2.6.6", request.Headers.GetValues("X-RR-App-Version").Single());
        Assert.Equal("windows", request.Headers.GetValues("X-RR-OS").Single());
        Assert.Equal("present", request.Headers.GetValues("X-RR-Patches").Single());
        Assert.Equal("a_native_crash_occurred", request.Headers.GetValues("X-RR-Reason").Single());

        using var json = JsonDocument.Parse(Gunzip(handler.Body!));
        Assert.Equal(1, json.RootElement.GetProperty("schema").GetInt32());
        Assert.Equal("present", json.RootElement.GetProperty("summary").GetProperty("patches").GetString());
        Assert.Equal("wiicompiled", json.RootElement.GetProperty("source").GetString());
        Assert.Equal("console.log", json.RootElement.GetProperty("files")[0].GetProperty("name").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":"rate_limited"}""")]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"error":"daily_limit"}""")]
    [InlineData(HttpStatusCode.Created, """{"id":"../../etc/passwd"}""")]
    [InlineData(HttpStatusCode.Created, "not json")]
    public async Task Upload_FailsWhenRefusedOrAnsweredOddly(HttpStatusCode status, string body)
    {
        var uploader = CreateUploader(new RecordingHandler(status, body));

        var result = await uploader.UploadAsync(Report(CrashReportSource.Dolphin, "os_error_2"));

        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task Upload_LeavesOutAReasonTheIntakeWouldRefuse()
    {
        var handler = new RecordingHandler(HttpStatusCode.Created, """{"id":"RR-ABCDE-12345"}""");

        await CreateUploader(handler).UploadAsync(Report(CrashReportSource.Setup, "Not A Slug!"));

        Assert.False(handler.Request!.Headers.Contains("X-RR-Reason"));
        Assert.False(handler.Request.Headers.Contains("X-RR-Patches"));
    }

    [Fact]
    public void BuildBody_ShrinksLongLogsUntilTheyFit_KeepingTheirEnd()
    {
        var random = new Random(1);
        var noise = new StringBuilder();
        while (noise.Length < 3 * 1024 * 1024)
            noise.Append((char)random.Next('!', '~'));
        noise.Append("\nTHE END");
        var crashPul = Enumerable.Range(0, 512).Select(i => (byte)i).ToArray();
        var report = new CrashReport(
            CrashReportSource.Dolphin,
            "os_error_2",
            "Retro Rewind crashed in Dolphin",
            null,
            null,
            [
                new("Crash.pul", crashPul, IsBinary: true),
                new("OSReport.txt", Encoding.UTF8.GetBytes(noise.ToString()), IsBinary: false),
                new("patches.txt", "1 file(s) in Patches when this report was made\nAward.szs\t6\n"u8.ToArray(), IsBinary: false),
            ]
        );

        var body = CreateUploader(new RecordingHandler(HttpStatusCode.Created, "")).BuildBody(report, Now);

        Assert.NotNull(body);
        Assert.True(body.Length <= CrashReportUploader.MaxUploadBytes);
        using var json = JsonDocument.Parse(Gunzip(body));
        var files = json.RootElement.GetProperty("files");
        Assert.Equal(crashPul, files[0].GetProperty("content").GetBytesFromBase64());
        Assert.Equal("base64", files[0].GetProperty("encoding").GetString());
        Assert.EndsWith("THE END", files[1].GetProperty("content").GetString());
        Assert.Equal("1 file(s) in Patches when this report was made\nAward.szs\t6\n", files[2].GetProperty("content").GetString());
    }

    [Fact]
    public void BuildBody_ProblemReportCarriesTheUsersWordsAndContact()
    {
        var report = new CrashReport(CrashReportSource.Problem, "vr_br", "vr_br", "VR is wrong", null, [], Contact: "kartfan");

        var body = CreateUploader(new RecordingHandler(HttpStatusCode.Created, "")).BuildBody(report, Now);

        using var json = JsonDocument.Parse(Gunzip(body!));
        Assert.Equal("problem", json.RootElement.GetProperty("source").GetString());
        var summary = json.RootElement.GetProperty("summary");
        Assert.Equal("vr_br", summary.GetProperty("reason").GetString());
        Assert.Equal("VR is wrong", summary.GetProperty("details").GetString());
        Assert.Equal("kartfan", summary.GetProperty("contact").GetString());
    }

    [Fact]
    public void BuildBody_HidesTheHomeFolderInLogsAndDetails()
    {
        var log =
            "saved C:\\Users\\Alice\\AppData\\x.json\nopened c:/users/alice/Games/rr.wbfs\nmixed C:\\Users/Alice/x\nother C:\\Users\\Alice-Smith\\x\n"
            + "json \"C:\\\\Users\\\\Alice\\\\Desktop\"\nneighbour C:\\Users\\Alicia\\x\nhome C:\\Users\\Alice\n";
        var report = new CrashReport(
            CrashReportSource.Setup,
            "setup_failed",
            "Could not write C:\\Users\\Alice\\Downloads",
            "at C:\\Users\\Alice\\setup.exe",
            null,
            [new("wheelwizard.log", Encoding.UTF8.GetBytes(log), IsBinary: false)]
        );

        var body = CreateUploader(new RecordingHandler(HttpStatusCode.Created, ""), "C:\\Users\\Alice").BuildBody(report, Now);

        using var json = JsonDocument.Parse(Gunzip(body!));
        Assert.Equal("at ~\\setup.exe", json.RootElement.GetProperty("summary").GetProperty("details").GetString());
        Assert.Equal("Could not write ~\\Downloads", json.RootElement.GetProperty("summary").GetProperty("category").GetString());
        Assert.Equal(
            "saved ~\\AppData\\x.json\nopened ~/Games/rr.wbfs\nmixed ~/x\nother C:\\Users\\Alice-Smith\\x\njson \"~\\\\Desktop\"\nneighbour C:\\Users\\Alicia\\x\nhome ~\n",
            json.RootElement.GetProperty("files")[0].GetProperty("content").GetString()
        );
    }

    [Theory]
    [InlineData("/home/alice/.local/share/CT-MKWII/log.txt", "~/.local/share/CT-MKWII/log.txt")]
    [InlineData("/home/alicia/x and /HOME/ALICE/x", "/home/alicia/x and /HOME/ALICE/x")]
    public void HideHome_OnLinuxMatchesTheExactFolderOnly(string text, string expected) =>
        Assert.Equal(expected, CrashReportUploader.HideHome(text, "/home/alice/", windows: false));

    private static CrashReport Report(CrashReportSource source, string reason) =>
        new(
            source,
            reason,
            "a native crash occurred",
            "details",
            null,
            [new("console.log", "booting\ncrashed"u8.ToArray(), IsBinary: false)]
        );

    private static CrashReportUploader CreateUploader(HttpMessageHandler handler, string home = "")
    {
        var clients = Substitute.For<IHttpClientFactory>();
        clients.CreateClient(CrashReportUploader.HttpClientName).Returns(_ => new HttpClient(handler, disposeHandler: false));
        var branding = Substitute.For<IBrandingSingletonService>();
        branding.Branding.Returns(
            new WheelWizard.Branding.Branding
            {
                DisplayName = "Wheel Wizard",
                Identifier = "WheelWizard",
                Version = "2.6.6",
                RepositoryUrl = new("https://example.com/repo"),
                DiscordUrl = new("https://example.com/discord"),
                SupportUrl = new("https://example.com/support"),
            }
        );
        var environment = Substitute.For<IRuntimeEnvironment>();
        environment.IsWindows.Returns(true);
        environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile).Returns(home);
        var time = Substitute.For<TimeProvider>();
        time.GetUtcNow().Returns(Now);
        return new(clients, branding, environment, time, NullLogger<CrashReportUploader>.Instance);
    }

    private static string Gunzip(byte[] body)
    {
        using var gzip = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private sealed class RecordingHandler(HttpStatusCode status, string responseBody) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public byte[]? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(responseBody, Encoding.UTF8, "application/json") };
        }
    }
}
