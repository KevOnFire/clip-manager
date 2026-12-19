using ClipManager.Core.Editing;
using ClipManager.Core.Media.Speech;

namespace ClipManager.Core.Tests;

public class CaptionEditingTests
{
    private static CaptionLine Line(double start, string speaker, params string[] words)
    {
        var line = new CaptionLine { Start = start, Speaker = speaker };
        var at = start;
        foreach (var w in words)
        {
            line.Words.Add(new CaptionWord { Text = w, Start = at, End = at + 0.4 });
            at += 0.5;
        }

        line.End = at - 0.1;
        return line;
    }

    [Fact]
    public void AddLine_InsertsSortedAndStopsAtNextLine()
    {
        var data = new CaptionData();
        data.Lines.Add(Line(0, "a", "eins", "zwei"));
        data.Lines.Add(Line(5, "a", "drei"));
        var i = CaptionEditing.AddLine(data, 4, "b", "hallo du");
        Assert.Equal(1, i);
        Assert.Equal("hallo du", data.Lines[1].Text);
        Assert.Equal(5, data.Lines[1].End, 6); // nicht in die nächste Zeile hinein
        Assert.Equal("b", data.Lines[1].Speaker);

        var j = CaptionEditing.AddLine(data, 10, "a", "  ", limit: 11);
        Assert.Equal("Text", data.Lines[j].Text);
        Assert.Equal(11, data.Lines[j].End, 6);
    }

    [Fact]
    public void Split_AtPlayhead_And_MergeBack()
    {
        var data = new CaptionData();
        data.Lines.Add(Line(0, "a", "kommst", "du", "ja", "gleich"));
        Assert.True(CaptionEditing.Split(data, 0, 1.0));
        Assert.Equal("kommst du", data.Lines[0].Text);
        Assert.Equal("ja gleich", data.Lines[1].Text);
        Assert.Equal(1.0, data.Lines[1].Start, 6);
        Assert.True(data.Lines[0].End <= data.Lines[1].Start);

        Assert.True(CaptionEditing.MergeWithNext(data, 0));
        Assert.Single(data.Lines);
        Assert.Equal("kommst du ja gleich", data.Lines[0].Text);
        Assert.False(CaptionEditing.Split(new CaptionData { Lines = { Line(0, "a", "allein") } }, 0, 0.2));
    }

    [Fact]
    public void SetTimes_StretchesWords()
    {
        var data = new CaptionData();
        data.Lines.Add(Line(2, "a", "a", "b"));
        Assert.True(CaptionEditing.SetTimes(data, 0, 1, 3));
        var line = data.Lines[0];
        Assert.Equal(1, line.Start, 6);
        Assert.Equal(3, line.End, 6);
        Assert.Equal(1, line.Words[0].Start, 6);
        Assert.True(line.Words[1].Start > line.Words[0].Start && line.Words[1].End <= 3);
        Assert.False(CaptionEditing.SetTimes(data, 0, 1, 1.1));
    }

    [Fact]
    public void ReplaceAll_WholeWordsIgnoringCaseKeepsPunctuation()
    {
        var data = new CaptionData();
        data.Lines.Add(Line(0, "a", "Kevin,", "wo", "bist", "du?"));
        data.Lines.Add(Line(5, "a", "kevin", "kevinho", "Kevin!"));
        Assert.Equal(3, CaptionEditing.Count(data, "kevin"));
        Assert.Equal(3, CaptionEditing.ReplaceAll(data, "kevin", "Kev"));
        Assert.Equal("Kev, wo bist du?", data.Lines[0].Text);
        Assert.Equal("Kev kevinho Kev!", data.Lines[1].Text);

        // mehrere Wörter, auch zu einem
        Assert.Equal(1, CaptionEditing.ReplaceAll(data, "wo bist", "wohin"));
        Assert.Equal("Kev, wohin du?", data.Lines[0].Text);

        // leer = Wort löschen, leere Zeilen fallen weg
        CaptionEditing.ReplaceAll(data, "kev", "");
        CaptionEditing.ReplaceAll(data, "kevinho", "");
        Assert.Single(data.Lines);
    }

    [Fact]
    public void AddSpeaker_GetsFreeIdNameAndColor()
    {
        var data = new CaptionData();
        data.Speakers.Add(new CaptionSpeaker { Id = "t2", Name = "Kev", Color = "#FFD54A" });
        var id = CaptionEditing.AddSpeaker(data);
        Assert.Equal("m1", id);
        Assert.Equal("Person 2", data.FindSpeaker(id)!.Name);
        Assert.Equal("#4FC3F7", data.FindSpeaker(id)!.Color);
        Assert.Equal("m2", CaptionEditing.AddSpeaker(data, "Jonas"));
        Assert.Equal("Jonas", data.FindSpeaker("m2")!.Name);
    }

