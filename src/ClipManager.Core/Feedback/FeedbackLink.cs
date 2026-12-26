using ClipManager.Core.Updates;

namespace ClipManager.Core.Feedback;

public enum FeedbackKind
{
    Wish,
    Bug,
    Praise,
}

/// <summary>
/// Adresse der vorausgefüllten GitHub-Seite.
/// <paramref name="TextToCopy"/> ist gesetzt, wenn der Text nicht in die Adresse passt: Er kommt dann in die
/// Zwischenablage, und auf der Seite steht, dass man ihn einfügen soll.
/// </summary>
public sealed record FeedbackPage(string Url, string? TextToCopy);

/// <summary>
/// Feedback geht als Eintrag (Issue) auf GitHub. Clippy schickt selbst nichts ab, sondern öffnet nur die ausgefüllte
/// Seite im Browser: So braucht es keinen geheimen Schlüssel, den jeder aus der exe auslesen könnte.
/// </summary>
public static class FeedbackLink
{
    public const int MaxTextLength = 1500;

    /// <summary>Längere Adressen öffnet Windows nicht zuverlässig (Grenze bei rund 2.080 Zeichen).</summary>
    public const int MaxUrlLength = 2000;

    public const string PasteHint = "(Bitte hier klicken, dann Strg+A und Strg+V drücken: Dein Text ist schon kopiert.)";

    private const int MaxTitleLength = 60;

    /// <summary>Alle offenen Einträge.</summary>
    public static string ListPage => UpdateChecker.RepositoryPage + "/issues";

    /// <param name="pcInfo">Version, Windows, Grafikkarte; null = nicht mitschicken.</param>
    public static FeedbackPage Build(FeedbackKind kind, string text, string? pcInfo)
    {
        text = text.Trim();
        var title = $"{Label(kind)}: {ShortTitle(text)}";
        // Als Code, sonst macht GitHub aus „Beta #63“ einen Verweis auf den PR
        var body = string.IsNullOrWhiteSpace(pcInfo) ? text : $"{text}\n\n---\n`{pcInfo.Replace('`', '\'')}`";
        var url = Url(title, body);
        return url.Length <= MaxUrlLength ? new FeedbackPage(url, null) : new FeedbackPage(Url(title, PasteHint), body);
    }

    public static string Label(FeedbackKind kind) => kind switch
    {
        FeedbackKind.Bug => "Fehler",
        FeedbackKind.Praise => "Lob",
        _ => "Wunsch",
    };

    /// <summary>Erste Zeile, höchstens 60 Zeichen, möglichst am Wortende gekürzt.</summary>
    internal static string ShortTitle(string text)
    {
        var line = text.Trim().Split('\n', '\r')[0].Trim();
        if (line.Length <= MaxTitleLength)
        {
            return line;
        }

        var cut = line.LastIndexOf(' ', MaxTitleLength);
        if (cut < MaxTitleLength / 2)
        {
            // Kein Wortende in Sicht: hart kürzen, aber kein Emoji zerteilen
            cut = char.IsHighSurrogate(line[MaxTitleLength - 1]) ? MaxTitleLength - 1 : MaxTitleLength;
        }

        return line[..cut].TrimEnd() + " …";
    }

    // Keine Labels mitgeben: Die darf nur setzen, wer im Projekt mitschreiben darf
    private static string Url(string title, string body) =>
        $"{ListPage}/new?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
}
