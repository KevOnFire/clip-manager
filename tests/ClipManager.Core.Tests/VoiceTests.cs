using System.Text.Json;
using ClipManager.Core.Editing;
using ClipManager.Core.Media;

namespace ClipManager.Core.Tests;

public class VoiceTests
{
    private const int Rate = 48000;

    private static TimeRange Range(double a, double b) => new(TimeSpan.FromSeconds(a), TimeSpan.FromSeconds(b));

    private static OverlayItem Template(double length) => new()
    {
        Kind = OverlayKind.Sound, SoundPath = "a.wav", VoicePath = "a.wav", VoiceId = "v", SoundLength = length, FadeIn = 0.5, FadeOut = 0.4,
    };

    [Fact]
    public void Cut_ShortensAndMapsBack()
    {
        var edit = new VoiceEdit(10);
        edit.Set(2, 4, VoicePartKind.Cut);
        Assert.Equal(8, edit.OutputLength, 3);
        Assert.Equal(1, edit.ToSource(1), 3);
        Assert.Equal(5, edit.ToSource(3), 3);
        Assert.Equal(10, edit.ToSource(99), 3);
    }

    [Fact]
    public void NewPart_ReplacesWhatIsBelow()
    {
        var edit = new VoiceEdit(10);
        edit.Set(1, 5, VoicePartKind.Volume, 6);
        edit.Set(2, 3, VoicePartKind.Mute);
        Assert.Equal(new[] { (1.0, 2.0), (2.0, 3.0), (3.0, 5.0) }, edit.Parts.Select(p => (p.Start, p.End)));
        Assert.Equal(0, edit.GainAt(2.5));
        Assert.Equal(1.995, edit.GainAt(4), 2);
        edit.Set(1, 5, VoicePartKind.Volume, 0);
        Assert.Empty(edit.Parts);
    }

    [Fact]
    public void Resize_StopsAtNeighbourAndKeepsMinimum()
    {
        var edit = new VoiceEdit(10);
        edit.Set(1, 2, VoicePartKind.Mute);
        edit.Set(4, 5, VoicePartKind.Cut);
        var part = edit.Resize(edit.Parts[0], end: 8);
        Assert.Equal(4, part.End, 3);
        part = edit.Resize(part, start: 9);
        Assert.Equal(4 - VoiceEdit.MinPart, part.Start, 3);
        Assert.Equal(2, edit.Parts.Count);
    }

    [Fact]
    public void Undo_GoesBackStepByStep()
    {
        var edit = new VoiceEdit(10);
        Assert.False(edit.Undo());
        edit.Remember();
        edit.Set(1, 2, VoicePartKind.Cut);
        edit.Remember();
        edit.Set(3, 4, VoicePartKind.Volume, 3);
        edit.Set(3, 4, VoicePartKind.Volume, 9); // Regler: ein Schritt
        Assert.True(edit.Undo());
        Assert.Single(edit.Parts);
        Assert.True(edit.Undo());
        Assert.Empty(edit.Parts);
        Assert.False(edit.CanUndo);
    }

    [Fact]
    public void Render_CutsMutesAndChangesVolume()
    {
        var samples = Enumerable.Repeat(0.2f, Rate * 4).ToArray();
        var edit = new VoiceEdit(4);
        edit.Set(0, 1, VoicePartKind.Cut);
        edit.Set(1.5, 2, VoicePartKind.Mute);
        edit.Set(3, 4, VoicePartKind.Volume, 6);
        var result = VoiceFile.Render(samples, Rate, edit);
        Assert.Equal(Rate * 3, result.Length);
        Assert.Equal(0.2f, result[Rate / 4], 3);
        Assert.Equal(0f, result[(int)(Rate * 0.75)], 3);
        Assert.Equal(0.2f, result[(int)(Rate * 1.5)], 3);
        Assert.Equal(0.399f, result[(int)(Rate * 2.5)], 2);

        // Keine Sprünge (Knacken) an den Kanten
        for (var i = 1; i < result.Length; i++)
        {
            Assert.True(Math.Abs(result[i] - result[i - 1]) < 0.01, $"Sprung bei {i}");
        }
    }