    [Fact]
    public void MergeSpeakers_MovesLinesAndRemovesPerson()
    {
        var data = new CaptionData();
        data.Speakers.Add(new CaptionSpeaker { Id = "s1", Name = "Person 1" });
        data.Speakers.Add(new CaptionSpeaker { Id = "s2", Name = "Person 2" });
        data.Lines.Add(Line(0, "s1", "hi"));
        data.Lines.Add(Line(2, "s2", "na", "du", "wie", "gehts"));
        data.Lines.Add(Line(5, "s2", "gut"));
        Assert.Equal("na du wie gehts", CaptionEditing.LongestLine(data, "s2")!.Text);
        Assert.Null(CaptionEditing.LongestLine(data, "s2", 10, 20));

        Assert.Equal(2, CaptionEditing.MergeSpeakers(data, "s2", "s1"));
        Assert.All(data.Lines, l => Assert.Equal("s1", l.Speaker));
        Assert.Single(data.Speakers);
        Assert.Equal(0, CaptionEditing.MergeSpeakers(data, "s1", "s1"));
        Assert.Equal(0, CaptionEditing.MergeSpeakers(data, "s9", "s1"));
    }
}

public class SpeechChunkTests
{
    [Fact]
    public void PromptFor_MakesShortWordList()
    {
        Assert.Null(ClipManager.Core.Media.Speech.SpeechOptions.PromptFor("  "));
        Assert.Equal("Kev, Jonas, Valorant, Spike.", ClipManager.Core.Media.Speech.SpeechOptions.PromptFor("Kev, Jonas;jonas\nValorant ,Spike"));
        Assert.Equal("Rocket League, Kev.", ClipManager.Core.Media.Speech.SpeechOptions.PromptFor("Rocket League, Kev"));
        Assert.Equal("a, b, c, d, e.", ClipManager.Core.Media.Speech.SpeechOptions.PromptFor("a b c d e"));
        var options = ClipManager.Core.Media.Speech.SpeechOptions.For("C:/x/ggml-large-v3-turbo-german-q5_0.bin", "Kev");
        Assert.Equal(5, options.BeamSize);
        Assert.Equal(1, ClipManager.Core.Media.Speech.SpeechOptions.For("ggml-small-q5_1.bin").BeamSize);
    }

    /// <summary>Ton mit "Sprache" (Sinus) in den angegebenen Bereichen, dazwischen leises Rauschen.</summary>
    private static float[] Audio(double seconds, params (double From, double To)[] speech)
    {
        var rate = ClipManager.Core.Media.Speech.SpeechAudio.Rate;
        var random = new Random(1);
        var s = new float[(int)(seconds * rate)];
        for (var i = 0; i < s.Length; i++)
        {
            var t = i / (double)rate;
            var talking = speech.Any(r => t >= r.From && t < r.To);
            s[i] = (float)((talking ? 0.2 * Math.Sin(2 * Math.PI * 220 * t) : 0) + (random.NextDouble() - 0.5) * 0.002);
        }

        return s;
    }

    [Fact]
    public void Activity_FromLevel_FindsSpeech()
    {
        var audio = Audio(20, (1, 3), (6, 6.8), (12, 18));
        var activity = SpeechActivity.FromLevel(audio);
        var regions = activity.Regions();
        Assert.Equal(3, regions.Count);
        Assert.InRange(regions[0].Start, 0.8, 1.1);
        Assert.InRange(regions[0].End, 2.9, 3.2);
        Assert.InRange(regions[1].Start, 5.8, 6.1);
        Assert.InRange(regions[2].End, 17.9, 18.2);
        Assert.True(activity.Mean(8, 11) < 0.05);
        Assert.True(activity.Mean(13, 17) > 0.9);
    }

