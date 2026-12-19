using System.Text.RegularExpressions;

namespace ClipManager.Core.Editing;

/// <summary>
/// Änderungen an Untertiteln von Hand: Text an einer Stelle einfügen, Zeile teilen/verbinden, Zeiten setzen,
/// Wörter überall ersetzen, neue Person. Alles ohne Oberfläche (testbar), die Karte ruft es auf.
/// </summary>
public static class CaptionEditing
{
    /// <summary>Länge einer neu eingefügten Zeile.</summary>
    public const double NewLineSeconds = 2;

    /// <summary>Kürzeste Zeile (sonst wäre sie kaum zu sehen).</summary>
    public const double MinLineSeconds = 0.3;

    /// <summary>Farben für neue Personen (gleich wie bei der Erkennung).</summary>
    public static readonly IReadOnlyList<string> Palette = new[] { "#FFD54A", "#4FC3F7", "#FF8A65", "#A5E36B", "#F48FB1", "#C3A6FF", "#FFFFFF", "#7DF9FF" };

    /// <summary>
    /// Neue Zeile ab <paramref name="at"/> (2 s, höchstens bis <paramref name="limit"/> bzw. bis zur nächsten Zeile).
    /// Gibt den Index der neuen Zeile zurück (Liste bleibt nach Zeit sortiert).
    /// </summary>
    public static int AddLine(CaptionData data, double at, string speaker, string text, double limit = double.MaxValue)
    {
        var next = data.Lines.Where(l => l.Start > at + 0.05).Select(l => l.Start).DefaultIfEmpty(double.MaxValue).Min();
        var end = Math.Min(Math.Min(at + NewLineSeconds, limit), next);
        if (end - at < MinLineSeconds)
        {
            end = at + MinLineSeconds;
        }

        var parts = Parts(text);
        if (parts.Length == 0)
        {
            parts = new[] { "Text" };
        }

        var line = new CaptionLine { Start = at, End = end, Speaker = speaker, Words = CaptionLine.Spread(parts, at, end) };
        data.Lines.Add(line);
        data.Lines.Sort((a, b) => a.Start.CompareTo(b.Start));
        return data.Lines.IndexOf(line);
    }

    /// <summary>
    /// Teilt eine Zeile bei <paramref name="at"/>: Wörter, die vorher anfangen, bleiben vorne. Liegt die Stelle
    /// nicht zwischen zwei Wörtern, wird in der Mitte geteilt. Einzelne Wörter lassen sich nicht teilen (false).
    /// </summary>
    public static bool Split(CaptionData data, int index, double at)
    {
        if (index < 0 || index >= data.Lines.Count || data.Lines[index].Words.Count < 2)
        {
            return false;
        }

        var line = data.Lines[index];
        var cut = line.Words.FindIndex(w => w.Start >= at);
        if (cut <= 0)
        {
            cut = line.Words.Count / 2;
        }

        var second = new CaptionLine
        {
            Speaker = line.Speaker,
            Words = line.Words.Skip(cut).ToList(),
            End = line.End,
        };
        second.Start = second.Words[0].Start;
        line.Words = line.Words.Take(cut).ToList();
        line.End = Math.Max(line.Words[^1].End, line.Start + 0.05);
        data.Lines.Insert(index + 1, second);
        return true;
    }

    /// <summary>Hängt die nächste Zeile an diese an (Person dieser Zeile bleibt).</summary>
    public static bool MergeWithNext(CaptionData data, int index)
    {
        if (index < 0 || index + 1 >= data.Lines.Count)
        {
            return false;
        }

        var line = data.Lines[index];
        var next = data.Lines[index + 1];
        line.Words.AddRange(next.Words);
        line.End = Math.Max(line.End, next.End);
        data.Lines.RemoveAt(index + 1);
        return true;
    }

    /// <summary>
    /// Setzt Anfang oder Ende einer Zeile (z. B. auf den Abspielkopf). Wortzeiten werden mitgezogen
    /// (gleiche Reihenfolge, gestaucht/gestreckt). false, wenn die Zeile dann kürzer als 0,3 s wäre.
    /// </summary>
    public static bool SetTimes(CaptionData data, int index, double start, double end)
    {
        if (index < 0 || index >= data.Lines.Count || end - start < MinLineSeconds)
        {
            return false;
        }

        var line = data.Lines[index];
        var oldStart = line.Start;
        var oldLength = Math.Max(0.001, line.End - line.Start);
        var scale = (end - start) / oldLength;
        foreach (var w in line.Words)
        {
            w.Start = start + (w.Start - oldStart) * scale;
            w.End = start + (w.End - oldStart) * scale;
            w.Start = Math.Clamp(w.Start, start, end);
            w.End = Math.Clamp(w.End, w.Start, end);
        }

        line.Start = start;
        line.End = end;
        data.Lines.Sort((a, b) => a.Start.CompareTo(b.Start));
        return true;
    }

