using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Media.Speech;

namespace ClipManager.Core.Tests;

public class CaptionTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    private static CaptionLine Line(string speaker, double start, double end, string text) =>
        new() { Start = start, End = end, Speaker = speaker, Words = CaptionLine.Spread(text.Split(' '), start, end) };

    private static OverlayItem Item(double start, double end, params CaptionLine[] lines) => new()
    {
        Kind = OverlayKind.Subtitle,
        Start = start,
        End = end,
        Caption = new CaptionData { Lines = lines.ToList(), RecognizedStart = start, RecognizedEnd = end },
    };

    [Fact]
    public void Words_AppearOneByOne()
    {
        var item = Item(0, 10, Line("a", 1, 3, "eins zwei drei vier"));
        Assert.Empty(CaptionTiming.At(item, 0.5));
        var early = Assert.Single(CaptionTiming.At(item, 1.01));
        Assert.Equal(1, early.Spoken);
        Assert.Equal(0, early.Current);
        var late = Assert.Single(CaptionTiming.At(item, 2.9));
        Assert.Equal(4, late.Spoken);
        Assert.Equal(3, late.Current);

        // Nach dem Ende bleibt die Zeile kurz stehen, ohne hervorgehobenes Wort
        var hold = Assert.Single(CaptionTiming.At(item, 3.3));
        Assert.Equal(-1, hold.Current);
        Assert.Empty(CaptionTiming.At(item, 3 + CaptionTiming.Hold + 0.01));
    }

    [Fact]
    public void NextLineOfSameSpeaker_ReplacesOldOne_OtherSpeakersStack()
    {
        var item = Item(0, 20,
            Line("a", 1, 2, "hallo du"),
            Line("a", 2.2, 3, "wie gehts"),
            Line("b", 2.4, 4, "gut und dir"));
        var at = CaptionTiming.At(item, 2.5);
        Assert.Equal(new[] { 1, 2 }, at.Select(s => s.Line).ToArray());
    }

    [Fact]
    public void LinesOutsideTheBar_AreHidden()
    {
        var item = Item(5, 8, Line("a", 1, 2, "weg"), Line("a", 6, 7, "da"));
        Assert.Empty(CaptionTiming.At(item, 1.5));
        Assert.Single(CaptionTiming.At(item, 6.5));
        Assert.Empty(CaptionTiming.At(item, 8.1));
    }

    [Fact]
    public void States_CoverTheWholeBarWithoutGaps()
    {
        var item = Item(0, 10, Line("a", 1, 3, "eins zwei drei"), Line("b", 5, 6, "vier"));
        item.Caption!.Anim = CaptionAnim.None;
        var states = CaptionTiming.States(item);
        Assert.Equal(0, states[0].Start);
        Assert.Equal(10, states[^1].End);
        for (var i = 1; i < states.Count; i++)
        {
            Assert.Equal(states[i - 1].End, states[i].Start, 6);
            Assert.NotEqual(states[i - 1].Key, states[i].Key);
        }

        Assert.True(states[0].IsEmpty);
        // eins, eins zwei, eins zwei drei (+ Nachlauf) … vier
        Assert.Contains(states, s => s.Lines.Count == 1 && s.Lines[0] == new CaptionShown(0, 3, -1));
        Assert.Contains(states, s => s.Lines.Count == 1 && s.Lines[0] == new CaptionShown(1, 1, 0));
        Assert.Equal(3 + 3 + 3, states.Count); // leer, 3 Wörter, Nachlauf, leer, 1 Wort, Nachlauf, leer
    }

    [Fact]
    public void HiddenSpeaker_IsNotShownAnywhere()
    {
        var item = Item(0, 10, Line("a", 1, 3, "ich rede"), Line("b", 1.5, 4, "ich auch"));
        item.Caption!.Speakers.Add(new CaptionSpeaker { Id = "a", Name = "Kev" });
        item.Caption.Speakers.Add(new CaptionSpeaker { Id = "b", Name = "Max", Hidden = true });
        Assert.Equal(new[] { 0 }, CaptionTiming.At(item, 2).Select(s => s.Line).ToArray());
        Assert.Empty(CaptionTiming.At(item, 3.8));
        Assert.DoesNotContain(CaptionTiming.States(item), s => s.Lines.Any(l => l.Line == 1));
    }

    [Fact]
    public void Pop_WordGrowsInSmoothly_ThenSettles()
    {
        var item = Item(0, 10, Line("a", 1, 3, "eins zwei"));
        var data = item.Caption!;
        data.Anim = CaptionAnim.Pop;
        data.Mode = CaptionMode.Word;
        var second = data.Lines[0].Words[1].Start;
        Assert.Equal(0, CaptionTiming.Looks(data, 0, second - 0.01)[1].Opacity);
        var start = CaptionTiming.Looks(data, 0, second + 0.03)[1];
        Assert.InRange(start.Scale, 0.4, 0.9);
        Assert.InRange(start.Opacity, 0.1, 0.4);
        var max = Enumerable.Range(1, 30).Select(k => CaptionTiming.Looks(data, 0, second + k / 100.0)[1].Scale).Max();
        Assert.True(max > 1.1, "kleines Überschwingen");

        // Gesprochen + leuchtet: 1,1; das vorige Wort wird weich wieder normal
        var rest = CaptionTiming.Looks(data, 0, second + 0.5);
        Assert.Equal(1.1, rest[1].Scale, 3);
        Assert.Equal(1, rest[1].Glow);
        Assert.Equal(1, rest[0].Scale, 3);
        Assert.Equal(0, rest[0].Glow);
        var fading = CaptionTiming.Looks(data, 0, second + CaptionTiming.GlowTime / 2)[0].Glow;
        Assert.InRange(fading, 0.3, 0.7);
    }

    [Fact]
    public void Slide_LineFadesOutAtTheEnd()
    {
        var item = Item(0, 10, Line("a", 1, 2, "hallo"));
        var data = item.Caption!;
        data.Anim = CaptionAnim.Slide;
        var until = CaptionTiming.VisibleUntil(data.Lines, 0);
        Assert.True(CaptionTiming.Looks(data, 0, 1.05)[0].Offset > 0.05);
        Assert.Equal(0, CaptionTiming.Looks(data, 0, 1.6)[0].Offset);
        Assert.Equal(1, CaptionTiming.Looks(data, 0, until - 0.2)[0].Opacity);
        Assert.InRange(CaptionTiming.Looks(data, 0, until - 0.05)[0].Opacity, 0.05, 0.9);
    }

    [Fact]
    public void States_WithAnimation_StepsDuringMovementOnly()
    {
        var item = Item(0, 10, Line("a", 1, 3, "eins zwei drei"));
        item.Caption!.Anim = CaptionAnim.Pop;
        var states = CaptionTiming.States(item);
        Assert.Equal(0, states[0].Start);
        Assert.Equal(10, states[^1].End);
        for (var i = 1; i < states.Count; i++)
        {
            Assert.Equal(states[i - 1].End, states[i].Start, 6);
        }

        // Bewegung in kleinen Schritten, danach lange ruhige Abschnitte
        Assert.True(states.Count > 20);
        Assert.True(states.Count < 80);
        Assert.Contains(states, s => s.End - s.Start <= 1 / CaptionTiming.ExportSteps + 0.001 && !s.IsEmpty);
        Assert.Contains(states, s => s.End - s.Start > 0.3 && !s.IsEmpty);
    }

    [Fact]
    public void Regroup_SplitsAtSentenceAndComma_NoLonelyWords()
    {
        var lines = new List<CaptionLine>
        {
            Line("a", 1.2, 3.7, "Jo, wer steht da hinten rechts, ich sehe"),
            Line("a", 3.8, 5.0, "ihn genau."),
            Line("a", 5.7, 8.1, "Nein, warte, da sind zwei Gegner hinter"),
            Line("a", 8.2, 8.8, "der Wand."),
            Line("b", 9.8, 13.2, "Ich hab ihn, ich hab ihn, warte kurz auf"),
            Line("b", 13.3, 13.7, "mich."),
        };
        var result = CaptionRecognition.Regroup(lines).Select(l => l.Speaker + ": " + l.Text).ToList();
        Assert.Equal(new[]
        {
            "a: Jo, wer steht da hinten rechts,",
            "a: ich sehe ihn genau.",
            "a: Nein, warte, da sind zwei Gegner hinter der Wand.",
            "b: Ich hab ihn, ich hab ihn,",
            "b: warte kurz auf mich.",
        }, result);
    }

    [Fact]
    public void Presets_ApplyAndMatch()
    {
        var data = new CaptionData();
        var meme = CaptionPresets.Find("meme")!;
        meme.ApplyTo(data);
        Assert.Equal("meme", data.Preset);
        Assert.True(meme.Matches(data));
        Assert.Equal(CaptionAnim.None, data.Anim);
        data.Size = 80;
        Assert.False(meme.Matches(data));
        Assert.All(CaptionPresets.All, p => Assert.Equal(p.Font, CaptionFonts.Find(p.Font).Id));
    }

    [Fact]
    public void SetText_KeepsTimesWhenWordCountStays_ElseSpreads()
    {
        var line = Line("a", 0, 2, "hallo welt");
        var second = line.Words[1].Start;
        line.SetText("Hallo Welt!");
        Assert.Equal("Hallo Welt!", line.Text);
        Assert.Equal(second, line.Words[1].Start);

        line.SetText("Hallo du schöne Welt");
        Assert.Equal(4, line.Words.Count);
        Assert.Equal(0, line.Words[0].Start);
        Assert.Equal(2, line.Words[^1].End, 6);
    }

    [Fact]
    public void Subtitle_RoundTripsThroughState()
    {
        var tl = new EditTimeline(S(20));
        var item = Item(2, 9, Line("t2", 3, 4, "yo was geht"));
        item.Caption!.Speakers.Add(new CaptionSpeaker { Id = "t2", Name = "Kev", Color = "#ff0000", Track = 2, Hidden = true });
        item.Caption.Anim = CaptionAnim.Slide;
        item.Caption.Preset = "klassisch";
        item.Caption.Font = "pressstart";
        item.Caption.Mode = CaptionMode.Line;
        item.Caption.Tracks = new List<int> { 2, 3 };
        tl.AddOverlay(item);
        var json = System.Text.Json.JsonSerializer.Serialize(tl.ToState());
        var back = new EditTimeline(S(20));
        back.Load(System.Text.Json.JsonSerializer.Deserialize<ClipEditState>(json)!);
        var o = Assert.Single(back.Overlays);
        Assert.True(o.IsSubtitle);
        Assert.False(o.IsVisual);
        Assert.Equal("Untertitel", o.Label);
        Assert.Equal("yo was geht", o.Caption!.Lines[0].Text);
        Assert.Equal("#FF0000", o.Caption.Speakers[0].Color);
        Assert.Equal("pressstart", o.Caption.Font);
        Assert.Equal(CaptionMode.Line, o.Caption.Mode);
        Assert.Equal(CaptionAnim.Slide, o.Caption.Anim);
        Assert.Equal("klassisch", o.Caption.Preset);
        Assert.True(o.Caption.Speakers[0].Hidden);
        Assert.Equal(new[] { 2, 3 }, o.Caption.Tracks);
    }

    [Fact]
    public void Clone_IsDeep()
    {
        var item = Item(0, 5, Line("a", 1, 2, "eins"));
        var copy = item.Clone();
        copy.Caption!.Lines[0].Words[0].Text = "anders";
        Assert.Equal("eins", item.Caption!.Lines[0].Text);
    }

    [Fact]
    public void Normalize_FixesBadValues()
    {
        var data = new CaptionData { Font = "gibtsnicht", Size = 9999, Outline = -3, PosY = 5, Quality = "x", Language = " DE " };
        data.Lines.Add(new CaptionLine { Start = 1, End = 2 });
        data.Normalize();
        Assert.Equal(CaptionFonts.Default, data.Font);
        Assert.Equal(CaptionData.MaxSize, data.Size);
        Assert.Equal(0, data.Outline);
        Assert.Equal(0.95, data.PosY);
        Assert.Equal("accurate", data.Quality);
        Assert.Equal("de", data.Language);
        Assert.Empty(data.Lines);
    }

    [Fact]
    public void Normalize_KeepsCustomFontFile()
    {
        var data = new CaptionData { Font = CaptionFonts.CustomId("MeineSchrift.ttf") };
        data.Normalize();
        Assert.True(CaptionFonts.IsCustom(data.Font));
        Assert.Equal("MeineSchrift.ttf", CaptionFonts.CustomFile(data.Font));
        Assert.False(CaptionFonts.IsCustom("datei:"));
        Assert.False(CaptionFonts.IsCustom("bangers"));
    }

    [Fact]
    public void Fonts_HaveUniqueIdsAndKnownCategories()
    {
        Assert.Equal(CaptionFonts.All.Count, CaptionFonts.All.Select(f => f.Id).Distinct().Count());
        Assert.All(CaptionFonts.All, f => Assert.Contains(f.Category, CaptionFonts.Categories));
        Assert.True(CaptionFonts.All.Count >= 25);
        Assert.Equal(CaptionFonts.All.Count, CaptionFonts.InCategory("Alle").Count());
    }

    [Fact]
    public void DefaultTracks_PickVoiceTracks()
    {
        var kev = new[] { "Alles", "Spiel", "Mikro", "Discord", "Spotify" };
        Assert.Equal(new[] { 2, 3 }, CaptionRecognition.DefaultTracks(kev));
        Assert.Equal(new[] { 2 }, CaptionRecognition.DefaultSingleSpeakerTracks(kev));
        Assert.Equal(new[] { 0 }, CaptionRecognition.DefaultTracks(new[] { "Tonspur 1", "Tonspur 2" }));
        Assert.Empty(CaptionRecognition.DefaultTracks(Array.Empty<string>()));
    }

    [Fact]
    public async Task Run_BuildsLinesAndSpeakers_PerTrack()
    {
        using var dir = new TempDir();
        var mic = Path.Combine(dir.Path, "mic.wav");
        var discord = Path.Combine(dir.Path, "discord.wav");
        WriteWav(mic, 48_000, 10);
        WriteWav(discord, 48_000, 10, silentFrom: 5.6, silentTo: 6.0);
        var settings = new CaptionData { Tracks = new() { 2, 3 }, SingleSpeakerTracks = new() { 2 } };
        settings.Speakers.Add(new CaptionSpeaker { Id = "t3s1", Name = "Jonas", Color = "#00FF00", Track = 3 });

        Task<List<RecognizedSegment>> Fake(float[] samples, string lang, SpeechActivity? activity, IProgress<double>? p, CancellationToken ct)
        {
            Assert.InRange(samples.Length, 16_000 * 4 - 16, 16_000 * 4 + 16);
            return Task.FromResult(new List<RecognizedSegment>
            {
                new(0.5, 1.5, new[] { new CaptionWord { Text = "hi", Start = 0.5, End = 1.5 } }),
                new(2, 3, new[] { new CaptionWord { Text = "yo", Start = 2, End = 3 } }),
            });
        }

        // erste Person bis 1,8 s, dann die zweite (Zeiten relativ zum Ausschnitt)
        SpeakerTimeline Diar(float[] samples, IReadOnlyList<SegmentChunk>? segments, CancellationToken ct) =>
            new(Enumerable.Range(0, samples.Length * SpeakerTimeline.Rate / 16000).Select(i => i < 180 ? 0 : 1).ToArray());

        var tracks = new[] { new CaptionTrackAudio(2, mic, "Mikro"), new CaptionTrackAudio(3, discord, "Discord"), new CaptionTrackAudio(4, discord, "Spotify") };
        var result = await CaptionRecognition.RunAsync(settings, 4, 8, tracks, Fake, Diar, "Kev");
        Assert.Equal(4, result.Lines.Count);
        Assert.Equal(4.5, result.Lines[0].Start, 6);
        Assert.Equal(4.5, result.Lines[0].Words[0].Start, 6);
        Assert.Equal(new[] { "t2", "t3s0", "t3s1" }, result.Speakers.Select(s => s.Id).ToArray());
        Assert.Equal("Kev", result.Speakers[0].Name);
        Assert.Equal("Person 1", result.Speakers[1].Name);
        Assert.Equal("Jonas", result.Speakers[2].Name); // bekannter Sprecher behält Namen und Farbe
        Assert.Equal("#00FF00", result.Speakers[2].Color);
        Assert.Equal(4, result.RecognizedStart);
        Assert.Equal("t3s0", CaptionRecognition.NextSpeaker(result, "t2"));
        Assert.Equal("t2", CaptionRecognition.NextSpeaker(result, "t3s1"));
    }

    [Fact]
    public void Resample_KeepsToneAndLevel()
    {
        var input = Enumerable.Range(0, 48_000).Select(n => (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * n / 48_000))).ToArray();
        var output = SpeechAudio.Resample(input, 48_000, 16_000);
        Assert.Equal(16_000, output.Length);
        var rms = SpeechAudio.Rms(output, 0.1, 0.9);
        Assert.InRange(rms, 0.5 / Math.Sqrt(2) * 0.97, 0.5 / Math.Sqrt(2) * 1.03);

        // 12 kHz liegt über der neuen Grenze (8 kHz) und muss fast ganz weg sein
        var high = Enumerable.Range(0, 48_000).Select(n => (float)(0.5 * Math.Sin(2 * Math.PI * 12_000 * n / 48_000))).ToArray();
        Assert.True(SpeechAudio.Rms(SpeechAudio.Resample(high, 48_000, 16_000), 0.1, 0.9) < 0.01);
    }

    [Fact]
    public void Read_TakesTheRangeAsMono16k()
    {
        using var dir = new TempDir();
        var wav = Path.Combine(dir.Path, "a.wav");
        WriteWav(wav, 48_000, 3);
        var samples = SpeechAudio.Read(wav, 1, 2.5);
        Assert.InRange(samples.Length, 23_990, 24_010);
        Assert.InRange(SpeechAudio.Rms(samples, 0.1, 1.4), 0.15, 0.25);
    }

    [Fact]
    public void Fbank_MatchesKaldi()
    {
        var x = Enumerable.Range(0, 16_000).Select(n =>
            (float)(0.3 * Math.Sin(2 * Math.PI * 440 * n / 16000) + 0.2 * Math.Sin(2 * Math.PI * 1234 * n / 16000)
                + 0.05 * Math.Sin(2 * Math.PI * 3000 * n / 16000) * Math.Cos(2 * Math.PI * 5 * n / 16000))).ToArray();
        var f = Fbank.Compute(x);
        Assert.Equal(98, f.GetLength(0));

        // Werte von kaldi-native-fbank (dither 0) für Bild 0/10/50, Band 0/5/20/40/79
        var expected = new Dictionary<int, double[]>
        {
            [0] = new[] { 7.9975, 10.6922, 12.2304, 8.8131, -1.6769 },
            [10] = new[] { 9.8263, 10.6388, 12.5302, 8.7212, -3.9464 },
            [50] = new[] { 7.9099, 10.6882, 12.2329, 8.9059, -2.9181 },
        };
        var bands = new[] { 0, 5, 20, 40, 79 };
        foreach (var (frame, values) in expected)
        {
            for (var i = 0; i < bands.Length; i++)
            {
                // Band 79 ist fast leer (log von winzigen Zahlen), dort reicht grob
                Assert.InRange(f[frame, bands[i]], values[i] - (bands[i] == 79 ? 0.5 : 0.01), values[i] + (bands[i] == 79 ? 0.5 : 0.01));
            }
        }
    }

    [Fact]
    public void ClusterWindows_FindsVoices_AndIgnoresTinyGroups()
    {
        // drei Stimmen (je 20 Fenster, etwas verrauscht) + 2 Ausreißer-Fenster einer „vierten“
        var rng = new Random(3);
        float[] Around(params float[] center)
        {
            var v = center.Select(c => c + (float)(rng.NextDouble() - 0.5) * 0.3f).ToArray();
            var n = (float)Math.Sqrt(v.Sum(x => x * x));
            return v.Select(x => x / n).ToArray();
        }

        var emb = new List<float[]>();
        var truth = new List<int>();
        for (var i = 0; i < 60; i++)
        {
            var who = i / 5 % 3; // wechselt alle 5 Fenster
            emb.Add(who switch { 0 => Around(1, 0, 0, 0), 1 => Around(0, 1, 0, 0), _ => Around(0, 0, 1, 0) });
            truth.Add(who);
        }

        emb.Add(Around(0, 0, 0, 1));
        emb.Add(Around(0, 0, 0, 1));
        var labels = SpeakerDiarizer.ClusterWindows(emb);
        Assert.Equal(3, labels.Distinct().Count()); // die 2 Ausreißer sind keine eigene Person
        for (var i = 0; i < 60; i++)
        {
            Assert.Equal(labels[truth.IndexOf(truth[i])], labels[i]);
        }

        // eine Stimme bleibt eine Person
        var one = Enumerable.Range(0, 30).Select(_ => Around(1, 0.2f, 0, 0)).ToList();
        Assert.All(SpeakerDiarizer.ClusterWindows(one), l => Assert.Equal(0, l));
    }

    [Fact]
    public void Smooth_IgnoresSingleOddWindow_ButSwitchesFreelyAfterPause()
    {
        var a = new[] { 1f, 0f };
        var b = new[] { 0f, 1f };
        var odd = new[] { 0.6f, 0.8f }; // passt knapp besser zu b
        var centers = new[] { a, b };

        // 0,25 s Abstand: ein einzelnes abweichendes Fenster ist kein Wechsel
        var emb = new[] { a, a, odd, a, a };
        var windows = Enumerable.Range(0, 5).Select(i => (i * 0.25, i * 0.25 + 1.5)).ToList();
        Assert.Equal(new[] { 0, 0, 0, 0, 0 }, SpeakerDiarizer.Smooth(emb, windows, centers, 0.25));

        // eindeutiger Wechsel bleibt
        var change = new[] { a, a, b, b, b };
        Assert.Equal(new[] { 0, 0, 1, 1, 1 }, SpeakerDiarizer.Smooth(change, windows, centers, 0.25));

        // nach einer Pause (Lücke zwischen den Fenstern) kostet der Wechsel nichts
        var gap = new List<(double, double)> { (0, 1.5), (0.25, 1.75), (5, 6.5), (5.25, 6.75), (5.5, 7) };
        Assert.Equal(new[] { 0, 0, 1, 0, 0 }, SpeakerDiarizer.Smooth(new[] { a, a, odd, a, a }, gap, centers, 0.25));
    }

    [Fact]
    public void Export_SequenceLayer_UsesConcatAndSitsAboveZoom()
    {
        var plan = new ExportPlan(9000, 128, 1080, 60, 1, false);
        var layer = new OverlayLayer("C:/tmp/untertitel.ffconcat", new PixelRect(0, 0, 1920, 1080), 2, 6, IsSequence: true, AboveZoom: true);
        var zooms = new[] { new ZoomKey { Time = 1, Zoom = 2, X = 0.5, Y = 0.5 } };
        var args = ExportCommand.Build("in.mp4", "out.mp4", new[] { new TimeRange(S(1), S(9)) }, Array.Empty<TrackEdit>(), plan, VideoEncoder.Cpu, 1080, 60, new[] { layer }, zooms, 1920);
        var joined = string.Join(' ', args);
        Assert.Contains("-f concat -safe 0 -i C:/tmp/untertitel.ffconcat", joined);
        var filter = args[args.ToList().IndexOf("-filter_complex") + 1];
        Assert.Contains("[1:v]format=rgba,setpts=PTS-STARTPTS+1/TB[g0]", filter);
        Assert.True(filter.IndexOf("zoompan", StringComparison.Ordinal) < filter.IndexOf("[g0]overlay", StringComparison.Ordinal));
        Assert.Contains("eof_action=pass", filter);
    }

    [Fact]
    public void ConcatList_HasDurationsAndRepeatsLastFile()
    {
        var text = ExportCommand.ConcatList(new[] { ("C:\\a b\\0.png", 1.5), ("C:\\it's\\1.png", 0.25) });
        Assert.StartsWith("ffconcat version 1.0", text);
        Assert.Contains("file 'C:/a b/0.png'\nduration 1.5", text);
        Assert.Contains("file 'C:/it'\\''s/1.png'\nduration 0.25\nfile 'C:/it'\\''s/1.png'", text);
    }

    private static string? SpeakerModel => Environment.GetEnvironmentVariable("CLIPMANAGER_SPEAKER_MODEL");

    private static string? SegmentModel => Environment.GetEnvironmentVariable("CLIPMANAGER_SEGMENT_MODEL");

    [Fact]
    public void Timeline_MajorityAndNearestSpeaker()
    {
        // 0–1 s Person 0, 1–1,5 s Pause, 1,5–3 s Person 1
        var labels = Enumerable.Range(0, 300).Select(i => i < 100 ? 0 : i < 150 ? -1 : 1).ToArray();
        var timeline = new SpeakerTimeline(labels);
        Assert.Equal(2, timeline.Count);
        Assert.Equal(0, timeline.At(0.2, 0.6));
        Assert.Equal(1, timeline.At(0.9, 2.5)); // meiste Zeit Person 1
        Assert.Equal(0, timeline.At(1.1, 1.2)); // Pause: nächste Person ist 0
        Assert.Equal(1, timeline.At(1.4, 1.45));
        Assert.Equal(-1, new SpeakerTimeline(Enumerable.Repeat(-1, 600).ToArray()).At(1, 2));
    }

    [Fact]
    public void ChunkStarts_CoverTheWholeTrack()
    {
        Assert.Equal(new[] { 0 }, SpeakerSegmenter.ChunkStarts(50_000, 16_000));
        var starts = SpeakerSegmenter.ChunkStarts(400_000, 16_000);
        Assert.Equal(0, starts[0]);
        Assert.Equal(400_000 - SpeakerSegmenter.Window, starts[^1]);
        Assert.All(starts.Zip(starts.Skip(1)), p => Assert.InRange(p.Second - p.First, 1, 16_000));
    }

    [Fact]
    public async Task Recognition_SplitsOneSegmentAtSpeakerChange()
    {
        using var dir = new TempDir();
        var wav = Path.Combine(dir.Path, "discord.wav");
        WriteWav(wav, 48_000, 6);
        var settings = new CaptionData { Tracks = new() { 3 } };

        // Whisper liefert einen Satz über zwei Personen ohne Pause
        Task<List<RecognizedSegment>> Fake(float[] samples, string lang, SpeechActivity? activity, IProgress<double>? p, CancellationToken ct) =>
            Task.FromResult(new List<RecognizedSegment>
            {
                new(0.5, 3.5, new[]
                {
                    new CaptionWord { Text = "kommst", Start = 0.5, End = 0.9 },
                    new CaptionWord { Text = "du?", Start = 0.9, End = 1.4 },
                    new CaptionWord { Text = "ja", Start = 1.5, End = 1.8 },
                    new CaptionWord { Text = "gleich", Start = 1.8, End = 2.3 },
                }),
            });

        SpeakerTimeline Diar(float[] samples, IReadOnlyList<SegmentChunk>? segments, CancellationToken ct) =>
            new(Enumerable.Range(0, 600).Select(i => i < 145 ? 0 : 1).ToArray());

        var result = await CaptionRecognition.RunAsync(settings, 0, 6, new[] { new CaptionTrackAudio(3, wav, "Discord") }, Fake, Diar, "Kev");
        Assert.Equal(2, result.Lines.Count);
        Assert.Equal("kommst du?", result.Lines[0].Text);
        Assert.Equal("ja gleich", result.Lines[1].Text);
        Assert.NotEqual(result.Lines[0].Speaker, result.Lines[1].Speaker);
        Assert.Equal(1.5, result.Lines[1].Start, 6);
    }

    /// <summary>Echte Stimmen-Trennung, nur mit Modell (CLIPMANAGER_SPEAKER_MODEL) und WAVs mit zwei Stimmen (CLIPMANAGER_SPEAKER_TEST_DIR).</summary>
    [Fact]
    public void RealModel_SeparatesTwoVoices()
    {
        var dir = Environment.GetEnvironmentVariable("CLIPMANAGER_SPEAKER_TEST_DIR");
        if (SpeakerModel is not { } model || !File.Exists(model) || dir == null || !Directory.Exists(dir))
        {
            return;
        }

        // a1, b1, a2, b2 … abwechselnd zwei Stimmen, hintereinander zu einer Spur
        var files = Directory.GetFiles(dir, "*.wav").OrderBy(f => f).ToList();
        var all = new List<float>();
        var pieces = new List<(double, double)>();
        foreach (var f in files)
        {
            var s = SpeechAudio.Read(f, 0, 60);
            pieces.Add((all.Count / 16000.0, (all.Count + s.Length) / 16000.0));
            all.AddRange(s);
            all.AddRange(new float[8000]);
        }

        using var diarizer = new SpeakerDiarizer(model, gpu: false);
        var samples = all.ToArray();
        var timeline = diarizer.DiarizeWindows(samples, SpeechActivity.FromLevel(samples));
        var labels = pieces.Select(p => timeline.At(p.Item1, p.Item2)).ToArray();
        var expected = files.Select(f => Path.GetFileName(f).StartsWith("a", StringComparison.Ordinal) ? 0 : 1).ToArray();
        Assert.Equal(expected, labels);
    }

    /// <summary>
    /// Ganzer Ablauf mit echtem Whisper (CLIPMANAGER_WHISPER_MODEL) und Stimmen-Modell: zwei Stimmen abwechselnd
    /// auf einer Spur (CLIPMANAGER_SPEAKER_TEST_DIR, a*.wav / b*.wav) → Text + zwei Personen.
    /// </summary>
    [Fact]
    public async Task RealWhisper_RecognizesAndSeparates()
    {
        var whisper = Environment.GetEnvironmentVariable("CLIPMANAGER_WHISPER_MODEL");
        var dir = Environment.GetEnvironmentVariable("CLIPMANAGER_SPEAKER_TEST_DIR");
        if (whisper is null || !File.Exists(whisper) || SpeakerModel is not { } model || !File.Exists(model) || dir == null
            || SegmentModel is not { } segment || !File.Exists(segment))
        {
            return;
        }

        var files = Directory.GetFiles(dir, "*.wav").OrderBy(f => f).ToList();
        var all = new List<float>(new float[16000]);
        foreach (var f in files)
        {
            all.AddRange(SpeechAudio.Read(f, 0, 60));
            all.AddRange(new float[12000]);
        }

        using var temp = new TempDir();
        var wav = Path.Combine(temp.Path, "spur.wav");
        using (var w = new BinaryWriter(File.Create(wav)))
        {
            w.Write("RIFF"u8.ToArray());
            w.Write(36 + all.Count * 2);
            w.Write("WAVEfmt "u8.ToArray());
            w.Write(16);
            w.Write((short)1);
            w.Write((short)1);
            w.Write(16000);
            w.Write(32000);
            w.Write((short)2);
            w.Write((short)16);
            w.Write("data"u8.ToArray());
            w.Write(all.Count * 2);
            foreach (var v in all)
            {
                w.Write((short)Math.Clamp(v * 32767, -32768, 32767));
            }
        }

        using var diarizer = new SpeakerDiarizer(model, gpu: false);
        using var segmenter = new SpeakerSegmenter(segment, gpu: false);
        var settings = new CaptionData { Tracks = new() { 0 }, Language = "de" };
        var result = await CaptionRecognition.RunAsync(
            settings,
            0,
            all.Count / 16000.0,
            new[] { new CaptionTrackAudio(0, wav, "Discord") },
            (s, lang, activity, p, ct) => SpeechRecognizer.RecognizeAsync(whisper, s, lang, p, ct, null, activity),
            (s, chunks, ct) => chunks != null ? diarizer.DiarizeWindows(s, chunks, ct) : diarizer.DiarizeWindows(s, SpeechActivity.FromLevel(s), ct),
            "Kev",
            segment: (s, ct) => segmenter.Run(s, SpeakerSegmenter.StepFor(s.Length), ct));
        var text = string.Join(" / ", result.Lines.Select(l => $"{l.Speaker}@{l.Start:0.0}: {l.Text}"));
        Console.WriteLine(text);
        Assert.Contains("hinten", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Wand", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, result.Speakers.Count);
        Assert.All(result.Lines, l => Assert.True(l.Words.Count > 0 && l.Words[0].Start >= l.Start - 0.01));
    }

    /// <summary>Sinus 440 Hz, Stereo, 16 Bit.</summary>
    private static void WriteWav(string path, int rate, double seconds, double silentFrom = -1, double silentTo = -1)
    {
        var frames = (int)(rate * seconds);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8.ToArray());
        w.Write(36 + frames * 4);
        w.Write("WAVEfmt "u8.ToArray());
        w.Write(16);
        w.Write((short)1);
        w.Write((short)2);
        w.Write(rate);
        w.Write(rate * 4);
        w.Write((short)4);
        w.Write((short)16);
        w.Write("data"u8.ToArray());
        w.Write(frames * 4);
        for (var i = 0; i < frames; i++)
        {
            var t = (double)i / rate;
            var v = t >= silentFrom && t < silentTo ? (short)0 : (short)(0.3 * 32767 * Math.Sin(2 * Math.PI * 440 * i / rate));
            w.Write(v);
            w.Write(v);
        }
    }
}
