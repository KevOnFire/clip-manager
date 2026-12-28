using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ClipManager.Core.Discord;

/// <summary>Was Discord über einen Webhook verrät.</summary>
public sealed record DiscordWebhookInfo(string Name, string? GuildId, string? ChannelId);

/// <summary>Gesendete Nachricht, zum Öffnen und Löschen.</summary>
public sealed record DiscordMessage(string Id, string ChannelId, bool InThread)
{
    /// <summary>Link zur Nachricht (null, wenn der Server unbekannt ist).</summary>
    public string? Link(string? guildId) =>
        string.IsNullOrEmpty(guildId) ? null : $"https://discord.com/channels/{guildId}/{ChannelId}/{Id}";
}

/// <param name="Text">Nachricht zum Clip, darf leer sein.</param>
/// <param name="Title">Titel, falls der Channel ein Forum ist.</param>
/// <param name="Forum">Schon bekannt, dass der Channel ein Forum ist.</param>
public sealed record DiscordPost(string FilePath, string? Text, string Title, bool Forum = false, string? Username = null, string? AvatarUrl = null);

/// <param name="Forum">Der Channel ist ein Forum (fürs nächste Mal merken).</param>
public sealed record DiscordSendResult(DiscordMessage Message, bool Forum);

/// <summary>Senden hat nicht geklappt. <see cref="Exception.Message"/> ist für den Nutzer gedacht und enthält nie den Link.</summary>
public sealed class DiscordException(string message) : Exception(message);