    [Fact]
    public void Activity_FromSegments_AveragesWindows()
    {
        // zwei Fenster überlappen bei 5–10 s: eins sagt Sprache, das andere nicht → Mittelwert
        var frames = (SpeakerSegmenter.Window - SpeakerSegmenter.FrameSize) / SpeakerSegmenter.FrameShift + 1;
        float[] Speech(Func<double, float> at) => Enumerable.Range(0, frames)
            .Select(f => at(SpeakerSegmenter.FrameCenter(f) / SpeechAudio.Rate)).ToArray();
        var a = new SegmentChunk(0, new bool[frames, 3], Speech(t => t >= 2 ? 1f : 0f));
        var b = new SegmentChunk(5 * SpeechAudio.Rate, new bool[frames, 3], Speech(t => 0f));
        var activity = SpeechActivity.FromSegments(new[] { a, b }, 15 * SpeechAudio.Rate);
        Assert.Equal(1500, activity.Count);
        Assert.InRange(activity.Mean(0, 1.9), 0, 0.01);
        Assert.InRange(activity.Mean(2.1, 4.9), 0.99, 1);
        Assert.InRange(activity.Mean(5.2, 9.8), 0.45, 0.55);
        Assert.InRange(activity.Mean(10.2, 14.9), 0, 0.01);
    }

    [Fact]
    public void PlanChunks_PadsGroupsAndStaysShort()
    {
        var samples = new float[130 * SpeechAudio.Rate];
        var regions = new List<SpeechRegion>
        {
            new(1.0, 3.0), new(3.8, 6.0), // kurze Pause: ein Stück
            new(12.0, 14.0), // lange Pause davor: neues Stück
            new(14.5, 20.0), new(20.5, 30.0), // würde über 25 s gehen: neues Stück
            new(40.0, 100.0), // ohne Pause, 60 s lang: wird geteilt
            new(129.8, 130.0),
        };
        var chunks = SpeechRecognizer.PlanChunks(regions, samples);
        Assert.All(chunks, c => Assert.True(c.To - c.From <= SpeechRecognizer.MaxChunkSeconds + 0.01));
        Assert.Equal((0.6, 6.4), (Math.Round(chunks[0].From, 2), Math.Round(chunks[0].To, 2)));
        Assert.Equal(11.6, chunks[1].From, 2);
        // jede Sprechstelle liegt ganz in einem Stück
        foreach (var r in regions)
        {
            Assert.Contains(chunks, c => c.From <= r.Start + 1e-9 && c.To >= r.End - 1e-9 || r.Length > 20);
        }

        // die 60 s am Stück sind vollständig abgedeckt, ohne Lücke
        var inLong = chunks.Where(c => c.To > 40 && c.From < 100).OrderBy(c => c.From).ToList();
        Assert.True(inLong.Count >= 3);
        Assert.True(inLong[0].From <= 40);
        Assert.True(inLong[^1].To >= 100);
        Assert.All(inLong.Zip(inLong.Skip(1)), p => Assert.True(p.Second.From <= p.First.To + 1e-9));
        Assert.Equal(130, chunks[^1].To, 2);
        Assert.Empty(SpeechRecognizer.PlanChunks(new List<SpeechRegion>(), samples));
    }

    [Fact]
    public void Uncovered_FindsSpeechWithoutWords()
    {
        var p = new float[2000];
        for (var i = 100; i < 400; i++)
        {
            p[i] = 1; // 1–4 s Sprache
        }

        for (var i = 1000; i < 1600; i++)
        {
            p[i] = 1; // 10–16 s Sprache
        }

        var activity = new SpeechActivity(p);
        var words = new List<CaptionWord>
        {
            new() { Text = "hallo", Start = 1.2, End = 1.6 },
            new() { Text = "du", Start = 1.7, End = 3.8 },
            new() { Text = "ende", Start = 15.0, End = 15.5 },
        };
        var gaps = SpeechRecognizer.Uncovered(activity.Regions(), activity, words, 20);
        var gap = Assert.Single(gaps);
        Assert.InRange(gap.Part.Start, 9.9, 10.1);
        Assert.InRange(gap.Part.End, 14.4, 14.6);
        Assert.True(gap.Window.From < gap.Part.Start && gap.Window.To > gap.Part.End);
    }

