using System.Text.RegularExpressions;
using ClipManager.Core.Editing;
using Whisper.net;

namespace ClipManager.Core.Media.Speech;

/// <summary>Ein erkannter Satz-Teil mit Wörtern (Zeiten in Sekunden ab Anfang der Samples).</summary>
public sealed record RecognizedSegment(double Start, double End, IReadOnlyList<CaptionWord> Words)
{
    public string Text => string.Join(' ', Words.Select(w => w.Text));
}

/// <summary>Einstellungen für einen Erkennungs-Lauf.</summary>
/// <param name="BeamSize">1 = schnell (immer das wahrscheinlichste Wort), 5 = Strahlsuche (genauer, langsamer).</param>
/// <param name="Prompt">Hinweis-Text für Whisper (Schreibweise, Wörter), leer = keiner.</param>
public sealed record SpeechOptions(int BeamSize = 1, string? Prompt = null, bool Gpu = true)
{
    /// <summary>Standard je Modell: die großen Modelle („Genau“) suchen mit Strahlsuche.</summary>
    public static SpeechOptions For(string modelPath, string? words = null) =>
        new(Path.GetFileName(modelPath).Contains("large", StringComparison.OrdinalIgnoreCase) ? 5 : 1, PromptFor(words));

    /// <summary>
    /// Hinweis-Text aus „Namen &amp; Wörter“ (durch Komma, Zeilen oder Leerzeichen getrennt): „Kev, Jonas, Valorant.“
    /// Whisper liest ihn wie Text, der vorher gesagt wurde, und schreibt diese Wörter dann eher richtig.
    /// Höchstens 40 Wörter (Whisper nimmt nur ~220 Zeichen-Teile als Hinweis).
    /// </summary>
    public static string? PromptFor(string? words)
    {
        var parts = (words ?? "").Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .SelectMany(p => p.Contains(' ') && p.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 3 ? p.Split(' ', StringSplitOptions.RemoveEmptyEntries) : new[] { p })
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Take(40)
            .ToList();
        return parts.Count == 0 ? null : string.Join(", ", parts) + ".";
    }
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

    /// <summary>Längstes Stück, das Whisper am Stück bekommt (Whisper sieht immer 30 s; Rest bleibt Luft).</summary>
    public const double MaxChunkSeconds = 25;

    /// <summary>Ab dieser Länge wird an der nächsten Pause geschnitten.</summary>
    public const double MinChunkSeconds = 8;

    /// <summary>
    /// Erkennt Text in 16-kHz-Mono-Samples. language: "auto", "de", "en" …
    /// progress: 0..1. Der Ton wird an Pausen in Stücke bis 25 s geteilt, jedes Stück wird für sich erkannt
    /// (ohne den Text davor als Hinweis): Whisper hörte sonst nach einer Verwechslung oft ganz auf oder
    /// wiederholte sich. Ganz stille Stücke werden übersprungen.
    /// </summary>
    public static async Task<List<RecognizedSegment>> RecognizeAsync(
        string modelPath,
        float[] samples,
        string language,
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        SpeechOptions? options = null)
    {
        options ??= SpeechOptions.For(modelPath);
        var result = new List<RecognizedSegment>();
        if (samples.Length < SpeechAudio.Rate / 4)
        {
            return result;
        }

        // DTW-Zeiten: viel genauer als die normalen Token-Zeiten (die liegen oft eine Sekunde zu früh).
        var heads = HeadsFor(modelPath);
        using var factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions
        {
            UseGpu = options.Gpu,
            UseDtwTimeStamps = heads != WhisperAlignmentHeadsPreset.None,
            HeadsPreset = heads,
        });
        LastDevice = Whisper.net.LibraryLoader.RuntimeOptions.LoadedLibrary is { } lib && lib != Whisper.net.LibraryLoader.RuntimeLibrary.Cpu
            && lib != Whisper.net.LibraryLoader.RuntimeLibrary.CpuNoAvx
            ? "Grafikkarte"
            : "Prozessor";

