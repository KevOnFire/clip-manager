using ClipManager.Core.Editing;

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
    public void Chunks_CutAtPauses_SkipSilence_StayShort()
    {
        // 0–40 s Gerede mit kurzen Pausen alle 6 s, 40–70 s Stille, 70–75 s Satz, dann 40 s ohne jede Pause
        var parts = new List<(double, double)>();
        for (var t = 0.0; t < 40; t += 6)
        {
            parts.Add((t, t + 5.4));
        }

        parts.Add((70, 75));
        parts.Add((80, 120));
        var audio = Audio(120, parts.ToArray());
        var chunks = ClipManager.Core.Media.Speech.SpeechRecognizer.Chunks(audio);
        var rate = ClipManager.Core.Media.Speech.SpeechAudio.Rate;
        Assert.All(chunks, c => Assert.True(c.Length <= rate * 25 + rate / 50));
        Assert.All(chunks, c => Assert.True(c.Length >= rate / 4));

        // jede Sprechstelle liegt in einem Stück
        foreach (var t in new[] { 1.0, 13.0, 25.0, 37.0, 72.0, 85.0, 100.0, 118.0 })
        {
            Assert.Contains(chunks, c => c.From <= t * rate && c.From + c.Length > t * rate);
        }

        // die stille Mitte (45–65 s) bekommt Whisper nicht
        Assert.DoesNotContain(chunks, c => c.From <= 55 * rate && c.From + c.Length > 55 * rate);
        // Schnitte im Gerede liegen in Pausen (5,4–6 s usw.)
        foreach (var c in chunks.Where(c => c.From > 0 && c.From < 40 * rate))
        {
            var at = c.From / (double)rate % 6;
            Assert.InRange(at, 5.3, 6.05);
        }
    }
}
