using System.Text;
using System.Text.RegularExpressions;

namespace ClipManager.Core.Feedback;

/// <summary>
/// Macht das Fehler-Log fertig zum Verschicken: nur das Ende, ohne Pfade, Clip-Namen, Windows-Name und Geheimes.
/// Im Zweifel fliegt lieber zu viel raus.
/// </summary>
public static partial class FeedbackLog
{
    /// <summary>So viel vom Ende wird höchstens mitgeschickt.</summary>
    public const int MaxLength = 60_000;

    /// <summary>Kürzere Namen kommen auch in normalen Wörtern vor.</summary>
    private const int MinClipName = 4;

    /// <summary>Liest und säubert das Log; null, wenn es keins gibt oder es nicht lesbar ist.</summary>
    public static string? Read(string? path, IEnumerable<string> privateNames, IEnumerable<string> clipNames)
    {
        if (path == null)
        {
            return null;
        }

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file, Encoding.UTF8);
            var text = Clean(reader.ReadToEnd(), privateNames, clipNames);
            return text.Length == 0 ? null : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <param name="privateNames">Windows-Name, Name des PCs.</param>
    /// <param name="clipNames">Dateinamen (ohne Endung) und eigene Namen der Clips.</param>
    public static string Clean(string log, IEnumerable<string> privateNames, IEnumerable<string> clipNames)
    {
        var text = Tail(log.ReplaceLineEndings("\n").Trim());
        text = Secret().Replace(text, "<geheim>");
        text = QuotedPath().Replace(text, m => $"\"{Placeholder(m.Value)}\"");
        text = BarePath().Replace(text, m => Placeholder(m.Value));

        // Längste zuerst: „Clip 1“ darf „Clip 12“ nicht anknabbern
        foreach (var name in clipNames.Where(n => n.Trim().Length >= MinClipName).Distinct().OrderByDescending(n => n.Length))
        {
            text = text.Replace(name, "<Clip>", StringComparison.OrdinalIgnoreCase);
        }

        foreach (var name in privateNames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().OrderByDescending(n => n.Length))
        {
            text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name)}(?![\p{{L}}\p{{N}}])", "<Name>", RegexOptions.IgnoreCase);
        }

        return text;
    }

    private static string Tail(string text)
    {
        if (text.Length <= MaxLength)
        {
            return text;
        }

        // Nur ganze Zeilen, damit am Anfang kein halber Pfad steht
        var start = text.IndexOf('\n', text.Length - MaxLength);
        return start < 0 ? string.Empty : text[(start + 1)..];
    }

    private static string Placeholder(string path)
    {
        var extension = Extension().Match(path);
        return extension.Success ? $"<Pfad {extension.Value.ToLowerInvariant()}>" : "<Pfad>";
    }

    [GeneratedRegex(@"https?://\S*webhooks\S*|\b(?:github_pat_|gh[a-z]_)\w+", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();

    [GeneratedRegex("\"(?:file:///?)?(?:[A-Za-z]:[\\\\/]|\\\\\\\\)[^\"\\n]*\"")]
    private static partial Regex QuotedPath();

    // Ohne Anführungszeichen ist das Ende nicht zu erkennen (Leerzeichen und Hochkommas sind in Namen erlaubt), also bis
    // zum nächsten Zeichen, das in keinem Pfad vorkommen darf (ein zweiter Pfad dahinter geht gleich mit weg). Pfade vom Bau-Rechner (D:\a\clip-manager\…) bleiben:
    // Sie zeigen, in welcher Zeile vom Programm der Fehler war.
    [GeneratedRegex(@"(?<![A-Za-z])(?!D:\\a\\clip-manager\\)(?:[A-Za-z]:[\\/]|\\\\)(?:[^""<>|*?:\n]|:(?=[\\/]))*")]
    private static partial Regex BarePath();

    // Nur bekannte Endungen, sonst bliebe von „Max.Mustermann“ ein Stück Name stehen
    [GeneratedRegex(@"\.(?:mp4|mkv|mov|avi|webm|flv|ts|gif|png|jpe?g|webp|bmp|mp3|wav|ogg|flac|m4a|exe|dll|vst3|json|xml|txt|ini|lua|db|onnx|zip|cmd)(?![\p{L}\p{N}])(?=[^\\/.]*\.?$)", RegexOptions.IgnoreCase)]
    private static partial Regex Extension();
}