    [Fact]
    public void Render_LoudStaysBelowOne_AllCutIsEmpty()
    {
        var samples = Enumerable.Repeat(-0.8f, Rate).ToArray();
        var edit = new VoiceEdit(1);
        edit.Set(0, 1, VoicePartKind.Volume, 12);
        Assert.All(VoiceFile.Render(samples, Rate, edit), s => Assert.InRange(s, -1f, 0f));
        edit.Set(0, 1, VoicePartKind.Cut);
        Assert.Empty(VoiceFile.Render(samples, Rate, edit));
        Assert.Equal(0, edit.OutputLength);
    }

    [Fact]
    public void Capture_OneSidedMicEndsUpOnBothSides()
    {
        var folder = Directory.CreateTempSubdirectory("voice").FullName;
        try
        {
            var raw = Path.Combine(folder, "roh.f32");
            var data = new float[Rate * 2 * 2];
            for (var i = 0; i < Rate * 2; i++)
            {
                data[i * 2] = i < Rate ? 0.9f : 0.5f; // rechts bleibt still
            }

            File.WriteAllBytes(raw, System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan()).ToArray());
            var wav = Path.Combine(folder, "a.wav");
            Assert.Equal(0.5f, VoiceFile.FromCapture(raw, 2, Rate, Rate, wav), 3); // erste Sekunde (Vorlauf) zählt nicht
            Assert.Equal(1, OverlaySounds.WavSeconds(wav)!.Value, 3);
            Assert.All(VoiceFile.Read(wav), s => Assert.Equal(0.5f, s, 3));

            var edit = new VoiceEdit(1);
            Assert.Equal(wav, VoiceFile.Bake(wav, edit));
            edit.Set(0.2, 0.7, VoicePartKind.Cut);
            var baked = VoiceFile.Bake(wav, edit);
            Assert.NotEqual(wav, baked);
            Assert.Equal(baked, VoiceFile.Bake(wav, new VoiceEdit(1, edit.Parts)));
            Assert.Equal(0.5, OverlaySounds.WavSeconds(baked)!.Value, 3);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void CatchUp_TakesTheTimeOutOfThePause()
    {
        // Durchgehend gesprochen, Pause nur bei 2,5–2,8 s und 6,2–6,5 s
        var samples = Enumerable.Range(0, Rate * 8).Select(i => i / (double)Rate is (>= 2.5 and < 2.8) or (>= 6.2 and < 6.5) ? 0f : 0.5f).ToArray();
        var result = VoiceFile.CatchUp(samples, Rate, new[] { (2.0, 0.1), (6.0, 0.15) });
        Assert.Equal(Rate * 7.75, result.Length, 1.0);
        Assert.Equal(Rate * 0.35, result.Count(s => s == 0), Rate * 0.012);
        Assert.Equal(0.5f, result[(int)(2.45 * Rate)]);
        Assert.Equal(samples, VoiceFile.CatchUp(samples, Rate, new[] { (7.99, 0.1) })); // kein Platz mehr
    }

    [Fact]
    public void Place_WithoutCutsIsOneBar()
    {
        var item = Assert.Single(VoiceLayout.Place(Template(3), 2, new[] { Range(0, 20) }, Array.Empty<SpeedRange>(), 20));
        Assert.Equal((2, 5), (Math.Round(item.Start, 3), Math.Round(item.End, 3)));
        Assert.Equal(0.5, item.FadeIn);
        Assert.Equal(0.4, item.FadeOut);
    }

    [Fact]
    public void Place_ContinuesAfterCutOutPart()
    {
        var items = VoiceLayout.Place(Template(6), 2, new[] { Range(0, 4), Range(10, 20) }, Array.Empty<SpeedRange>(), 20);
        Assert.Equal(2, items.Count);
        Assert.Equal((2, 4, 0), (items[0].Start, items[0].End, items[0].SoundOffset));
        Assert.Equal((10, 14, 2), (items[1].Start, Math.Round(items[1].End, 3), items[1].SoundOffset));
        Assert.Equal((0.5, 0), (items[0].FadeIn, items[0].FadeOut));
        Assert.Equal((0, 0.4), (items[1].FadeIn, items[1].FadeOut));
    }

    [Fact]
    public void Place_CountsRealTimeInSlowMotion()
    {
        // 2–4 s laufen halb so schnell, sind also 4 s lang zu sehen
        var speeds = new[] { SpeedRange.Create(Range(2, 4), 0.5, 0, 0, false) };
        var item = Assert.Single(VoiceLayout.Place(Template(5), 2, new[] { Range(0, 20) }, speeds, 20));
        Assert.Equal(5, item.End, 2);
        Assert.Equal(5, new SoundTiming(item, speeds).Total, 2);
    }

    [Fact]
    public void Replace_KeepsBarsTheUserShortened()
    {
        var kept = new[] { Range(0, 20) };
        var none = Array.Empty<SpeedRange>();
        var before = new VoiceEdit(10);
        var after = new VoiceEdit(10);
        after.Set(4, 5, VoicePartKind.Cut);
        Assert.Equal((4, 4, 8), (after.ToOutput(4), after.ToOutput(4.5), after.ToOutput(9)));

        // Nicht gekürzt: geht wieder bis zum Ende, auch wenn die Aufnahme danach länger ist
        var full = VoiceLayout.Place(Template(9), 2, kept, none, 20);
        var item = Assert.Single(VoiceLayout.Replace(full, Template(10), after, before, kept, none, 20));
        Assert.Equal((2, 12), (item.Start, Math.Round(item.End, 3)));

        // Vorne 1 s und hinten 2 s weggezogen: bleibt so, nur der rausgeschnittene Teil fehlt
        var bar = VoiceLayout.Place(Template(10), 2, kept, none, 20)[0];
        (bar.Start, bar.SoundOffset, bar.End) = (3, 1, 10);
        item = Assert.Single(VoiceLayout.Replace([bar], Template(9), before, after, kept, none, 20));
        Assert.Equal((3, 1, 9), (item.Start, Math.Round(item.SoundOffset, 3), Math.Round(item.End, 3)));
        Assert.Equal(9, item.SoundLength);
    }

    [Fact]
    public void Place_AfterTheLastKeptPartIsEmpty() =>
        Assert.Empty(VoiceLayout.Place(Template(3), 10, new[] { Range(0, 5) }, Array.Empty<SpeedRange>(), 20));

    [Fact]
    public void SetVoice_ReplacesItsBarsInOneStep_AndSurvivesSaving()
    {
        var tl = new EditTimeline(TimeSpan.FromSeconds(20));
        tl.AddOverlay(new OverlayItem { Kind = OverlayKind.Text, Text = "Hi", End = 5 });
        var template = Template(6);
        template.VoiceParts = [new VoicePart(1, 2, VoicePartKind.Volume, -6)];
        tl.SetVoice("v", VoiceLayout.Place(template, 2, new[] { Range(0, 4), Range(10, 20) }, tl.Speeds, 20));
        Assert.Equal(3, tl.Overlays.Count);

        var state = JsonSerializer.Deserialize<ClipEditState>(JsonSerializer.Serialize(tl.ToState()))!;
        var back = new EditTimeline(TimeSpan.FromSeconds(20));
        back.Load(state);
        var voice = back.Overlays.First(o => o.IsVoice);
        Assert.Equal(template.VoiceParts, voice.VoiceParts);

        tl.SetVoice("v", VoiceLayout.Place(Template(2), 2, tl.KeptRanges, tl.Speeds, 20));
        Assert.Equal(2, tl.Overlays.Count);
        tl.Undo();
        Assert.Equal(3, tl.Overlays.Count);
        tl.Undo();
        Assert.Single(tl.Overlays);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(2000)]
    public void Spectrum_ShowsToneInItsBar(double hz)
    {
        var samples = Enumerable.Range(0, VoiceSpectrum.Window).Select(i => (float)(0.3 * Math.Sin(2 * Math.PI * hz * i / Rate))).ToArray();
        var bands = VoiceSpectrum.Bands(samples, Rate, 32);
        var expected = Math.Log2(hz / 90) / 6 * 32;
        Assert.InRange(Array.IndexOf(bands, bands.Max()), expected - 3, expected + 3);
        Assert.True(bands.Max() > 0.8);
        Assert.All(VoiceSpectrum.Bands(new float[VoiceSpectrum.Window], Rate, 32), b => Assert.Equal(0, b));
    }
}
