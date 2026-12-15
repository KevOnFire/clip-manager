using ClipManager.Core.Editing;

namespace ClipManager.Core.Media.Speech;

/// <summary>Eine Tonspur zum Abhören: Nummer (0-basiert), WAV aus dem Spur-Cache, Name (für Vorgaben).</summary>
public sealed record CaptionTrackAudio(int Track, string WavPath, string Name);

/// <summary>Fortschritt der Erkennung: Anteil 0..1 und was gerade passiert.</summary>
public readonly record struct CaptionProgress(double Fraction, string Text);

/// <summary>
/// Ablauf „Text erkennen“: pro gewählter Spur den Bereich abhören (Whisper), auf Spuren mit mehreren Leuten
/// die Stimmen unterscheiden, daraus Zeilen und Sprecher machen. Erkennung und Stimmen-Trennung kommen als
/// Funktionen rein (Tests können sie ersetzen).
/// </summary>
public static class CaptionRecognition
{
    /// <summary>Farben der Sprecher der Reihe nach (gut lesbar auf Video, unterscheidbar).</summary>
    public static readonly IReadOnlyList<string> Palette = new[] { "#FFD54A", "#4FC3F7", "#FF8A65", "#A5E36B", "#F48FB1", "#C3A6FF", "#FFFFFF", "#7DF9FF" };

    public delegate Task<List<RecognizedSegment>> Recognizer(float[] samples, string language, IProgress<double>? progress, CancellationToken ct);

    /// <summary>Stimmen trennen: Samples + Stücke → Nummer pro Stück.</summary>
    public delegate int[] Diarizer(float[] samples, IReadOnlyList<(double Start, double End)> pieces, CancellationToken ct);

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

    /// <summary>Neues Untertitel-Objekt mit Vorgaben für diesen Clip.</summary>
    public static CaptionData NewData(IReadOnlyList<string> trackNames, CaptionData? template = null)
    {
        var data = template?.Clone() ?? new CaptionData();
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
        CancellationToken ct = default)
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
            var inner = new Progress<double>(p => progress?.Report(new CaptionProgress(baseFraction + p * 0.85 / steps, $"{track.Name} wird abgehört …")));
            var segments = await recognize(samples, settings.Language, inner, ct).ConfigureAwait(false);
            if (segments.Count == 0)
            {
                continue;
            }

            var single = settings.SingleSpeakerTracks.Contains(track.Track) || !settings.Diarize || diarize == null;
            int[] labels;
            if (single)
            {
                labels = new int[segments.Count];
            }
            else
            {
                progress?.Report(new CaptionProgress(baseFraction + 0.85 / steps, "Stimmen werden unterschieden …"));
                // Whisper teilt lange Sätze in kurze Zeilen. Für die Stimme zählt der ganze Redeabschnitt
                // (Zeilen ohne Pause dazwischen), kurze Reste allein wären zu unsicher.
                var turns = Turns(segments, samples);
                var pieces = turns.Select(t => (segments[t.First].Start, segments[t.Last].End)).ToList();
                var turnLabels = await Task.Run(() => diarize!(samples, pieces, ct), ct).ConfigureAwait(false);
                labels = new int[segments.Count];
                for (var t = 0; t < turns.Count; t++)
                {
                    for (var i = turns[t].First; i <= turns[t].Last; i++)
                    {
                        labels[i] = turnLabels[t];
                    }
                }
            }

            for (var i = 0; i < segments.Count; i++)
            {
                var id = single ? $"t{track.Track}" : $"t{track.Track}s{labels[i]}";
                if (!usedIds.Any(u => u.Id == id))
                {
                    usedIds.Add((id, track.Track, single, labels[i]));
                }

                var seg = segments[i];
                lines.Add(new CaptionLine
                {
                    Start = seg.Start + from,
                    End = seg.End + from,
                    Speaker = id,
                    Words = seg.Words.Select(w => new CaptionWord { Text = w.Text, Start = w.Start + from, End = w.End + from }).ToList(),
                });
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

        result.Lines = lines.OrderBy(l => l.Start).ToList();
        result.Speakers = speakers;
        result.RecognizedStart = from;
        result.RecognizedEnd = to;
        result.Normalize();
        progress?.Report(new CaptionProgress(1, "Fertig"));
        return result;
    }

    /// <summary>Pause, ab der ein neuer Redeabschnitt beginnt (vielleicht eine andere Person).</summary>
    public const double TurnGap = 0.2;

    /// <summary>
    /// Fasst Zeilen ohne Pause dazwischen zu Redeabschnitten zusammen (erste/letzte Zeile). Pause = irgendwo zwischen
    /// dem letzten Wort der einen und dem ersten Wort der nächsten Zeile sind 0,2 s fast still
    /// (die Wort-Zeiten allein sind dafür zu ungenau).
    /// </summary>
    public static List<(int First, int Last)> Turns(IReadOnlyList<RecognizedSegment> segments, float[] samples)
    {
        var turns = new List<(int First, int Last)>();
        for (var i = 0; i < segments.Count; i++)
        {
            if (turns.Count > 0 && !HasPause(samples, segments[i - 1], segments[i]))
            {
                turns[^1] = (turns[^1].First, i);
            }
            else
            {
                turns.Add((i, i));
            }
        }

        return turns;
    }

    private static bool HasPause(float[] samples, RecognizedSegment a, RecognizedSegment b)
    {
        var from = a.Words.Count > 0 ? a.Words[^1].Start : a.Start;
        var to = b.Words.Count > 0 ? b.Words[0].Start : b.Start;
        if (to - from < TurnGap)
        {
            return false;
        }

        var loud = Math.Max(SpeechAudio.Rms(samples, a.Start, a.End), SpeechAudio.Rms(samples, b.Start, b.End));
        var quiet = Math.Max(SpeechRecognizer.SilenceRms, loud * 0.1);
        for (var t = from; t + TurnGap <= to + 0.1; t += 0.05)
        {
            if (SpeechAudio.Rms(samples, t, t + TurnGap) < quiet)
            {
                return true;
            }
        }

        return false;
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