        var chunks = Chunks(samples);
        var total = Math.Max(1, chunks.Sum(c => c.Length));
        var done = 0;
        foreach (var (from, length) in chunks)
        {
            ct.ThrowIfCancellationRequested();
            var piece = new float[length];
            Array.Copy(samples, from, piece, 0, length);
            var offset = from / (double)SpeechAudio.Rate;
            var doneBefore = done;
            var builder = factory.CreateBuilder()
                .WithLanguage(string.IsNullOrWhiteSpace(language) ? "auto" : language)
                .WithTokenTimestamps()
                .SplitOnWord()
                .WithMaxSegmentLength(MaxLineChars)
                .WithNoSpeechThreshold(0.6f)
                .WithNoContext()
                .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 8));
            if (options.BeamSize > 1)
            {
                builder = builder.WithBeamSearchSamplingStrategy(b => b.WithBeamSize(options.BeamSize));
            }

            if (!string.IsNullOrWhiteSpace(options.Prompt))
            {
                builder = builder.WithPrompt(options.Prompt);
            }

            if (progress != null)
            {
                builder = builder.WithProgressHandler(p =>
                    progress.Report(Math.Clamp((doneBefore + length * Math.Clamp(p / 100.0, 0, 1)) / total, 0, 1)));
            }

            using (var processor = builder.Build())
            {
                await foreach (var segment in processor.ProcessAsync(piece, ct).ConfigureAwait(false))
                {
                    var words = Words(segment.Tokens, segment.Start.TotalSeconds, segment.End.TotalSeconds);
                    if (words.Count == 0)
                    {
                        continue;
                    }

                    foreach (var w in words)
                    {
                        w.Start += offset;
                        w.End += offset;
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
            }

            done += length;
            progress?.Report(Math.Clamp(done / (double)total, 0, 1));
        }

        progress?.Report(1);
        return result;
    }

    private static WhisperAlignmentHeadsPreset HeadsFor(string modelPath)
    {
        var name = Path.GetFileName(modelPath);
        return name.Contains("turbo", StringComparison.OrdinalIgnoreCase) ? WhisperAlignmentHeadsPreset.LargeV3Turbo
            : name.Contains("large-v3", StringComparison.OrdinalIgnoreCase) ? WhisperAlignmentHeadsPreset.LargeV3
            : name.Contains("small", StringComparison.OrdinalIgnoreCase) ? WhisperAlignmentHeadsPreset.Small
            : name.Contains("base", StringComparison.OrdinalIgnoreCase) ? WhisperAlignmentHeadsPreset.Base
            : WhisperAlignmentHeadsPreset.None;
    }

    /// <summary>
    /// Teilt den Ton an Pausen in Stücke (Start-Sample, Länge): ab 8 s an der nächsten Pause (0,3 s leise),
    /// spätestens nach 25 s an der leisesten Stelle der letzten 5 s. Stücke ohne Sprache (alles unter der
    /// Stille-Grenze) fallen weg. Leise = unter 15 % der typischen Sprach-Lautstärke, mindestens <see cref="SilenceRms"/>.
    /// </summary>
    public static List<(int From, int Length)> Chunks(float[] samples)
    {
        const int frame = SpeechAudio.Rate / 50; // 20 ms
        var frames = samples.Length / frame + (samples.Length % frame > 0 ? 1 : 0);
        var rms = new double[frames];
        for (var f = 0; f < frames; f++)
        {
            double sum = 0;
            var a = f * frame;
            var b = Math.Min(samples.Length, a + frame);
            for (var i = a; i < b; i++)
            {
                sum += samples[i] * samples[i];
            }

            rms[f] = Math.Sqrt(sum / Math.Max(1, b - a));
        }

        var loud = rms.Where(r => r >= SilenceRms).OrderBy(r => r).ToArray();
        var speech = loud.Length == 0 ? SilenceRms : loud[(int)(loud.Length * 0.8)];
        var quiet = Math.Max(SilenceRms, speech * 0.15);
        var minFrames = (int)(MinChunkSeconds * 50);
        var maxFrames = (int)(MaxChunkSeconds * 50);
        const int pauseFrames = 15; // 0,3 s

        var cuts = new List<int> { 0 };
        var run = 0;
        for (var f = 0; f < frames; f++)
        {
            run = rms[f] < quiet ? run + 1 : 0;
            var length = f - cuts[^1];
            if (length >= minFrames && run >= pauseFrames)
            {
                cuts.Add(f - run / 2);
                run = 0;
            }
            else if (length >= maxFrames)
            {
                // keine Pause gefunden: leiseste Stelle der letzten 5 s
                var best = f;
                for (var g = f; g > f - 250 && g > cuts[^1] + minFrames; g--)
                {
                    if (rms[g] < rms[best])
                    {
                        best = g;
                    }
                }

                cuts.Add(best);
                run = 0;
                f = best;
            }
        }

        cuts.Add(frames);
        var chunks = new List<(int From, int Length)>();
        for (var i = 0; i + 1 < cuts.Count; i++)
        {
            var from = cuts[i] * frame;
            var to = Math.Min(samples.Length, cuts[i + 1] * frame);
            var hasSpeech = false;
            for (var f = cuts[i]; f < cuts[i + 1] && !hasSpeech; f++)
            {
                hasSpeech = rms[f] >= quiet && rms[f] >= SilenceRms * 2;
            }

            if (to - from >= SpeechAudio.Rate / 4 && hasSpeech)
            {
                chunks.Add((from, to - from));
            }
        }

        return chunks;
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
