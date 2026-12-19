using ClipManager.Core.Editing;

namespace ClipManager.Core.Media.Speech;

/// <summary>Eine Tonspur zum Abhören: Nummer (0-basiert), WAV aus dem Spur-Cache, Name (für Vorgaben).</summary>
public sealed record CaptionTrackAudio(int Track, string WavPath, string Name);

/// <summary>Fortschritt der Erkennung: Anteil 0..1 und was gerade passiert.</summary>
public readonly record struct CaptionProgress(double Fraction, string Text);

/// <summary>
/// Ablauf „Text erkennen“: pro gewählter Spur erst suchen, wo geredet wird (Segmentierung, einmal für alles),
/// dann den Bereich abhören (Whisper), auf Spuren mit mehreren Leuten die Stimmen unterscheiden, daraus Zeilen und
/// Sprecher machen. Erkennung, Segmentierung und Stimmen-Trennung kommen als Funktionen rein (Tests können sie ersetzen).
/// </summary>
public static class CaptionRecognition
{
    /// <summary>Farben der Sprecher der Reihe nach (gut lesbar auf Video, unterscheidbar).</summary>
    public static readonly IReadOnlyList<string> Palette = new[] { "#FFD54A", "#4FC3F7", "#FF8A65", "#A5E36B", "#F48FB1", "#C3A6FF", "#FFFFFF", "#7DF9FF" };

    /// <summary>Text erkennen; activity = wo geredet wird (null = Erkennung schätzt es aus der Lautstärke).</summary>
    public delegate Task<List<RecognizedSegment>> Recognizer(float[] samples, string language, SpeechActivity? activity, IProgress<double>? progress, CancellationToken ct);

    /// <summary>Stimmen trennen: Samples (+ fertige Segmentierung, falls da) → wer wann redet (<see cref="SpeakerDiarizer.DiarizeWindows(float[], IReadOnlyList{SegmentChunk}, CancellationToken)"/>).</summary>
    public delegate SpeakerTimeline Diarizer(float[] samples, IReadOnlyList<SegmentChunk>? segments, CancellationToken ct);

    /// <summary>Segmentierung (<see cref="SpeakerSegmenter.Run"/>): daraus kommt, wo geredet wird, und sie hilft beim Stimmen-Trennen.</summary>
    public delegate IReadOnlyList<SegmentChunk> Segmenter(float[] samples, CancellationToken ct);

    private static readonly string[] MicWords = { "mikro", "mic", "mik", "voice", "stimme", "ich" };
    private static readonly string[] VoiceWords = { "mikro", "mic", "mik", "voice", "stimme", "discord", "teamspeak", "ts3", "chat", "sprach", "party", "team", "freunde", "call" };