    [Fact]
    public void Clean_DropsInventedText()
    {
        var audio = Audio(20, (0, 10));
        var p = new float[2000];
        for (var i = 0; i < 1000; i++)
        {
            p[i] = 1;
        }

        var activity = new SpeechActivity(p);
        SpeechRecognizer.Decoded Seg(double start, float noSpeech, float sure, params string[] words) =>
            new(new RecognizedSegment(start, start + words.Length * 0.4, words.Select((w, i) => new CaptionWord { Text = w, Start = start + i * 0.4, End = start + i * 0.4 + 0.35, Confidence = sure }).ToList()), noSpeech);
        var found = new List<SpeechRecognizer.Decoded>
        {
            Seg(1, 0.1f, 0.9f, "Hallo", "*Groan*", "Leute"), // Geräusch-Beschreibung fliegt raus, Rest bleibt
            Seg(3, 0.1f, 0.9f, "Untertitel", "im", "Auftrag", "des", "ZDF"),
            Seg(5, 0.1f, 0.9f, "ja", "ja", "ja", "ja", "ja", "ja", "ja", "ja"),
            Seg(14, 0.7f, 0.9f, "Danke."), // Stille-Teil (kein Ton): weg
            Seg(12, 0.9f, 0.3f, "Tschüss"), // keine Sprache, Whisper selbst unsicher: weg
            Seg(8.2, 0.1f, 0.2f, "Ah!"), // einzelnes Wort, ganz unsicher: weg
            Seg(9, 0.1f, 0.9f, "Ja."), // kurz, aber sicher: bleibt
        };
        var result = SpeechRecognizer.Clean(found, audio, activity);
        Assert.Equal(3, result.Count);
        Assert.Equal("Hallo Leute", result[0].Text);
        Assert.Equal("ja ja", result[1].Text);
        Assert.Equal("Ja.", result[2].Text);
    }

    [Fact]
    public void GermanSpelling_FixesSwissSs()
    {
        Assert.Equal("Spaß", GermanSpelling.Fix("Spass"));
        Assert.Equal("dreißig,", GermanSpelling.Fix("dreissig,"));
        Assert.Equal("„Scheiße!“", GermanSpelling.Fix("„Scheisse!“"));
        Assert.Equal("weißt", GermanSpelling.Fix("weisst"));
        Assert.Equal("Größe", GermanSpelling.Fix("Grösse"));
        foreach (var keep in new[] { "muss", "dass", "Boss", "Pass", "bisschen", "Schuss", "lass", "SCHEISSE", "Weissbier" })
        {
            Assert.Equal(keep, GermanSpelling.Fix(keep));
        }
    }

    [Fact]
    public void Words_TakeConfidenceFromTokens()
    {
        var tokens = new List<Whisper.net.WhisperToken>
        {
            new() { Text = " Hal", Probability = 0.9f, DtwTimestamp = 100 },
            new() { Text = "lo", Probability = 0.4f, DtwTimestamp = 120 },
            new() { Text = ",", Probability = 0.1f, DtwTimestamp = 130 },
            new() { Text = " du", Probability = 0.95f, DtwTimestamp = 150 },
        };
        var words = SpeechRecognizer.Words(tokens, 0, 3);
        Assert.Equal(new[] { "Hallo,", "du" }, words.Select(w => w.Text).ToArray());
        Assert.Equal(0.4f, words[0].Confidence!.Value, 3); // Satzzeichen zählt nicht
        Assert.Equal(0.95f, words[1].Confidence!.Value, 3);
    }

    [Fact]
    public void Words_MoveStrayFirstWord_AndKeepLastWordShort()
    {
        // „Hier“ liegt laut DTW 8 s vor dem Rest, das letzte Wort reicht bis weit in die Pause
        var tokens = new List<Whisper.net.WhisperToken>
        {
            new() { Text = " Hier", Probability = 0.9f, DtwTimestamp = 1190 },
            new() { Text = " ist", Probability = 0.9f, DtwTimestamp = 1974 },
            new() { Text = " es", Probability = 0.9f, DtwTimestamp = 1994 },
            new() { Text = " nicht", Probability = 0.9f, DtwTimestamp = 2012 },
            new() { Text = ".", Probability = 0.9f, DtwTimestamp = 2150 },
        };
        var words = SpeechRecognizer.Words(tokens, 0, 25);
        Assert.Equal(19.74, words[1].Start, 2);
        Assert.InRange(words[0].Start, 19.0, 19.5); // direkt vor „ist“
        Assert.Equal(19.74, words[0].End, 2);
        Assert.InRange(words[^1].End, 20.3, 20.9); // nicht bis 21,5 s
    }

    [Fact]
    public void Balance_SplitsLongRunsEvenly()
    {
        // 34 s Sprache mit kurzen Pausen: früher 24 s + 10 s Rest, jetzt zwei etwa gleich lange Stücke
        var run = Enumerable.Range(0, 17).Select(i => new SpeechRegion(i * 2.0, i * 2.0 + 1.6)).ToList();
        var groups = SpeechRecognizer.Balance(run);
        Assert.Equal(2, groups.Count);
        Assert.All(groups, g => Assert.InRange(g.End - g.Start, 14, 20));
        Assert.Equal(0, groups[0].Start);
        Assert.Equal(run[^1].End, groups[^1].End);

        // passt alles in ein Stück: bleibt eins
        Assert.Single(SpeechRecognizer.Balance(run.Take(5).ToList()));
    }
}
