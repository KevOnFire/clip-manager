using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ClipManager.Core.Feedback;

public enum FeedbackKind
{
    Wish,
    Bug,
    Praise,
}

/// <param name="Name">Discord-Name für Rückfragen, null = keiner.</param>
/// <param name="PcInfo">Version, Windows, Prozessor, RAM, Grafikkarte; null = nicht mitschicken.</param>
/// <param name="Images">Bilder als JPEG.</param>
/// <param name="Log">Aufgeräumtes Fehler-Log (<see cref="FeedbackLog"/>), null = nicht mitschicken.</param>
public sealed record FeedbackMessage(
    FeedbackKind Kind, string Text, string? Name = null, string? PcInfo = null, IReadOnlyList<byte[]>? Images = null, string? Log = null);

/// <summary>Senden hat nicht geklappt. <see cref="Exception.Message"/> ist für den Nutzer gedacht.</summary>
public sealed class FeedbackException(string message) : Exception(message);

/// <summary>
/// Schickt Feedback an die Zwischenstelle (Cloudflare Worker, Ordner <c>feedback-worker</c> im Repo). Erst dort kommt der
/// geheime Discord-Link dazu. In Clippy steht er nicht, sonst könnte ihn jeder aus der exe auslesen.
/// </summary>
public sealed class FeedbackSender(HttpClient http, string endpoint = FeedbackSender.Endpoint)
{
    /// <summary>Adresse der Zwischenstelle, nicht geheim.</summary>
    public const string Endpoint = "https://clippy-feedback.kyroh.workers.dev/";

    // Dieselben Grenzen prüft auch der Worker
    public const int MaxTextLength = 1500;
    public const int MaxNameLength = 40;
    public const int MaxImages = 3;
    public const int MaxImageBytes = 1_200_000;

    private static string NoConnection => Tr("Keine Verbindung. Prüf dein Internet und versuch es nochmal, dein Text bleibt stehen.",
        "No connection. Check your internet and try again, your text stays here.");
    private static string Aborted => Tr("Die Verbindung ist beim Senden abgebrochen. Vielleicht ist es trotzdem angekommen. Dein Text steht noch da.",
        "The connection dropped while sending. It may have arrived anyway. Your text is still here.");
    private static string NotReady => Tr("Feedback ist gerade nicht erreichbar. Dein Text steht noch da, versuch es bitte später nochmal.",
        "Feedback can't be reached right now. Your text is still here, please try again later.");

    public bool IsReady => endpoint.Length > 0;

    public static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(20) })
        {
            Timeout = TimeSpan.FromMinutes(3),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Clippy/1.0");
        return client;
    }

    /// <summary>Schickt genau einmal: Bei einem Abbruch weiß man nicht, ob es schon angekommen ist.</summary>
    public async Task SendAsync(FeedbackMessage message, CancellationToken ct = default)
    {
        if (!IsReady)
        {
            throw new FeedbackException(NotReady);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = BuildContent(message) };
        request.Headers.Add("X-Clippy", "1");
        try
        {
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || !IsOk(body))
            {
                Log.Error($"Feedback abgelehnt: HTTP {(int)response.StatusCode}");
                throw new FeedbackException(Explain(response.StatusCode));
            }
        }
        catch (HttpRequestException ex)
        {
            Log.Error($"Feedback nicht gesendet ({ex.HttpRequestError})");
            throw new FeedbackException(
                ex.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError
                    ? NoConnection : Aborted);
        }
        catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            Log.Error($"Feedback abgebrochen ({ex.GetType().Name})");
            throw new FeedbackException(Aborted);
        }
    }

    private static string Explain(HttpStatusCode status) => status switch
    {
        HttpStatusCode.TooManyRequests => Tr("Gerade geht nichts mehr durch, das ist der Schutz gegen Spam. Dein Text steht noch da, versuch es später nochmal.",
            "Nothing gets through right now, that's the spam protection. Your text is still here, try again later."),
        HttpStatusCode.RequestEntityTooLarge => Tr("Das ist zusammen zu groß. Nimm ein Bild raus und versuch es nochmal.",
            "That's too big altogether. Remove an image and try again."),
        HttpStatusCode.BadRequest => Tr("Das wurde nicht angenommen. Versuch es mal ohne Bilder.", "That wasn't accepted. Try it without images."),
        _ => NotReady,
    };

    /// <summary>Nur die Antwort der Zwischenstelle zählt, nicht z.B. die Anmeldeseite eines Hotel-WLANs.</summary>
    private static bool IsOk(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static MultipartFormDataContent BuildContent(FeedbackMessage message)
    {
        var boundary = "clippy-" + Guid.NewGuid().ToString("N");
        var form = new MultipartFormDataContent(boundary);
        // Ohne Anführungszeichen um die Grenze, manche Gegenstellen kommen damit nicht klar
        form.Headers.Remove("Content-Type");
        form.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=" + boundary);

        AddText("art", message.Kind switch { FeedbackKind.Bug => "fehler", FeedbackKind.Praise => "lob", _ => "wunsch" });
        // Einheitliche Zeilenenden: Unterwegs werden sie sonst umgeschrieben, und der Text wird länger als erlaubt
        AddText("text", message.Text.Trim().ReplaceLineEndings("\n"));
        AddText("name", message.Name);
        AddText("pc", message.PcInfo);
        AddText("log", message.Log);
        foreach (var image in message.Images ?? [])
        {
            var content = new ByteArrayContent(image);
            content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"bild\"", FileName = "\"bild.jpg\"" };
            form.Add(content);
        }

        return form;

        void AddText(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                form.Add(new StringContent(value, Encoding.UTF8), $"\"{name}\"");
            }
        }
    }
}
