using System.Text.RegularExpressions;
using ClipManager.Core.Editing;
using Whisper.net;

namespace ClipManager.Core.Media.Speech;

/// <summary>Ein erkannter Satz-Teil mit Wörtern (Zeiten in Sekunden ab Anfang der Samples).</summary>
public sealed record RecognizedSegment(double Start, double End, IReadOnlyList<CaptionWord> Words)
{
    public string Text => string.Join(' ', Words.Select(w => w.Text));
}

/// <summary>Spracherkennung mit Whisper (whisper.cpp über Whisper.net). Läuft komplett auf dem Rechner.</summary>
public static class SpeechRecognizer
{
    /// <summary>Unter dieser Lautstärke (RMS) ist ein Stück Stille; Whisper erfindet dort sonst gern Sätze.</summary>
    public const double SilenceRms = 0.004;

    /// <summary>Längste Zeile in Buchstaben (danach neue Zeile, gut lesbar im Video).</summary>
    public const int MaxLineChars = 42;

    /// <summary>Wo Whisper zuletzt gerechnet hat: „Grafikkarte“ oder „Prozessor“.</summary>
    public static string LastDevice { get; private set; } = "Prozessor";

    /// <summary>
    /// Sätze, die Whisper bei Stille oder Rauschen gern erfindet (aus Untertiteln im Training). Werden verworfen.
    /// </summary>
    private static readonly Regex Hallucination = new(
        @"^\W*(untertitel(ung)?\b.*|.*amara\.org.*|vielen dank (fürs|für's|für das) zu(sehen|schauen)\W*|thanks? (you )?for watching\W*|bis zum nächsten mal\W*|copyright.*|swr \d+|\.+|♪+)\W*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Erkennt Text in 16-kHz-Mono-Samples. language: "auto", "de", "en" …
    /// progress: 0..1 (Whisper meldet in Schritten).
    /// </summary>
    public static async Task<List<RecognizedSegment>> RecognizeAsync(
        string modelPath,
        float[] samples,
        string language,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var result = new List<RecognizedSegment>();
        if (samples.Length < SpeechAudio.Rate / 4)
        {
            return result;
        }

        // DTW-Zeiten: viel genauer als die normalen Token-Zeiten (die liegen oft eine Sekunde zu früh).
        var heads = Path.GetFileName(modelPath).Contains("turbo", StringComparison.OrdinalIgnoreCase)
            ? WhisperAlignmentHeadsPreset.LargeV3Turbo
            : Path.GetFileName(modelPath).Contains("small", StringComparison.OrdinalIgnoreCase) ? WhisperAlignmentHeadsPreset.Small
            : Path.GetFileName(modelPath).Contains("base", StringComparison.OrdinalIgnoreCase) ? WhisperAlignmentHeadsPreset.Base
            : WhisperAlignmentHeadsPreset.None;
        using var factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions
        {
            UseGpu = true,
            UseDtwTimeStamps = heads != WhisperAlignmentHeadsPreset.None,
            HeadsPreset = heads,
        });
        LastDevice = Whisper.net.LibraryLoader.RuntimeOptions.LoadedLibrary is { } lib && lib != Whisper.net.LibraryLoader.RuntimeLibrary.Cpu
            && lib != Whisper.net.LibraryLoader.RuntimeLibrary.CpuNoAvx
            ? "Grafikkarte"
            : "Prozessor";
        var builder = factory.CreateBuilder()
            .WithLanguage(string.IsNullOrWhiteSpace(language) ? "auto" : language)
            .WithTokenTimestamps()
            .SplitOnWord()
            .WithMaxSegmentLength(MaxLineChars)
            .WithNoSpeechThreshold(0.6f)
            .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 8));
        if (progress != null)
        {
            builder = builder.WithProgressHandler(p => progress.Report(Math.Clamp(p / 100.0, 0, 1)));
        }

        using var processor = builder.Build();
        await foreach (var segment in processor.ProcessAsync(samples, ct).ConfigureAwait(false))
        {
            var words = Words(segment.Tokens, segment.Start.TotalSeconds, segment.End.TotalSeconds);
            if (words.Count == 0)
            {
                continue;
            }

            var start = words[0].Start;
            var end = Math.Max(words[^1].End, start + 0.05);
            var text = string.Join(' ', words.Select(w => w.Text));
            // Lautstärke mit etwas Rand prüfen (Wort-Zeiten sind nicht aufs Sample genau)
            if (Hallucination.IsMatch(text) || SpeechAudio.Rms(samples, start - 0.5, end + 0.5) < SilenceRms || segment.NoSpeechProbability > 0.8f)
            {
                continue;
            }

            result.Add(new RecognizedSegment(start, end, words));
        }

        progress?.Report(1);
        return result;
    }

    /// <summary>
    /// Wörter aus Whisper-Teilstücken (Tokens): ein Teilstück mit Leerzeichen vorne beginnt ein neues Wort.
    /// Sonderzeichen-Tokens ([_BEG_], &lt;|de|&gt; …) fallen weg. Zeiten der Tokens sind in 10 ms.
    /// Gibt es DTW-Zeiten (genauer), beginnt ein Wort dort und endet, wo das nächste beginnt.
    /// </summary>
    public static List<CaptionWord> Words(IReadOnlyList<WhisperToken>? tokens, double segmentStart, double segmentEnd)
    {
        var words = new List<CaptionWord>();
        if (tokens == null)
        {
            return words;
        }

        var dtw = tokens.Any(t => t.DtwTimestamp >= 0 && !(t.Text ?? "").StartsWith("[_", StringComparison.Ordinal));
        foreach (var token in tokens)
        {
            var text = token.Text ?? "";
            if (text.Length == 0 || text.StartsWith("[_", StringComparison.Ordinal) || text.StartsWith("<|", StringComparison.Ordinal))
            {
                continue;
            }

            var start = dtw && token.DtwTimestamp >= 0 ? token.DtwTimestamp / 100.0 : Math.Clamp(token.Start / 100.0, segmentStart, segmentEnd);
            var end = dtw ? start + 0.05 : Math.Clamp(token.End / 100.0, start, segmentEnd);
            if (words.Count == 0 || char.IsWhiteSpace(text[0]))
            {
                var trimmed = text.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                words.Add(new CaptionWord { Text = trimmed, Start = start, End = end });
            }
            else
            {
                words[^1].Text += text.TrimEnd();
                words[^1].End = Math.Max(words[^1].End, end);
            }
        }

        // Zeiten ordnen: nie rückwärts, jedes Wort mindestens kurz sichtbar
        for (var i = 0; i < words.Count; i++)
        {
            if (i > 0 && words[i].Start < words[i - 1].Start)
            {
                words[i].Start = words[i - 1].Start;
            }

            words[i].End = Math.Max(words[i].End, words[i].Start + 0.05);
        }

        if (dtw)
        {
            // Wort endet, wo das nächste anfängt (höchstens 1 s); das letzte bekommt seine Satzzeichen-Zeit
            for (var i = 0; i + 1 < words.Count; i++)
            {
                words[i].End = Math.Clamp(words[i + 1].Start, words[i].Start + 0.05, words[i].Start + 1.0);
            }
        }

        return words.Where(w => w.Text.Any(char.IsLetterOrDigit) || w.Text.Length > 0 && words.Count == 1).ToList();
    }
}