    public static bool IsMicName(string? name) =>
        name != null && MicWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Vorgabe, welche Spuren abgehört werden: Spuren, deren Name nach Stimmen klingt (Mikro, Discord …).
    /// Sonst die erste Spur (meist alles gemischt).
    /// </summary>
    public static List<int> DefaultTracks(IReadOnlyList<string> names)
    {
        var voice = Enumerable.Range(0, names.Count).Where(i => VoiceWords.Any(w => names[i].Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        return voice.Count > 0 ? voice : names.Count > 0 ? new List<int> { 0 } : new List<int>();
    }

    /// <summary>Spuren, auf denen nur eine Person ist (Mikro).</summary>
    public static List<int> DefaultSingleSpeakerTracks(IReadOnlyList<string> names) =>
        Enumerable.Range(0, names.Count).Where(i => IsMicName(names[i])).ToList();

    private static bool GermanWindows => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";

    /// <summary>Neues Untertitel-Objekt mit Vorgaben für diesen Clip.</summary>
    public static CaptionData NewData(IReadOnlyList<string> trackNames, CaptionData? template = null)
    {
        var data = template?.Clone() ?? new CaptionData
        {
            // Deutsches Windows: gleich Deutsch (dann nimmt „Genau“ das deutsche Modell)
            Language = GermanWindows ? "de" : "auto",
        };
        if (data.Language == "auto" && GermanWindows)
        {
            data.Language = "de"; // früher Standard „Automatisch“; Deutsch nimmt bei „Genau“ das bessere deutsche Modell
        }

        data.Diarize = true;
        data.Lines.Clear();
        data.Speakers.Clear();
        data.RecognizedStart = null;
        data.RecognizedEnd = null;
        data.Tracks = DefaultTracks(trackNames);
        data.SingleSpeakerTracks = DefaultSingleSpeakerTracks(trackNames);
        data.Normalize();
        return data;
    }

    /// <summary>Erkennt [from, to) und gibt die neuen Daten zurück (Einstellungen bleiben, Namen/Farben bekannter Sprecher auch).</summary>
    public static async Task<CaptionData> RunAsync(
        CaptionData settings,
        double from,
        double to,
        IReadOnlyList<CaptionTrackAudio> tracks,
        Recognizer recognize,
        Diarizer? diarize,
        string myName,
        IProgress<CaptionProgress>? progress = null,
        CancellationToken ct = default,
        Segmenter? segment = null)
    {
        var result = settings.Clone();
        var lines = new List<CaptionLine>();
        var chosen = tracks.Where(t => settings.Tracks.Contains(t.Track)).OrderBy(t => t.Track).ToList();
        var steps = Math.Max(1, chosen.Count);
        var usedIds = new List<(string Id, int Track, bool Single, int Label)>();
        for (var k = 0; k < chosen.Count; k++)
        {
            var track = chosen[k];
            ct.ThrowIfCancellationRequested();
            var baseFraction = (double)k / steps;
            progress?.Report(new CaptionProgress(baseFraction, $"{track.Name} wird abgehört …"));
            var samples = await Task.Run(() => SpeechAudio.Read(track.WavPath, from, to), ct).ConfigureAwait(false);

            // Wo wird geredet? (einmal rechnen, hilft der Erkennung und dem Stimmen-Trennen)
            IReadOnlyList<SegmentChunk>? chunks = null;
            if (segment != null)
            {
                progress?.Report(new CaptionProgress(baseFraction, $"{track.Name}: Stimmen werden gesucht …"));
                chunks = await Task.Run(() => segment(samples, ct), ct).ConfigureAwait(false);
            }

            var activity = chunks != null ? SpeechActivity.FromSegments(chunks, samples.Length) : null;
            var inner = new Progress<double>(p => progress?.Report(new CaptionProgress(baseFraction + p * 0.85 / steps, $"{track.Name} wird abgehört …")));
            var segments = await recognize(samples, settings.Language, activity, inner, ct).ConfigureAwait(false);
            if (segments.Count == 0)
            {
                continue;
            }

            var single = settings.SingleSpeakerTracks.Contains(track.Track) || diarize == null;
            SpeakerTimeline? timeline = null;
            if (!single)
            {
                progress?.Report(new CaptionProgress(baseFraction + 0.85 / steps, "Stimmen werden unterschieden …"));
                timeline = await Task.Run(() => diarize!(samples, chunks, ct), ct).ConfigureAwait(false);
            }

            foreach (var seg in segments)
            {
                // Wörter nach Person aufteilen: wechselt die Stimme mitten in der Zeile, wird dort getrennt
                var pieces = new List<(int Label, List<CaptionWord> Words)>();
                foreach (var w in seg.Words)
                {
                    var label = timeline?.At(w.Start, Math.Max(w.End, w.Start + 0.05)) ?? 0;
                    if (label < 0)
                    {
                        label = pieces.Count > 0 ? pieces[^1].Label : -1;
                    }

                    if (pieces.Count == 0 || pieces[^1].Label != label)
                    {
                        pieces.Add((label, new List<CaptionWord>()));
                    }

                    pieces[^1].Words.Add(w);
                }

                // Anfang ohne Person: die nächste nehmen
                for (var p = pieces.Count - 1; p >= 0; p--)
                {
                    if (pieces[p].Label < 0)
                    {
                        pieces[p] = (p + 1 < pieces.Count ? pieces[p + 1].Label : timeline?.At(seg.Start, seg.End) is >= 0 and var l ? l : 0, pieces[p].Words);
                    }
                }

                foreach (var (label, words) in pieces)
                {
                    var id = single ? $"t{track.Track}" : $"t{track.Track}s{label}";
                    if (!usedIds.Any(u => u.Id == id))
                    {
                        usedIds.Add((id, track.Track, single, label));
                    }

                    lines.Add(new CaptionLine
                    {
                        Start = (pieces.Count == 1 ? seg.Start : words[0].Start) + from,
                        End = (pieces.Count == 1 ? seg.End : words[^1].End) + from,
                        Speaker = id,
                        Words = words.Select(w => new CaptionWord { Text = w.Text, Start = w.Start + from, End = w.End + from, Confidence = w.Confidence }).ToList(),
                    });
                }
            }
        }

        // Sprecher: bekannte behalten (Name/Farbe), neue mit Vorgaben
        var speakers = new List<CaptionSpeaker>();
        var person = 0;
        foreach (var (id, trackNo, single, _) in usedIds)
        {
            var known = settings.FindSpeaker(id);
            var trackName = chosen.FirstOrDefault(t => t.Track == trackNo)?.Name ?? $"Spur {trackNo + 1}";
            if (!single)
            {
                person++;
            }

            speakers.Add(known?.Clone() ?? new CaptionSpeaker
            {
                Id = id,
                Track = trackNo,
                Name = single ? (IsMicName(trackName) ? myName : trackName) : $"Person {person}",
                Color = Palette[speakers.Count % Palette.Count],
            });
        }

        result.Lines = Regroup(lines);
        result.Speakers = speakers;
        result.RecognizedStart = from;
        result.RecognizedEnd = to;
        result.Normalize();
        progress?.Report(new CaptionProgress(1, "Fertig"));
        return result;
    }

    /// <summary>Höchstens so viele Wörter / Zeichen in einer Zeile.</summary>
    public const int MaxLineWords = 8;
    public const int MaxLineChars = 42;

    /// <summary>
    /// Whisper trennt Zeilen oft mitten im Satz („… ich sehe / ihn genau.“) oder lässt ein einzelnes Wort allein stehen.
    /// Hier werden Zeilen derselben Person ohne Pause zusammengelegt und neu getrennt: am Satzende, sonst am letzten Komma,
    /// höchstens <see cref="MaxLineWords"/> Wörter, kein Wort allein am Ende. Das liest sich ruhiger.
    /// </summary>
    public static List<CaptionLine> Regroup(IReadOnlyList<CaptionLine> lines)
    {
        var result = new List<CaptionLine>();
        foreach (var bySpeaker in lines.GroupBy(l => l.Speaker))
        {
            var ordered = bySpeaker.OrderBy(l => l.Start).ToList();
            var run = new List<CaptionWord>();
            CaptionLine? last = null;
            foreach (var line in ordered)
            {
                if (last != null && line.Start - last.End > 0.35)
                {
                    result.AddRange(Split(run, bySpeaker.Key));
                    run = new List<CaptionWord>();
                }

                run.AddRange(line.Words.Select(w => w.Clone()));
                last = line;
            }

            result.AddRange(Split(run, bySpeaker.Key));
        }

        return result.OrderBy(l => l.Start).ToList();
    }

    private static bool EndsSentence(string word) => word.Length > 0 && ".!?…".Contains(word[^1]);

    private static bool EndsClause(string word) => word.Length > 0 && ",;:".Contains(word[^1]);

    private static IEnumerable<CaptionLine> Split(List<CaptionWord> words, string speaker)
    {
        var chunks = new List<List<CaptionWord>>();
        var current = new List<CaptionWord>();
        void Flush(int count)
        {
            if (count > 0)
            {
                chunks.Add(current.Take(count).ToList());
                current = current.Skip(count).ToList();
            }
        }

        foreach (var word in words)
        {
            if (current.Count > 0 && word.Start - current[^1].End > 0.7)
            {
                Flush(current.Count);
            }

            current.Add(word);
            var chars = current.Sum(w => w.Text.Length + 1);
            if (EndsSentence(word.Text) && current.Count >= 2)
            {
                Flush(current.Count);
            }
            else if (current.Count >= MaxLineWords || chars >= MaxLineChars)
            {
                // Am letzten Komma trennen, wenn davor mindestens 3 Wörter stehen
                var cut = current.Count;
                for (var j = current.Count - 1; j >= 3; j--)
                {
                    if (EndsClause(current[j - 1].Text))
                    {
                        cut = j;
                        break;
                    }
                }

                Flush(cut);
            }
        }

        Flush(current.Count);

        // Kurzer Rest (1–2 Wörter) am Ende: an die Zeile davor hängen, wenn sie direkt davor kommt
        if (chunks.Count >= 2 && chunks[^1].Count <= 2 && chunks[^2].Count + chunks[^1].Count <= MaxLineWords + 3
            && chunks[^1][0].Start - chunks[^2][^1].End < 0.5 && !EndsSentence(chunks[^2][^1].Text))
        {
            chunks[^2].AddRange(chunks[^1]);
            chunks.RemoveAt(chunks.Count - 1);
        }

        foreach (var chunk in chunks.Where(c => c.Count > 0))
        {
            yield return new CaptionLine { Start = chunk[0].Start, End = Math.Max(chunk[0].Start, chunk[^1].End), Speaker = speaker, Words = chunk };
        }
    }

    /// <summary>Zeile einer anderen Person geben (Klick auf den Namen): der Reihe nach durch alle Sprecher.</summary>
    public static string NextSpeaker(CaptionData data, string current)
    {
        if (data.Speakers.Count == 0)
        {
            return current;
        }

        var i = data.Speakers.FindIndex(s => s.Id == current);
        return data.Speakers[(i + 1) % data.Speakers.Count].Id;
    }
}
