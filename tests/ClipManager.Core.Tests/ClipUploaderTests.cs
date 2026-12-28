using System.Net;
using System.Text;
using ClipManager.Core.Settings;
using ClipManager.Core.Share;

namespace ClipManager.Core.Tests;

public class ClipUploaderTests
{
    private const string Litter = "https://litter.catbox.moe/ab12cd.mp4";
    private const string Files = "https://files.catbox.moe/ab12cd.mp4";

    [Theory]
    [InlineData(1, "1h")]
    [InlineData(12, "12h")]
    [InlineData(24, "24h")]
    [InlineData(72, "72h")]
    [InlineData(5, "72h")]
    public async Task Upload_WithTime_GoesToLitterbox(int hours, string time)
    {
        var server = new FakeCatbox(HttpStatusCode.OK, Litter + "\n");
        var progress = new List<double>();
        Assert.Equal(Litter, await server.UploadAsync(hours, new Reporter(progress)));
        Assert.Equal("https://litterbox.catbox.moe/resources/internals/api.php", server.Uri);
        Assert.StartsWith("multipart/form-data; boundary=clippy-", server.ContentType);
        Assert.Contains($"name=\"time\"\r\n\r\n{time}\r\n", server.Body);
        Assert.Contains("name=\"reqtype\"\r\n\r\nfileupload\r\n", server.Body);
        Assert.Contains("name=\"fileToUpload\"; filename=\"clip.mp4\"", server.Body);
        Assert.Contains(FakeCatbox.FileContent, server.Body);
        Assert.Equal(1, progress[^1]);
        Assert.Equal(progress.Order(), progress);
    }

    [Fact]
    public async Task Upload_Forever_GoesToCatbox_WithoutTime()
    {
        var server = new FakeCatbox(HttpStatusCode.OK, Files);
        Assert.Equal(Files, await server.UploadAsync(ClipUploader.Forever));
        Assert.Equal("https://catbox.moe/user/api.php", server.Uri);
        Assert.DoesNotContain("name=\"time\"", server.Body);
        Assert.DoesNotContain("userhash", server.Body);
    }

