using System.Net;
using System.Net.Http.Headers;

namespace ClipManager.Core.Share;

/// <summary>Hochladen hat nicht geklappt. <see cref="Exception.Message"/> ist für den Nutzer gedacht.</summary>
public sealed class UploadException(string message) : Exception(message);

/// <summary>
/// Lädt einen Clip zu Catbox hoch und gibt den Link zurück. Mit Ablaufzeit über Litterbox (gleicher Betreiber, bis 1 GB),
/// für immer über Catbox (bis 200 MB). Ohne Konto, deshalb lässt sich ein Clip danach nicht wieder löschen.
/// Schnittstelle: https://catbox.moe/tools.php und https://litterbox.catbox.moe/tools.php
/// </summary>
public sealed class ClipUploader(HttpClient http)
{
    /// <summary>„Für immer“ in <see cref="Hours"/>.</summary>
    public const int Forever = 0;

    public const int DefaultHours = 72;

    private const long LitterboxBytes = 1_000_000_000;
    private const long CatboxBytes = 200_000_000;

    private static readonly Uri LitterboxApi = new("https://litterbox.catbox.moe/resources/internals/api.php");
    private static readonly Uri CatboxApi = new("https://catbox.moe/user/api.php");

    /// <summary>Wählbare Zeiten. Andere nimmt Litterbox nicht an.</summary>
    public static IReadOnlyList<int> Hours { get; } = [1, 12, 24, 72, Forever];

    /// <summary>Gültige Zeit, auch wenn in den Einstellungen Unsinn steht.</summary>
    public static int ValidHours(int hours) => Hours.Contains(hours) ? hours : DefaultHours;

    /// <summary>
    /// Lässt sich die Zeit gerade wählen? Litterbox (alles mit Ablauf) fällt zurzeit aus, bei Kev ging nur „Für immer“
    /// (28.12.2026). Geht es wieder, reicht hier true, die gemerkte Zeit ist noch da.
    /// </summary>
    public static bool IsAvailable(int hours) => hours == Forever;

    /// <summary>Die Zeit, die im Fenster vorgewählt ist: die gewünschte, wenn sie gerade geht, sonst „Für immer“.</summary>
    public static int Selectable(int hours) => IsAvailable(ValidHours(hours)) ? ValidHours(hours) : Forever;

    /// <summary>Tooltip an den ausgegrauten Zeiten.</summary>
    public static string UnavailableText =>
        Tr("Geht gerade nicht, der Dienst dafür (Litterbox) fällt zurzeit aus.", "Not available right now, the service behind it (Litterbox) is currently down.");

    /// <summary>So groß darf der Clip sein.</summary>
    public static long MaxBytes(int hours) => ValidHours(hours) == Forever ? CatboxBytes : LitterboxBytes;

    /// <summary>Limit fürs Exportieren in MB, so wie der Export rechnet (1024 × 1024).</summary>
    public static double ExportLimitMb(int hours) => Math.Floor(MaxBytes(hours) / (1024d * 1024));

    /// <summary>Text für Knöpfe und Menüs.</summary>
    public static string Label(int hours) => hours switch
    {
        Forever => Tr("Für immer", "Forever"),
        1 => Tr("1 Stunde", "1 hour"),
        < 24 => Tr($"{hours} Stunden", $"{hours} hours"),
        24 => Tr("1 Tag", "1 day"),
        _ => Tr($"{hours / 24} Tage", $"{hours / 24} days"),
    };

