using System.Net;
using System.Text;
using ClipManager.Core.Feedback;

namespace ClipManager.Core.Tests;

public class FeedbackSenderTests
{
    private const string Address = "https://feedback.example/";

    [Fact]
    public async Task Send_PostsAllFieldsOnce()
    {
        var server = new FakeServer(HttpStatusCode.OK, """{"ok":true}""");
        await server.Sender.SendAsync(new FeedbackMessage(
            FeedbackKind.Bug, "  Zeile 1\r\nZeile 2 ü 🐺 ", "kev#1", "Clippy 1", [[0xff, 0xd8, 0xff], [0xff, 0xd8, 0xff]], "log"));

        var request = Assert.Single(server.Requests);
        Assert.Equal(Address, request.Url);
        Assert.Equal("1", request.ClippyHeader);
        Assert.StartsWith("multipart/form-data; boundary=clippy-", request.ContentType);
        Assert.Contains("name=\"art\"\r\n\r\nfehler\r\n", request.Body);
        Assert.Contains("name=\"text\"\r\n\r\nZeile 1\nZeile 2 ü 🐺\r\n", request.Body);
        Assert.Contains("name=\"name\"\r\n\r\nkev#1\r\n", request.Body);
        Assert.Contains("name=\"pc\"\r\n\r\nClippy 1\r\n", request.Body);
        Assert.Contains("name=\"log\"\r\n\r\nlog\r\n", request.Body);
        Assert.Equal(3, request.Body.Split("name=\"bild\"; filename=\"bild.jpg\"").Length);
    }

    [Theory]
    [InlineData(FeedbackKind.Wish, "wunsch")]
    [InlineData(FeedbackKind.Praise, "lob")]
    public async Task Send_LeavesOutWhatIsMissing(FeedbackKind kind, string expected)
    {
        var server = new FakeServer(HttpStatusCode.OK, """{"ok":true}""");
        await server.Sender.SendAsync(new FeedbackMessage(kind, "Text", " ", null));
        var body = server.Requests[0].Body;
        Assert.Contains($"\r\n\r\n{expected}\r\n", body);
        Assert.DoesNotContain("name=\"name\"", body);
        Assert.DoesNotContain("name=\"pc\"", body);
        Assert.DoesNotContain("name=\"log\"", body);
        Assert.DoesNotContain("name=\"bild\"", body);
    }

    [Theory]
    [InlineData(429, "in ein paar Minuten")]
    [InlineData(413, "Nimm ein Bild raus")]
    [InlineData(400, "ohne Bilder")]
    [InlineData(503, "nicht erreichbar")]
    [InlineData(502, "nicht erreichbar")]
    [InlineData(302, "nicht erreichbar")]
    [InlineData(200, "nicht erreichbar")]
    public async Task Send_ExplainsRefusalWithoutRetry(int status, string expected)
    {
        var server = new FakeServer((HttpStatusCode)status, """{"ok":false}""");
        var error = await Assert.ThrowsAsync<FeedbackException>(() => server.Sender.SendAsync(new FeedbackMessage(FeedbackKind.Wish, "x")));
        Assert.Contains(expected, error.Message);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData("<html>Bitte im WLAN anmelden</html>")]
    [InlineData("[]")]
    [InlineData("")]
    public async Task Send_ForeignPageIsNotSuccess(string body)
    {
        var server = new FakeServer(HttpStatusCode.OK, body);
        await Assert.ThrowsAsync<FeedbackException>(() => server.Sender.SendAsync(new FeedbackMessage(FeedbackKind.Wish, "x")));
    }

    [Theory]
    [InlineData(HttpRequestError.NameResolutionError, "Keine Verbindung")]
    [InlineData(HttpRequestError.ResponseEnded, "abgebrochen")]
    public async Task Send_ExplainsConnectionProblems(HttpRequestError problem, string expected)
    {
        var server = new FakeServer(new HttpRequestException(problem));
        var error = await Assert.ThrowsAsync<FeedbackException>(() => server.Sender.SendAsync(new FeedbackMessage(FeedbackKind.Wish, "x")));
        Assert.Contains(expected, error.Message);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task Send_TimeoutIsExplained_CancelIsNot()
    {
        var server = new FakeServer(new TaskCanceledException());
        await Assert.ThrowsAsync<FeedbackException>(() => server.Sender.SendAsync(new FeedbackMessage(FeedbackKind.Wish, "x")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => server.Sender.SendAsync(new FeedbackMessage(FeedbackKind.Wish, "x"), new CancellationToken(true)));
    }

    /// <summary>Alles auf einmal ausgereizt muss noch durch die Grenze der Zwischenstelle passen (MAX_BODY in worker.js).</summary>
    [Fact]
    public async Task Send_LargestMessageFitsWorker_AndLengthIsKnown()
    {
        var server = new FakeServer(HttpStatusCode.OK, """{"ok":true}""");
        var images = Enumerable.Repeat(new byte[FeedbackSender.MaxImageBytes], FeedbackSender.MaxImages).ToList();
        await server.Sender.SendAsync(new FeedbackMessage(
            FeedbackKind.Bug, new string('€', FeedbackSender.MaxTextLength), new string('€', FeedbackSender.MaxNameLength), new string('€', 200),
            images, new string('€', FeedbackLog.MaxLength)));

        // Ohne Content-Length lehnt der Worker mit 411 ab
        Assert.InRange(Assert.Single(server.Requests).Length ?? -1, 1, 6 * 1024 * 1024);
    }

    [Fact]
    public async Task Send_WithoutAddress_SendsNothing()
    {
        var server = new FakeServer(HttpStatusCode.OK, """{"ok":true}""");
        var sender = new FeedbackSender(new HttpClient(server), "");
        Assert.False(sender.IsReady);
        await Assert.ThrowsAsync<FeedbackException>(() => sender.SendAsync(new FeedbackMessage(FeedbackKind.Wish, "x")));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public void Endpoint_IsNoWebhook()
    {
        Assert.DoesNotContain("discord", FeedbackSender.Endpoint, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("webhook", FeedbackSender.Endpoint, StringComparison.OrdinalIgnoreCase);
        Assert.True(FeedbackSender.Endpoint.Length == 0 || FeedbackSender.Endpoint.StartsWith("https://", StringComparison.Ordinal));
    }

    private sealed record Request(string Url, string? ClippyHeader, string ContentType, string Body, long? Length);

    private sealed class FakeServer : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body = string.Empty;
        private readonly Exception? _error;

        public FakeServer(HttpStatusCode status, string body)
        {
            (_status, _body) = (status, body);
            Sender = new FeedbackSender(new HttpClient(this), Address);
        }

        public FakeServer(Exception error)
        {
            _error = error;
            Sender = new FeedbackSender(new HttpClient(this), Address);
        }

        public FeedbackSender Sender { get; }

        public List<Request> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var length = request.Content!.Headers.ContentLength; // vor dem Lesen, wie beim echten Senden
            Requests.Add(new Request(
                request.RequestUri!.ToString(),
                request.Headers.TryGetValues("X-Clippy", out var values) ? values.Single() : null,
                request.Content.Headers.NonValidated["Content-Type"].ToString(),
                Encoding.UTF8.GetString(await request.Content.ReadAsByteArrayAsync(ct)),
                length));
            return _error != null ? throw _error : new HttpResponseMessage(_status) { Content = new StringContent(_body) };
        }
    }
}