    [Fact]
    public async Task Upload_DoesNotTellTheClipName()
    {
        var server = new FakeCatbox(HttpStatusCode.OK, Litter);
        await server.UploadAsync(1);
        Assert.DoesNotContain("Geheimer", server.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "Invalid uploader", "VPN")]
    [InlineData(HttpStatusCode.PreconditionFailed, "Invalid Uploader", "VPN")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "", "zu groß")]
    [InlineData(HttpStatusCode.TooManyRequests, "", "Warte kurz")]
    [InlineData(HttpStatusCode.InternalServerError, "<html>", "Fehler 500")]
    [InlineData(HttpStatusCode.OK, "", "Für immer")]
    [InlineData(HttpStatusCode.OK, "https://evil.example/ab12cd.mp4", "Für immer")]
    [InlineData(HttpStatusCode.Forbidden, "", "403")]
    public async Task Upload_ExplainsErrors_AndNeverRepeats(HttpStatusCode status, string body, string expected)
    {
        var server = new FakeCatbox(status, body);
        var error = await Assert.ThrowsAsync<UploadException>(() => server.UploadAsync(72));
        Assert.Contains(expected, error.Message);
        Assert.Equal(1, server.Count);
    }

    [Fact]
    public async Task Upload_ForeverFails_DoesNotSuggestForever()
    {
        var server = new FakeCatbox(HttpStatusCode.InternalServerError, "<html>");
        var error = await Assert.ThrowsAsync<UploadException>(() => server.UploadAsync(ClipUploader.Forever));
        Assert.Contains("Fehler 500", error.Message);
        Assert.DoesNotContain("Für immer", error.Message);
    }

    [Theory]
    [InlineData(HttpRequestError.NameResolutionError, "nicht erreichbar")]
    [InlineData(HttpRequestError.ResponseEnded, "abgebrochen")]
    public async Task Upload_ExplainsConnectionErrors(HttpRequestError kind, string expected)
    {
        var server = new FakeCatbox(HttpStatusCode.OK, Litter) { Error = new HttpRequestException(kind) };
        Assert.Contains(expected, (await Assert.ThrowsAsync<UploadException>(() => server.UploadAsync(72))).Message);
    }

    [Fact]
    public async Task Upload_MissingFile_SaysSo()
    {
        var uploader = new ClipUploader(new HttpClient(new FakeCatbox(HttpStatusCode.OK, Litter)));
        await Assert.ThrowsAsync<UploadException>(() => uploader.UploadAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mp4"), 1));
    }

    [Fact]
    public async Task Upload_TooBig_IsRefusedBeforeSending()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "gross.mp4");
        await using (var stream = File.Create(file))
        {
            stream.SetLength(200_000_001);
        }

        var server = new FakeCatbox(HttpStatusCode.OK, Files);
        await Assert.ThrowsAsync<UploadException>(() => new ClipUploader(new HttpClient(server)).UploadAsync(file, ClipUploader.Forever));
        Assert.Equal(0, server.Count);
    }

    [Fact]
    public async Task Upload_CanBeCancelled()
    {
        var server = new FakeCatbox(HttpStatusCode.OK, Litter);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.UploadAsync(1, ct: new CancellationToken(true)));
    }

    [Theory]
    [InlineData(Litter, true)]
    [InlineData(Files, true)]
    [InlineData("http://files.catbox.moe/a.mp4", false)]
    [InlineData("https://files.catbox.moe/", false)]
    [InlineData("https://files.catbox.moe.evil.example/a.mp4", false)]
    [InlineData("https://user@files.catbox.moe/a.mp4", false)]
    [InlineData("https://litter.catbox.moe:8443/a.mp4", false)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData(null, false)]
    public void IsLink_OnlyAcceptsTheProvider(string? text, bool expected) => Assert.Equal(expected, ClipUploader.IsLink(text));

    [Fact]
    public void ExportLimit_FitsIntoTheUploadLimit()
    {
        foreach (var hours in ClipUploader.Hours)
        {
            Assert.InRange(ClipUploader.ExportLimitMb(hours) * 1024 * 1024, 1, ClipUploader.MaxBytes(hours));
        }

        Assert.Equal(new[] { "1 Stunde", "12 Stunden", "1 Tag", "3 Tage", "Für immer" }, ClipUploader.Hours.Select(ClipUploader.Label));
    }

    [Fact]
    public void RemoveExpired_KeepsWorkingLinks()
    {
        var now = DateTimeOffset.Now;
        var links = new List<SharedLink>
        {
            new() { Url = Litter, Name = "läuft", Expires = now.AddHours(1) },
            new() { Url = Litter, Name = "abgelaufen", Expires = now },
            new() { Url = Files, Name = "immer" },
            new() { Url = "C:\\x.exe", Name = "kaputt" },
        };
        Assert.True(SharedLink.RemoveExpired(links, now));
        Assert.Equal(new[] { "läuft", "immer" }, links.Select(l => l.Name));
        Assert.False(SharedLink.RemoveExpired(links, now));
    }

    [Fact]
    public void OnlyForever_CanBeChosenRightNow()
    {
        Assert.Equal(new[] { ClipUploader.Forever }, ClipUploader.Hours.Where(ClipUploader.IsAvailable));
        Assert.All(ClipUploader.Hours.Append(5), h => Assert.Equal(ClipUploader.Forever, ClipUploader.Selectable(h)));
    }

    [Fact]
    public void For_FindsNewestLinkOfTheClip()
    {
        var links = new List<SharedLink>
        {
            new() { Url = Files, Name = "Clip", Path = "/clips/Clip.mp4" },
            new() { Url = Litter, Name = "Clip", Path = "/clips/Clip.mp4" },
            new() { Url = Litter, Name = "Alt" }, // von früher, ohne Pfad
        };
        Assert.Same(links[0], SharedLink.For(links, "/CLIPS/clip.mp4"));
        Assert.Null(SharedLink.For(links, "/andere/Clip.mp4"));
        Assert.Same(links[2], SharedLink.For(links, "/clips/Alt.mkv"));
        Assert.Null(SharedLink.For(links, "/clips/Neu.mp4"));

        Assert.True(SharedLink.MovePath(links, "/clips/Alt.mkv", "/clips/Neu.mp4"));
        Assert.Same(links[2], SharedLink.For(links, "/clips/Neu.mp4"));
        Assert.Null(SharedLink.For(links, "/clips/Alt.mkv"));
        Assert.False(SharedLink.MovePath(links, "/clips/fehlt.mp4", "/clips/x.mp4"));
    }

    [Fact]
    public void Settings_RememberLinks()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(Path.Combine(dir.Path, "settings.json"));
        var settings = store.Load();
        Assert.Equal(72, settings.LinkHours);
        Assert.False(settings.LinkNoticeAccepted);
        var expires = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.FromHours(1));
        settings.SharedLinks.Add(new SharedLink { Url = Litter, Name = "Clip", Bytes = 5, Expires = expires });
        store.Save(settings);
        var link = Assert.Single(store.Load().SharedLinks);
        Assert.Equal((Litter, "Clip", 5L, expires), (link.Url, link.Name, link.Bytes, link.Expires!.Value));
    }

    private sealed class Reporter(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }

    private sealed class FakeCatbox(HttpStatusCode status, string answer) : HttpMessageHandler
    {
        public static readonly string FileContent = new('v', 300_000);

        public Exception? Error { get; init; }

        public int Count { get; private set; }

        public string Uri { get; private set; } = string.Empty;

        public string? ContentType { get; private set; }

        public string Body { get; private set; } = string.Empty;

        public async Task<string> UploadAsync(int hours, IProgress<double>? progress = null, CancellationToken ct = default)
        {
            using var dir = new TempDir();
            var file = Path.Combine(dir.Path, "Geheimer Name.mp4");
            await File.WriteAllTextAsync(file, FileContent, CancellationToken.None);
            return await new ClipUploader(new HttpClient(this)).UploadAsync(file, hours, progress, ct);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Count++;
            Uri = request.RequestUri!.ToString();
            ContentType = request.Content!.Headers.ContentType?.ToString();
            Body = await request.Content.ReadAsStringAsync(ct);
            return Error != null ? throw Error : new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "text/plain") };
        }
    }
}
