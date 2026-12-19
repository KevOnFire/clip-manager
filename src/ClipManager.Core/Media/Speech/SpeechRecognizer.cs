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
    /// <summary>Stellen mit Sprache, aus denen kein Text kam, einzeln nochmal erkennen.</summary>
    public bool Refill { get; init; } = true;

    /// <summary>Lärm zwischen den Sprach-Stellen leiser machen, bevor Whisper ihn hört.</summary>
    public bool Gate { get; init; }

    /// <summary>Den sicher erkannten Text des vorigen Stücks als Hinweis mitgeben (Namen, Schreibweise bleiben gleich).</summary>
    public bool Context { get; init; }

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
    /// <summary>
    /// Unter dieser Lautstärke (RMS, −66 dB) ist ein Stück wirklich still; Whisper erfindet dort sonst gern Sätze.
    /// Früher 0,004 (−48 dB): damit flogen leise aufgenommene Stimmen samt richtig erkanntem Text raus
    /// (im Test mit echten, nicht lauter gemachten Aufnahmen fehlte so das Satzende). Ob geredet wird, entscheidet jetzt
    /// die Sprach-Erkennung (<see cref="SpeechActivity"/>).
    /// </summary>
    public const double SilenceRms = 0.0005;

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

    /// <summary>Geräusch-Beschreibungen wie *Groan*, [Musik], (lacht), ♪ – sind keine gesprochenen Wörter.</summary>
    private static readonly Regex SoundTag = new(@"^\W*([\*\[\(♪].*[\*\]\)♪]|♪+)\W*$", RegexOptions.CultureInvariant);

    /// <summary>Längstes Stück, das Whisper am Stück bekommt (Whisper sieht immer 30 s; Rest bleibt Luft).</summary>
    public const double MaxChunkSeconds = 25;

    /// <summary>Pausen ab dieser Länge trennen zwei Stücke (darin wäre nur Lärm, Whisper erfindet dort gern etwas).</summary>
    public const double MaxGapInChunk = 2.0;

    /// <summary>Luft vor und nach der Sprache in jedem Stück (Whisper verschluckt sonst das erste Wort).</summary>
    public const double ChunkPadding = 0.4;

    /// <summary>Liegt das erste Wort eines Satzes so weit vor dem zweiten, hat DTW es falsch gelegt.</summary>
    public const double MaxFirstWordLead = 1.5;

    /// <summary>Ungefähre Sprechdauer eines Worts (für Zeiten, die korrigiert werden müssen): 0,1 s + 0,07 s je Buchstabe, max. 0,8 s.</summary>
    internal static double SpokenSeconds(string word) => Math.Min(0.8, 0.1 + 0.07 * word.Count(char.IsLetterOrDigit));

    /// <summary>Lücken ab dieser Länge (Sprache ohne erkannte Wörter) werden einzeln nochmal erkannt.</summary>
    public const double RefillMinSeconds = 1.0;

    /// <summary>Was beim zweiten Versuch herauskommt, zählt nur, wenn Whisper sich im Schnitt so sicher ist.</summary>
    public const double RefillMinConfidence = 0.45;

    /// <summary>
    /// Erkennt Text in 16-kHz-Mono-Samples. language: "auto", "de", "en" …, progress: 0..1.
    /// Ablauf: wo geredet wird (<paramref name="activity"/>, sonst aus der Lautstärke), daraus Stücke bis 25 s, jedes Stück
    /// für sich erkennen (ohne den Text davor, Whisper verrannte sich sonst und hörte auf). Danach jede Stelle mit Sprache,
    /// aus der kein Text kam, einzeln nochmal (Whisper überspringt bei undeutlichen Stimmen sonst ganze Sätze), und zuletzt
    /// Erfundenes raus (Lärm-Stellen, typische Untertitel-Sätze, Geräusch-Beschreibungen, Wiederholungs-Schleifen).
    /// </summary>
    public static async Task<List<RecognizedSegment>> RecognizeAsync(
        string modelPath,
        float[] samples,
        string language,
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        SpeechOptions? options = null,
        SpeechActivity? activity = null)
    {
        options ??= SpeechOptions.For(modelPath);
        if (samples.Length < SpeechAudio.Rate / 4)
        {
            return new List<RecognizedSegment>();
        }

        activity ??= SpeechActivity.FromLevel(samples);
        var regions = activity.Regions();
        var seconds = samples.Length / (double)SpeechAudio.Rate;
        var plan = PlanChunks(regions, samples);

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

        // 1. Stücke erkennen (bis 90 % des Fortschritts)
        var found = new List<Decoded>();
        var total = Math.Max(0.1, plan.Sum(c => c.To - c.From));
        var done = 0.0;
        string? previous = null;
        foreach (var chunk in plan)
        {
            ct.ThrowIfCancellationRequested();
            var before = done;
            var length = chunk.To - chunk.From;
            var chunkOptions = options.Context && previous != null ? options with { Prompt = JoinPrompt(options.Prompt, previous) } : options;
            var decoded = await DecodeAsync(factory, samples, chunk, regions, language, chunkOptions,
                p => progress?.Report(Math.Clamp((before + length * p) / total * 0.9, 0, 0.9)), ct).ConfigureAwait(false);
            found.AddRange(decoded);
            var chunkWords = decoded.SelectMany(d => d.Segment.Words).ToList();
            previous = chunkWords.Count > 0 && chunkWords.Average(w => w.Confidence ?? 1) >= 0.7
                ? string.Join(' ', chunkWords.Select(w => w.Text))
                : null;
            done += length;
            progress?.Report(Math.Clamp(done / total * 0.9, 0, 0.9));
        }

        // 2. Übersprungene Sprache einzeln nochmal
        if (options.Refill)
        {
            var gaps = Uncovered(regions, activity, found.SelectMany(d => d.Segment.Words).ToList(), seconds);
            for (var g = 0; g < gaps.Count; g++)
            {
                ct.ThrowIfCancellationRequested();
                var gap = gaps[g];
                var again = await DecodeAsync(factory, samples, gap.Window, regions, language, options, null, ct).ConfigureAwait(false);
                var words = found.SelectMany(d => d.Segment.Words).ToList();
                // nur Wörter in der Lücke, die nicht schon erkannt sind
                var keep = again.SelectMany(d => d.Segment.Words).Where(w =>
                {
                    var mid = (w.Start + w.End) / 2;
                    return mid >= gap.Part.Start - 0.3 && mid <= gap.Part.End + 0.3 && !words.Any(o => mid >= o.Start - 0.1 && mid <= o.End + 0.1);
                }).ToList();
                // Aus kurzem Ton ohne Zusammenhang erfindet Whisper gern ganze Sätze: nur nehmen, wenn es sich sicher ist
                // und nicht mehr Wörter herauskommen, als in die Zeit passen
                if (keep.Count > 0 && keep.Average(w => w.Confidence ?? 1) >= RefillMinConfidence
                    && keep.Count <= 4.5 * (gap.Part.Length + 0.6))
                {
                    var noSpeech = again.Count > 0 ? again.Min(d => d.NoSpeech) : 0;
                    found.Add(new Decoded(new RecognizedSegment(keep[0].Start, Math.Max(keep[^1].End, keep[0].Start + 0.05), keep), noSpeech, Refilled: true));
                }

                progress?.Report(0.9 + 0.1 * (g + 1) / gaps.Count);
            }
        }

        // 3. Erfundenes raus, deutsche Schreibweise
        var result = Clean(found, samples, activity);
        if (language is "de" or "auto" || string.IsNullOrWhiteSpace(language))
        {
            GermanSpelling.Apply(result.SelectMany(r => r.Words));
        }

        progress?.Report(1);
        return result;
    }

    /// <summary>
    /// Andere Möglichkeiten für eine Zeile [from, to) (Sekunden in <paramref name="samples"/>): derselbe Ton wird auf
    /// mehrere Arten nochmal erkannt – breitere Strahlsuche, mehr Ton drumherum, etwas Zufall. Gibt die verschiedenen
    /// Ergebnisse zurück (ohne <paramref name="current"/>), sicherste zuerst. Wörter mit Zeiten wie bei der Erkennung.
    /// </summary>
    public static async Task<List<RecognizedSegment>> AlternativesAsync(
        string modelPath,
        float[] samples,
        double from,
        double to,
        string language,
        SpeechOptions options,
        string current,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var heads = HeadsFor(modelPath);
        using var factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions
        {
            UseGpu = options.Gpu,
            UseDtwTimeStamps = heads != WhisperAlignmentHeadsPreset.None,
            HeadsPreset = heads,
        });
        var seconds = samples.Length / (double)SpeechAudio.Rate;
        var none = Array.Empty<SpeechRegion>();
        var tries = new (double Margin, int Beam, float Temperature)[] { (0.6, 8, 0), (2.0, 5, 0), (0.6, 1, 0.4f), (0.6, 1, 0.8f), (1.2, 1, 0.6f) };
        var seen = new HashSet<string> { Key(current) };
        var result = new List<RecognizedSegment>();
        for (var i = 0; i < tries.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (margin, beam, temperature) = tries[i];
            var window = (Math.Max(0, from - margin), Math.Min(seconds, to + margin));
            var decoded = await DecodeAsync(factory, samples, window, none, language, options with { BeamSize = beam }, null, ct, temperature).ConfigureAwait(false);
            var words = decoded.SelectMany(d => d.Segment.Words)
                .Where(w => (w.Start + w.End) / 2 >= from - 0.25 && (w.Start + w.End) / 2 <= to + 0.25 && !SoundTag.IsMatch(w.Text))
                .ToList();
            if (language is "de" or "auto")
            {
                GermanSpelling.Apply(words);
            }

            var text = string.Join(' ', words.Select(w => w.Text));
            if (words.Count > 0 && !Hallucination.IsMatch(text) && seen.Add(Key(text)))
            {
                result.Add(new RecognizedSegment(words[0].Start, Math.Max(words[^1].End, words[0].Start + 0.05), words));
            }

            progress?.Report((i + 1) / (double)tries.Length);
        }

        return result.OrderByDescending(r => r.Words.Average(w => w.Confidence ?? 1)).ToList();

        static string Key(string text) => new string(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }

    /// <summary>Hinweis aus „Namen &amp; Wörter“ + Ende des vorigen Texts (höchstens ~200 Zeichen davon).</summary>
    private static string JoinPrompt(string? words, string previous)
    {
        if (previous.Length > 200)
        {
            var cut = previous.IndexOf(' ', previous.Length - 200);
            previous = cut > 0 ? previous[(cut + 1)..] : previous[^200..];
        }

        return string.IsNullOrWhiteSpace(words) ? previous : words + " " + previous;
    }

    /// <summary>Ein erkanntes Stück mit Whispers eigener Einschätzung, ob dort überhaupt geredet wird.</summary>
    internal sealed record Decoded(RecognizedSegment Segment, float NoSpeech, bool Refilled = false);

    private static async Task<List<Decoded>> DecodeAsync(
        WhisperFactory factory,
        float[] samples,
        (double From, double To) window,
        IReadOnlyList<SpeechRegion> regions,
        string language,
        SpeechOptions options,
        Action<double>? progress,
        CancellationToken ct,
        float temperature = 0)
    {
        var from = Math.Max(0, (int)(window.From * SpeechAudio.Rate));
        var to = Math.Min(samples.Length, (int)(window.To * SpeechAudio.Rate));
        var result = new List<Decoded>();
        if (to - from < SpeechAudio.Rate / 4)
        {
            return result;
        }

        var piece = new float[to - from];
        Array.Copy(samples, from, piece, 0, piece.Length);
        if (options.Gate)
        {
            GateNoise(piece, from / (double)SpeechAudio.Rate, regions);
        }

        var offset = from / (double)SpeechAudio.Rate;
        var builder = factory.CreateBuilder()
            .WithLanguage(string.IsNullOrWhiteSpace(language) ? "auto" : language)
            .WithTokenTimestamps()
            .SplitOnWord()
            .WithMaxSegmentLength(MaxLineChars)
            .WithNoSpeechThreshold(0.6f)
            .WithNoContext()
            .WithProbabilities()
            .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 8));
        if (temperature > 0)
        {
            // etwas Zufall: andere, aber noch passende Möglichkeiten (für „Andere Vorschläge“)
            builder = builder.WithTemperature(temperature).WithTemperatureInc(0);
        }
        else if (options.BeamSize > 1)
        {
            builder = builder.WithBeamSearchSamplingStrategy(b => b.WithBeamSize(options.BeamSize));
        }

        if (!string.IsNullOrWhiteSpace(options.Prompt))
        {
            builder = builder.WithPrompt(options.Prompt);
        }

        if (progress != null)
        {
            builder = builder.WithProgressHandler(p => progress(Math.Clamp(p / 100.0, 0, 1)));
        }

        using var processor = builder.Build();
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

            result.Add(new Decoded(new RecognizedSegment(words[0].Start, Math.Max(words[^1].End, words[0].Start + 0.05), words), segment.NoSpeechProbability));
        }

        return result;
    }

    /// <summary>Lärm außerhalb der Sprach-Stellen (mit 0,25 s Rand) auf ein Zehntel, mit weichen Übergängen.</summary>
    private static void GateNoise(float[] piece, double offset, IReadOnlyList<SpeechRegion> regions)
    {
        const double margin = 0.25;
        const double ramp = 0.05;
        const float floor = 0.1f;
        for (var i = 0; i < piece.Length; i++)
        {
            var t = offset + i / (double)SpeechAudio.Rate;
            var gain = floor;
            foreach (var r in regions)
            {
                if (t < r.Start - margin - ramp)
                {
                    break;
                }

                if (t > r.End + margin + ramp)
                {
                    continue;
                }

                var d = t < r.Start - margin ? r.Start - margin - t : t > r.End + margin ? t - r.End - margin : 0;
                gain = Math.Max(gain, (float)(1 - (1 - floor) * Math.Clamp(d / ramp, 0, 1)));
            }

            piece[i] *= gain;
        }
    }

    /// <summary>
    /// Stücke für Whisper aus den Sprach-Stellen: Stellen mit Pausen unter <see cref="MaxGapInChunk"/> kommen zusammen,
    /// solange das Stück höchstens <see cref="MaxChunkSeconds"/> lang wird. Jedes Stück bekommt <see cref="ChunkPadding"/>
    /// Luft davor und danach (höchstens bis zur Mitte der Pause zum Nachbarn). Eine Stelle ohne jede Pause über 25 s
    /// wird an der leisesten Stelle der letzten 5 s geteilt. Ohne Sprache: keine Stücke.
    /// </summary>
    public static List<(double From, double To)> PlanChunks(IReadOnlyList<SpeechRegion> regions, float[] samples)
    {
        var seconds = samples.Length / (double)SpeechAudio.Rate;
        // zu lange Stellen vorher teilen
        var parts = new List<SpeechRegion>();
        foreach (var r in regions)
        {
            var start = r.Start;
            while (r.End - start > MaxChunkSeconds - 2 * ChunkPadding)
            {
                var limit = start + MaxChunkSeconds - 2 * ChunkPadding;
                var cut = QuietestPoint(samples, limit - 5, limit);
                parts.Add(new SpeechRegion(start, cut));
                start = cut;
            }

            parts.Add(new SpeechRegion(start, r.End));
        }

        // Stellen mit kurzen Pausen (bis 2 s) gehören zusammen. Wird so ein Lauf länger als ein Stück, wird er in möglichst
        // wenige, möglichst gleich lange Stücke geteilt. Früher: auffüllen bis 25 s, dann blieb oft ein kurzer Rest allein,
        // dem Whisper der Zusammenhang fehlte (im Test „Er hat jemand gesehen“ statt „Hat jemand gesehen“).
        var groups = new List<(double Start, double End)>();
        var run = new List<SpeechRegion>();
        foreach (var r in parts)
        {
            if (run.Count > 0 && r.Start - run[^1].End > MaxGapInChunk)
            {
                groups.AddRange(Balance(run));
                run.Clear();
            }

            run.Add(r);
        }

        if (run.Count > 0)
        {
            groups.AddRange(Balance(run));
        }

        var chunks = new List<(double From, double To)>();
        for (var i = 0; i < groups.Count; i++)
        {
            var from = groups[i].Start - ChunkPadding;
            var to = groups[i].End + ChunkPadding;
            if (i > 0)
            {
                from = Math.Max(from, (groups[i - 1].End + groups[i].Start) / 2);
            }

            if (i + 1 < groups.Count)
            {
                to = Math.Min(to, (groups[i].End + groups[i + 1].Start) / 2);
            }

            chunks.Add((Math.Max(0, from), Math.Min(seconds, to)));
        }

        return chunks;
    }

    /// <summary>
    /// Teilt aufeinanderfolgende Sprach-Stellen in Stücke (je höchstens <see cref="MaxChunkSeconds"/> mit Luft):
    /// so wenige wie möglich, und unter gleich vielen die, deren kürzestes Stück am längsten ist (gleichmäßig).
    /// </summary>
    internal static List<(double Start, double End)> Balance(IReadOnlyList<SpeechRegion> run)
    {
        var k = run.Count;
        var limit = MaxChunkSeconds - 2 * ChunkPadding;
        var count = new int[k + 1];
        var shortest = new double[k + 1];
        var from = new int[k + 1];
        shortest[0] = double.MaxValue;
        for (var j = 1; j <= k; j++)
        {
            count[j] = int.MaxValue;
            for (var i = j - 1; i >= 0; i--)
            {
                var span = run[j - 1].End - run[i].Start;
                if (span > limit && i < j - 1)
                {
                    break;
                }

                if (count[i] == int.MaxValue)
                {
                    continue;
                }

                var c = count[i] + 1;
                var s = Math.Min(shortest[i], span);
                if (c < count[j] || (c == count[j] && s > shortest[j]))
                {
                    count[j] = c;
                    shortest[j] = s;
                    from[j] = i;
                }
            }
        }

        var result = new List<(double Start, double End)>();
        for (var j = k; j > 0; j = from[j])
        {
            result.Add((run[from[j]].Start, run[j - 1].End));
        }

        result.Reverse();
        return result;
    }

    /// <summary>Zeitpunkt mit der geringsten Lautstärke (20-ms-Schritte) im Zeitraum.</summary>
    private static double QuietestPoint(float[] samples, double from, double to)
    {
        var best = to;
        var bestRms = double.MaxValue;
        for (var t = Math.Max(0, from); t < to; t += 0.02)
        {
            var rms = SpeechAudio.Rms(samples, t, t + 0.02);
            if (rms < bestRms)
            {
                bestRms = rms;
                best = t + 0.01;
            }
        }

        return best;
    }

    /// <summary>
    /// Stellen mit Sprache (ab 1 s), zu denen kein erkanntes Wort in der Nähe liegt: Teil = die Lücke selbst,
    /// Fenster = was Whisper dafür hört (0,7 s Rand, mindestens 2,5 s). Höchstens 40 (Zeit).
    /// </summary>
    internal static List<(SpeechRegion Part, (double From, double To) Window)> Uncovered(
        IReadOnlyList<SpeechRegion> regions, SpeechActivity activity, IReadOnlyList<CaptionWord> words, double seconds)
    {
        var covered = words.Select(w => (A: w.Start - 0.5, B: w.End + 0.5)).OrderBy(c => c.A).ToList();
        var gaps = new List<(SpeechRegion, (double, double))>();
        foreach (var r in regions.Where(r => r.Length >= RefillMinSeconds))
        {
            var t = r.Start;
            foreach (var c in covered.Where(c => c.B > r.Start && c.A < r.End).Append((A: r.End, B: r.End)))
            {
                if (c.A - t >= RefillMinSeconds && activity.Mean(t, c.A) >= 0.6)
                {
                    var part = new SpeechRegion(t, c.A);
                    var from = part.Start - 0.7;
                    var to = part.End + 0.7;
                    var missing = 2.5 - (to - from);
                    if (missing > 0)
                    {
                        from -= missing / 2;
                        to += missing / 2;
                    }

                    gaps.Add((part, (Math.Max(0, from), Math.Min(seconds, to))));
                }

                t = Math.Max(t, c.B);
            }
        }

        return gaps.Take(40).ToList();
    }

    /// <summary>
    /// Erfundenes raus: typische Untertitel-Sätze, Geräusch-Beschreibungen, Stellen ohne Ton, Stücke, die laut
    /// Sprach-Erkennung im Lärm liegen und unsicher sind, und Schleifen („ja ja ja ja ja ja …“).
    /// </summary>
    internal static List<RecognizedSegment> Clean(IReadOnlyList<Decoded> found, float[] samples, SpeechActivity activity)
    {
        var result = new List<RecognizedSegment>();
        foreach (var d in found.OrderBy(d => d.Segment.Start))
        {
            var words = d.Segment.Words.Where(w => !SoundTag.IsMatch(w.Text)).ToList();
            words = CollapseRepeats(words);
            if (words.Count == 0)
            {
                continue;
            }

            var start = words[0].Start;
            var end = Math.Max(words[^1].End, start + 0.05);
            var text = string.Join(' ', words.Select(w => w.Text));
            var speech = activity.Mean(start - 0.2, end + 0.2);
            var sure = words.Average(w => w.Confidence ?? 1);
            if (Hallucination.IsMatch(text)
                || SpeechAudio.Rms(samples, start - 0.5, end + 0.5) < SilenceRms
                || (d.NoSpeech > 0.8f && speech < 0.3)
                || (speech < 0.1 && (d.NoSpeech > 0.5f || sure < 0.5))
                || (words.Count <= 2 && sure < 0.3)) // einzelnes „Ah!“ im Lärm, bei dem Whisper selbst zweifelt
            {
                continue;
            }

            result.Add(new RecognizedSegment(start, end, words));
        }

        return result;
    }

    /// <summary>Wort-Folgen (1–4 Wörter), die sich mehr als 4-mal direkt wiederholen, auf 2-mal kürzen.</summary>
    internal static List<CaptionWord> CollapseRepeats(List<CaptionWord> words)
    {
        static string Key(CaptionWord w) => new string(w.Text.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        for (var n = 1; n <= 4; n++)
        {
            for (var i = 0; i + n <= words.Count; i++)
            {
                var repeats = 1;
                while (i + (repeats + 1) * n <= words.Count
                       && Enumerable.Range(0, n).All(k => Key(words[i + k]) == Key(words[i + repeats * n + k]) && Key(words[i + k]).Length > 0))
                {
                    repeats++;
                }

                if (repeats > 4)
                {
                    words = words.Take(i + 2 * n).Concat(words.Skip(i + repeats * n)).ToList();
                }
            }
        }

        return words;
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
    /// Wörter aus Whisper-Teilstücken (Tokens): ein Teilstück mit Leerzeichen vorne beginnt ein neues Wort.
    /// Sonderzeichen-Tokens ([_BEG_], &lt;|de|&gt; …) fallen weg. Zeiten der Tokens sind in 10 ms.
    /// Gibt es DTW-Zeiten (genauer), beginnt ein Wort dort und endet, wo das nächste beginnt.
    /// Sicherheit eines Worts = kleinste Wahrscheinlichkeit seiner Buchstaben-Teile (Satzzeichen zählen nicht).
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
            float? sure = text.Any(char.IsLetterOrDigit) ? Math.Clamp(token.Probability, 0, 1) : null;
            if (words.Count == 0 || char.IsWhiteSpace(text[0]))
            {
                var trimmed = text.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                words.Add(new CaptionWord { Text = trimmed, Start = start, End = end, Confidence = sure });
            }
            else
            {
                words[^1].Text += text.TrimEnd();
                words[^1].End = Math.Max(words[^1].End, end);
                if (sure is { } p)
                {
                    words[^1].Confidence = Math.Min(words[^1].Confidence ?? 1, p);
                }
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
            // DTW legt das erste Wort manchmal weit vor den Rest (im Test „Hier“ 8 s zu früh, mitten in eine Stelle, die
            // Whisper übersprungen hatte): liegt es mehr als 1,5 s vor dem zweiten, rückt es direkt davor
            if (words.Count >= 2 && words[1].Start - words[0].Start > MaxFirstWordLead)
            {
                words[0].Start = words[1].Start - SpokenSeconds(words[0].Text);
            }

            // Wort endet, wo das nächste anfängt (höchstens 1 s); das letzte bekommt seine Satzzeichen-Zeit,
            // aber höchstens so lange, wie man fürs Sprechen braucht (sonst bleibt es in die Pause hinein hervorgehoben)
            for (var i = 0; i + 1 < words.Count; i++)
            {
                words[i].End = Math.Clamp(words[i + 1].Start, words[i].Start + 0.05, words[i].Start + 1.0);
            }

            if (words.Count > 0)
            {
                var last = words[^1];
                last.End = Math.Min(last.End, last.Start + 0.3 + SpokenSeconds(last.Text));
            }
        }

        return words.Where(w => w.Text.Any(char.IsLetterOrDigit) || w.Text.Length > 0 && words.Count == 1).ToList();
    }
}