    /// <summary>Ist das ein Link, wie ihn der Anbieter ausgibt? Nur solche werden gemerkt und geöffnet.</summary>
    public static bool IsLink(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && uri.Host is "files.catbox.moe" or "litter.catbox.moe"
        && uri.AbsolutePath.Length > 1;

    /// <summary>
    /// Lädt die Datei hoch. <paramref name="progress"/> läuft von 0 bis 1. Wird nie von selbst wiederholt:
    /// Nach einem Abbruch weiß man nicht, ob der Clip schon online ist.
    /// </summary>
    public async Task<string> UploadAsync(string path, int hours, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        hours = ValidHours(hours);
        FileStream file;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Datei zum Hochladen nicht lesbar ({ex.GetType().Name})");
            throw new UploadException(Tr("Die fertige Datei lässt sich nicht lesen. Mach den Clip bitte nochmal.", "The finished file can't be read. Please create the clip again."));
        }

        using var content = BuildContent(file, hours, progress);
        if (file.Length > MaxBytes(hours))
        {
            throw new UploadException(TooLarge);
        }

        HttpStatusCode status;
        string answer;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, hours == Forever ? CatboxApi : LitterboxApi) { Content = content };
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            status = response.StatusCode;
            answer = (await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
        }
        catch (HttpRequestException ex)
        {
            Log.Error($"Catbox nicht erreichbar ({ex.HttpRequestError})");
            throw new UploadException(
                ex.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError
                    ? Tr("Catbox ist nicht erreichbar. Prüf dein Internet. Manche Anbieter und Schutzprogramme sperren die Seite auch.", "Catbox can't be reached. Check your internet connection. Some providers and security programs also block the site.")
                    : Tr("Die Verbindung ist beim Hochladen abgebrochen. Versuch es nochmal.", "The connection was lost during the upload. Try again."));
        }
        catch (IOException ex)
        {
            Log.Error($"Hochladen abgebrochen ({ex.GetType().Name})");
            throw new UploadException(Tr("Die Verbindung ist beim Hochladen abgebrochen. Versuch es nochmal.", "The connection was lost during the upload. Try again."));
        }

        if (status == HttpStatusCode.OK && IsLink(answer))
        {
            progress?.Report(1);
            return answer;
        }

        throw Failure(status, answer, hours);
    }

    private static string TooLarge => Tr("Der Clip ist zu groß zum Hochladen. Kürzer schneiden hilft.", "The clip is too large to upload. Try trimming it.");

    private static UploadException Failure(HttpStatusCode status, string answer, int hours)
    {
        // Mit Status 200 oder 412 kommt „Invalid uploader“, wenn Catbox den Anschluss nicht mag (vor allem VPNs).
        var refused = answer.Contains("invalid uploader", StringComparison.OrdinalIgnoreCase);

        // Ein Link in einer unerwarteten Antwort gehört nicht ins Log.
        Log.Error($"Catbox hat abgelehnt: HTTP {(int)status}{(refused ? ", Invalid uploader" : string.Empty)}, {answer.Length} Zeichen");
        return new UploadException(status switch
        {
            _ when refused => Tr("Catbox nimmt von deinem Internet-Anschluss gerade nichts an. Falls du ein VPN benutzt, schalte es kurz aus.", "Catbox isn't accepting anything from your internet connection right now. If you use a VPN, turn it off for a moment."),
            HttpStatusCode.RequestEntityTooLarge => TooLarge,
            HttpStatusCode.TooManyRequests => Tr("Gerade zu viel hochgeladen. Warte kurz und versuch es nochmal.", "Too many uploads right now. Wait a moment and try again."),
            // Litterbox lehnt seit Oktober 2026 immer wieder für Stunden echte Dateien mit 500 ab (auch bei anderen Programmen).
            HttpStatusCode.OK or >= HttpStatusCode.InternalServerError when hours != Forever => Tr(
                $"Der Server für Links mit Ablaufzeit nimmt gerade nichts an (Fehler {(int)status}). Versuch es später nochmal. „Für immer“ läuft über einen anderen Server und kann trotzdem gehen.",
                $"The server for links that expire isn't accepting anything right now (error {(int)status}). Try again later. “Forever” uses a different server and may still work."),
            HttpStatusCode.OK or >= HttpStatusCode.InternalServerError => Tr(
                $"Catbox hat gerade Probleme (Fehler {(int)status}). Versuch es später nochmal.",
                $"Catbox is having problems right now (error {(int)status}). Try again later."),
            _ => Tr($"Catbox hat den Clip nicht angenommen (Fehler {(int)status}).", $"Catbox didn't accept the clip (error {(int)status})."),
        });
    }

    private static MultipartFormDataContent BuildContent(Stream file, int hours, IProgress<double>? progress)
    {
        var boundary = "clippy-" + Guid.NewGuid().ToString("N");
        var form = new MultipartFormDataContent(boundary);
        form.Headers.Remove("Content-Type");
        form.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=" + boundary);
        Field("reqtype", "fileupload");
        if (hours != Forever)
        {
            Field("time", hours + "h");
        }

        // Der echte Dateiname bleibt hier: Der Anbieter vergibt sowieso einen eigenen.
        var content = new ProgressContent(file, progress);
        content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"fileToUpload\"", FileName = "\"clip.mp4\"" };
        form.Add(content);
        return form;

        void Field(string name, string value)
        {
            var text = new StringContent(value);
            text.Headers.ContentType = null;
            text.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = $"\"{name}\"" };
            form.Add(text);
        }
    }
}