    /// <summary>
    /// Ersetzt ein Wort oder mehrere Wörter überall (ganze Wörter, Groß-/Kleinschreibung egal, Satzzeichen
    /// am Wort bleiben). Gibt zurück, wie oft ersetzt wurde.
    /// </summary>
    public static int ReplaceAll(CaptionData data, string find, string replace)
    {
        var findParts = Parts(find);
        var replaceParts = Parts(replace);
        if (findParts.Length == 0)
        {
            return 0;
        }

        var count = 0;
        foreach (var line in data.Lines)
        {
            for (var i = 0; i + findParts.Length <= line.Words.Count; i++)
            {
                if (!Enumerable.Range(0, findParts.Length).All(k => Core(line.Words[i + k].Text).Equals(Core(findParts[k]), StringComparison.CurrentCultureIgnoreCase)))
                {
                    continue;
                }

                var first = line.Words[i];
                var last = line.Words[i + findParts.Length - 1];
                var lead = Leading(first.Text);
                var trail = Trailing(last.Text);
                var start = first.Start;
                var end = last.End;
                line.Words.RemoveRange(i, findParts.Length);
                if (replaceParts.Length > 0)
                {
                    var words = CaptionLine.Spread(replaceParts, start, end);
                    words[0].Text = lead + words[0].Text;
                    words[^1].Text += trail;
                    line.Words.InsertRange(i, words);
                    i += words.Count - 1;
                }
                else
                {
                    i--;
                }

                count++;
            }
        }

        data.Lines.RemoveAll(l => l.Words.Count == 0);
        return count;
    }

    /// <summary>Wie oft ein Wort (oder eine Wortfolge) vorkommt, für die Vorschau beim Ersetzen.</summary>
    public static int Count(CaptionData data, string find) => ReplaceAll(data.Clone(), find, find);

    /// <summary>Legt eine neue Person an (Name „Person N“, nächste freie Farbe) und gibt ihre Id zurück.</summary>
    public static string AddSpeaker(CaptionData data, string? name = null, int track = -1)
    {
        var n = 1;
        while (data.Speakers.Any(s => s.Id == $"m{n}"))
        {
            n++;
        }

        var used = data.Speakers.Select(s => s.Color.ToUpperInvariant()).ToHashSet();
        var color = Palette.FirstOrDefault(c => !used.Contains(c)) ?? Palette[data.Speakers.Count % Palette.Count];
        var number = data.Speakers.Count + 1;
        while (data.Speakers.Any(s => s.Name == $"Person {number}"))
        {
            number++;
        }

        data.Speakers.Add(new CaptionSpeaker { Id = $"m{n}", Name = string.IsNullOrWhiteSpace(name) ? $"Person {number}" : name.Trim(), Color = color, Track = track });
        return $"m{n}";
    }

    /// <summary>
    /// Legt zwei Personen zusammen (die KI hat eine Stimme doppelt gesehen): alle Zeilen von <paramref name="from"/>
    /// gehören danach <paramref name="into"/>, <paramref name="from"/> verschwindet aus der Liste. Gibt die Zahl der Zeilen zurück.
    /// </summary>
    public static int MergeSpeakers(CaptionData data, string from, string into)
    {
        if (from == into || data.FindSpeaker(from) is not { } gone || data.FindSpeaker(into) is null)
        {
            return 0;
        }

        var moved = 0;
        foreach (var line in data.Lines.Where(l => l.Speaker == from))
        {
            line.Speaker = into;
            moved++;
        }

        data.Speakers.Remove(gone);
        return moved;
    }

    /// <summary>Längste Zeile einer Person (zum Anhören, wer das ist), null wenn sie keine hat.</summary>
    public static CaptionLine? LongestLine(CaptionData data, string speaker, double from = double.MinValue, double to = double.MaxValue) =>
        data.Lines.Where(l => l.Speaker == speaker && l.End > from && l.Start < to).MaxBy(l => l.End - l.Start);

    private static string[] Parts(string? text) => (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static readonly Regex Edge = new(@"^(\W*)(.*?)(\W*)$", RegexOptions.CultureInvariant);

    private static string Core(string word) => Edge.Match(word).Groups[2].Value;

    private static string Leading(string word) => Edge.Match(word).Groups[1].Value;

    private static string Trailing(string word) => Edge.Match(word).Groups[3].Value;
}