/// <summary>Schickt Clips über einen Webhook in einen Discord-Channel.</summary>
public sealed class DiscordSender(HttpClient http, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    /// <summary>So lang darf eine Nachricht bei Discord sein.</summary>
    public const int MaxTextLength = 2000;

    /// <summary>So lang darf der Absender-Name sein.</summary>
    public const int MaxNameLength = 80;

    private static string BadName => Tr("Discord erlaubt deinen Absender-Namen nicht. Ändere ihn in den Einstellungen unter Export → Discord-Channels.",
        "Discord doesn't allow your sender name. Change it in Settings under Export → Discord channels.");

    private const int MaxTitleLength = 100;
    private const int MaxRateLimitRetries = 3;
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(60);

    private static string NoConnection => Tr("Keine Verbindung zu Discord. Prüf dein Internet und versuch es nochmal.",
        "Can't reach Discord. Check your internet and try again.");
    private static string Aborted => Tr("Die Verbindung ist beim Senden abgebrochen. Schau kurz im Channel nach, ob der Clip angekommen ist, bevor du ihn nochmal schickst.",
        "The connection dropped while sending. Check the channel to see if the clip arrived before you send it again.");

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    /// <summary>HttpClient fürs Hochladen: ohne Zeitlimit (langsame Leitung, Abbrechen geht per Token), folgt keinen Umleitungen.</summary>
    public static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(20) })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Clippy/1.0");
        return client;
    }

    /// <summary>Absender-Name aufgeräumt (eine Zeile, höchstens 80 Zeichen), <paramref name="fallback"/> wenn nichts übrig bleibt.</summary>
    public static string SenderName(string? name, string fallback)
    {
        var clean = string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length == 0 ? fallback : Cut(clean, MaxNameLength)!.TrimEnd();
    }

    /// <summary>Discord lehnt Namen ab, in denen „discord“ oder „clyde“ steckt, und „everyone“/„here“.</summary>
    public static bool IsNameAllowed(string name) =>
        !name.Contains("discord", StringComparison.OrdinalIgnoreCase)
        && !name.Contains("clyde", StringComparison.OrdinalIgnoreCase)
        && !name.Equals("everyone", StringComparison.OrdinalIgnoreCase)
        && !name.Equals("here", StringComparison.OrdinalIgnoreCase);

    /// <summary>Prüft, ob der Link funktioniert. Schreibt nichts in den Channel.</summary>
    public async Task<DiscordWebhookInfo> CheckAsync(DiscordWebhook webhook, CancellationToken ct = default)
    {
        var body = await RequestAsync(() => new HttpRequestMessage(HttpMethod.Get, webhook.InfoUri), NoConnection, ct).ConfigureAwait(false);
        using var json = ParseJson(body.Text);
        return body.Ok && json != null
            ? new DiscordWebhookInfo(Text(json.RootElement, "name") ?? "Webhook", Text(json.RootElement, "guild_id"), Text(json.RootElement, "channel_id"))
            : throw Failure(body);
    }

    /// <summary>Lädt den Clip hoch. <paramref name="progress"/> läuft von 0 bis 1.</summary>
    public async Task<DiscordSendResult> SendAsync(DiscordWebhook webhook, DiscordPost post, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (post.Username != null && !IsNameAllowed(post.Username))
        {
            // Gleich sagen statt erst nach dem Hochladen.
            throw new DiscordException(BadName);
        }

        var forum = post.Forum && webhook.ThreadId == null;
        var body = await PostAsync(webhook, post, forum, progress, ct).ConfigureAwait(false);

        // 220001: Forum-Channel, der Beitrag braucht einen Titel. 220003: ist (doch) kein Forum. In beiden Fällen kam nichts an.
        if (!body.Ok && webhook.ThreadId == null && ErrorCode(body.Text) is { } code && (forum ? code == 220003 : code == 220001))
        {
            forum = !forum;
            body = await PostAsync(webhook, post, forum, progress, ct).ConfigureAwait(false);
        }

        if (!body.Ok)
        {
            throw Failure(body);
        }

        using var json = ParseJson(body.Text);
        var id = json == null ? null : Text(json.RootElement, "id");
        var channel = json == null ? null : Text(json.RootElement, "channel_id");
        if (id == null || channel == null)
        {
            throw new DiscordException(Tr("Discord hat komisch geantwortet. Schau kurz im Channel nach, ob der Clip angekommen ist.",
                "Discord gave a strange answer. Check the channel to see if the clip arrived."));
        }

        progress?.Report(1);
        return new DiscordSendResult(new DiscordMessage(id, channel, forum || webhook.ThreadId != null), forum);
    }

    /// <summary>Löscht eine gesendete Nachricht wieder. Schon weg zählt als geklappt.</summary>
    public async Task DeleteAsync(DiscordWebhook webhook, DiscordMessage message, CancellationToken ct = default)
    {
        var uri = webhook.MessageUri(message.Id, message.InThread ? message.ChannelId : null);
        var body = await RequestAsync(() => new HttpRequestMessage(HttpMethod.Delete, uri), NoConnection, ct).ConfigureAwait(false);
        if (!body.Ok && ErrorCode(body.Text) != 10008)
        {
            throw Failure(body);
        }
    }

    private Task<Answer> PostAsync(DiscordWebhook webhook, DiscordPost post, bool forum, IProgress<double>? progress, CancellationToken ct) =>
        RequestAsync(
            () =>
            {
                var file = new FileStream(post.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
                return new HttpRequestMessage(HttpMethod.Post, webhook.SendUri) { Content = BuildContent(file, post, forum, progress) };
            },
            Aborted,
            ct);

    private static MultipartFormDataContent BuildContent(Stream file, DiscordPost post, bool forum, IProgress<double>? progress)
    {
        // Erwähnungen (@everyone …) lösen nichts aus, auch wenn sie im Text stehen.
        var payload = new Dictionary<string, object> { ["allowed_mentions"] = new { parse = Array.Empty<string>() } };
        Add("content", Cut(post.Text?.Trim(), MaxTextLength));
        Add("username", post.Username);
        Add("avatar_url", post.AvatarUrl);
        if (forum)
        {
            Add("thread_name", Cut(string.IsNullOrWhiteSpace(post.Title) ? "Clip" : post.Title.Trim(), MaxTitleLength));
        }

        var boundary = "clippy-" + Guid.NewGuid().ToString("N");
        var form = new MultipartFormDataContent(boundary);
        form.Headers.Remove("Content-Type");
        form.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=" + boundary);
        form.Add(new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"), "\"payload_json\"");
        var content = new ProgressContent(file, progress);
        content.Headers.ContentType = new MediaTypeHeaderValue(
            Path.GetExtension(post.FilePath).Equals(".gif", StringComparison.OrdinalIgnoreCase) ? "image/gif" : "video/mp4");

        // Selbst gebaut: form.Add(…, fileName) schickt den Namen zusätzlich als filename* mit und nimmt dort die Anführungszeichen mit rein.
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
        {
            Name = "\"files[0]\"",
            FileName = "\"" + SafeFileName(post.FilePath) + "\"",
        };
        form.Add(content);
        return form;

        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                payload[key] = value;
            }
        }
    }

    /// <summary>Dateiname nur mit einfachen Zeichen (Umlaute umgeschrieben), damit er überall heil ankommt.</summary>
    internal static string SafeFileName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path)
            .Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss")
            .Replace("Ä", "Ae").Replace("Ö", "Oe").Replace("Ü", "Ue")
            .Normalize(NormalizationForm.FormD);
        var clean = new StringBuilder();
        foreach (var c in name)
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '(' or ')' or ' ')
            {
                clean.Append(c);
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                clean.Append('_');
            }
        }

        var result = clean.ToString().Trim(' ', '.', '_');
        return (result.Length == 0 ? "Clip" : result[..Math.Min(result.Length, 100)]) + Path.GetExtension(path).ToLowerInvariant();
    }

    /// <summary>Kürzt, ohne ein Emoji in der Mitte zu zerteilen.</summary>
    private static string? Cut(string? text, int max) =>
        text == null || text.Length <= max ? text
        : text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)];

    // Nur bei 429 wird wiederholt: da kam sicher nichts an. Bei Abbrüchen nicht, sonst stünde der Clip vielleicht doppelt im Channel.
    private async Task<Answer> RequestAsync(Func<HttpRequestMessage> create, string connectionLost, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            Answer answer;
            HttpRequestMessage created;
            try
            {
                created = create();
            }
            catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new DiscordException(Tr("Die fertige Datei ist nicht mehr da. Mach den Clip bitte nochmal.",
                    "The finished file is gone. Please export the clip again."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error($"Datei für Discord nicht lesbar ({ex.GetType().Name})");
                throw new DiscordException(Tr("Die fertige Datei wird gerade von einem anderen Programm benutzt. Versuch es gleich nochmal.",
                    "Another program is using the finished file right now. Try again in a moment."));
            }

            try
            {
                using var request = created;
                using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
                answer = new Answer(response.StatusCode, await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
            catch (HttpRequestException ex)
            {
                Log.Error($"Discord nicht erreichbar ({ex.HttpRequestError})");
                throw new DiscordException(
                    ex.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError
                        ? NoConnection : connectionLost);
            }
            catch (IOException ex)
            {
                Log.Error($"Senden an Discord abgebrochen ({ex.GetType().Name})");
                throw new DiscordException(connectionLost);
            }

            if (answer.Status != HttpStatusCode.TooManyRequests || attempt >= MaxRateLimitRetries)
            {
                return answer;
            }

            var wait = RetryAfter(answer.Text);
            if (wait > LongestWait)
            {
                return answer;
            }

            await _delay(wait, ct).ConfigureAwait(false);
        }
    }

    private static TimeSpan RetryAfter(string body)
    {
        using var json = ParseJson(body);
        return json != null && json.RootElement.TryGetProperty("retry_after", out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var seconds) && seconds is >= 0 and < 86400
            ? TimeSpan.FromSeconds(seconds + 0.2)
            : TimeSpan.FromSeconds(2);
    }

    private static DiscordException Failure(Answer answer)
    {
        var code = ErrorCode(answer.Text);
        Log.Error($"Discord hat abgelehnt: HTTP {(int)answer.Status}, Code {code?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
        return new DiscordException(answer.Status switch
        {
            _ when code == 40005 => TooLarge,
            HttpStatusCode.RequestEntityTooLarge => TooLarge,
            HttpStatusCode.NotFound when code == 10003 => Tr("Den Thread oder Channel gibt es nicht mehr.",
                "That thread or channel no longer exists."),
            HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                Tr("Discord nimmt den Link nicht mehr an. Wahrscheinlich wurde der Webhook gelöscht. Leg in Discord einen neuen an und trag ihn hier ein.",
                    "Discord no longer accepts the link. The webhook was probably deleted. Create a new one in Discord and enter it here."),
            HttpStatusCode.BadRequest when IsNameError(answer.Text) => BadName,
            HttpStatusCode.TooManyRequests => Tr("Gerade zu viel an Discord geschickt. Warte kurz und versuch es nochmal.",
                "Too much sent to Discord just now. Wait a moment and try again."),
            >= HttpStatusCode.InternalServerError => Tr("Discord hat gerade Probleme. Versuch es gleich nochmal.",
                "Discord is having problems right now. Try again in a moment."),
            _ => Tr($"Discord hat den Clip nicht angenommen (Fehler {(int)answer.Status}{(code == null ? string.Empty : $"/{code}")}).",
                $"Discord didn't accept the clip (error {(int)answer.Status}{(code == null ? string.Empty : $"/{code}")})."),
        });
    }

    private static string TooLarge => Tr("Der Clip ist für diesen Server zu groß. Stell beim Channel ein kleineres Limit ein.",
        "The clip is too big for this server. Set a smaller limit for the channel.");

    private static bool IsNameError(string body)
    {
        using var json = ParseJson(body);
        return json != null && json.RootElement.TryGetProperty("errors", out var errors)
            && errors.ValueKind == JsonValueKind.Object && errors.TryGetProperty("username", out _);
    }

    private static long? ErrorCode(string body)
    {
        using var json = ParseJson(body);
        return json != null && json.RootElement.TryGetProperty("code", out var code)
            && code.ValueKind == JsonValueKind.Number && code.TryGetInt64(out var value) ? value : null;
    }

    /// <summary>JSON-Objekt aus der Antwort, null wenn es keins ist (z.B. eine HTML-Fehlerseite).</summary>
    private static JsonDocument? ParseJson(string body)
    {
        try
        {
            var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind == JsonValueKind.Object)
            {
                return json;
            }

            json.Dispose();
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed record Answer(HttpStatusCode Status, string Text)
    {
        public bool Ok => (int)Status is >= 200 and < 300;
    }

    /// <summary>Datei als Anfrage-Inhalt, meldet beim Hochladen den Fortschritt.</summary>
    private sealed class ProgressContent(Stream file, IProgress<double>? progress) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            var buffer = new byte[65536];
            var total = Math.Max(1, file.Length);
            long sent = 0;
            int read;
            while ((read = await file.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                sent += read;

                // 100 % erst, wenn Discord geantwortet hat.
                progress?.Report(Math.Min(0.99, (double)sent / total));
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = file.Length;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                file.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
