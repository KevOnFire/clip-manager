using System.Text.Json;
using ClipManager.Core.Editing;
using ClipManager.Core.Export;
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

    /// <summary>
    /// Eine Aufnahme ab Sekunde 2 läuft im fertigen Clip durch, egal was darunter liegt: Sekunde t der fertigen Aufnahme ist
    /// immer bei 2 + t zu hören.
    /// </summary>
    [Theory]
    [InlineData(5, 6, 1, 0)] // nur der Schnitt (3–4), alles normal schnell
    [InlineData(5, 6, 0.5, 0)] // erst der Schnitt (3–4), danach die Zeitlupe
    [InlineData(2.5, 5, 0.5, 0.3)] // Schnitt mitten in der Zeitlupe, mit Übergängen
    [InlineData(2.5, 6, 4, 0)] // Schnitt mitten im Zeitraffer
    public async Task RealFfmpeg_VoiceStaysInPlaceAcrossCutAndSpeed(double speedFrom, double speedTo, double speed, double ramp)
    {
        var ffmpeg = FfmpegLocator.Locate(null, Environment.GetEnvironmentVariable("CLIPMANAGER_FFMPEG_DIR") ?? "-", Environment.GetEnvironmentVariable("PATH"));
        if (ffmpeg == null)
        {
            return; // Kein ffmpeg auf diesem Rechner.
        }

        using var dir = new TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(dir.Path, "Größe & Töne")).FullName;
        var runner = new ProcessRunner();
        async Task Run(params string[] args)
        {
            var result = await runner.RunAsync(ffmpeg.Ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(args).ToList(), TimeSpan.FromSeconds(60));
            Assert.True(result.ExitCode == 0, result.StdErr);
        }

        var clip = Path.Combine(folder, "clip.mp4");
        await Run("-f", "lavfi", "-i", "testsrc2=s=160x90:r=30:d=12", "-c:v", "mpeg4", clip);

        // „Wörter“ in der fertigen Aufnahme (6 s). In der rohen liegt davor noch 1 s, die rausgeschnitten wird.
        var words = new[] { (From: 0.3, To: 0.7), (From: 0.9, To: 1.4), (From: 2.2, To: 2.6), (From: 3.3, To: 3.9), (From: 4.6, To: 5.4) };
        var recording = Path.Combine(folder, "aufnahme.wav");
        VoiceFile.Write(recording, Rate, Enumerable.Range(0, Rate * 7)
            .Select(i => (T: i / (double)Rate - 1, Tone: (float)(0.4 * Math.Sin(2 * Math.PI * 880 * i / Rate))))
            .Select(s => s.T < 0 || words.Any(w => s.T >= w.From && s.T < w.To) ? s.Tone : 0f).ToArray());
        var edit = new VoiceEdit(7);
        edit.Set(0, 1, VoicePartKind.Cut);

        var tl = new EditTimeline(TimeSpan.FromSeconds(12));
        tl.RemoveRange(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4));
        tl.SetSpeedRange(TimeSpan.FromSeconds(speedFrom), TimeSpan.FromSeconds(speedTo), speed, ramp, ramp);
        var template = new OverlayItem
        {
            Kind = OverlayKind.Sound, SoundPath = VoiceFile.Bake(recording, edit), VoicePath = recording, SoundLength = edit.OutputLength,
        };
        tl.SetVoice("v", VoiceLayout.Place(template, 2, tl.KeptRanges, tl.Speeds, 12));
        Assert.Equal(2, tl.Overlays.Count);

        var output = Path.Combine(folder, "out.mp4");
        var decoded = Path.Combine(folder, "out.raw");
        await Run(ExportCommand.Build(clip, output, tl.KeptRanges, Array.Empty<TrackEdit>(), new ExportPlan(300, 96, 90, 30, 1, false), VideoEncoder.Cpu, 90, 30,
            sourceWidth: 160, speeds: tl.Speeds, sounds: tl.Overlays.Select(SoundLayer.From).ToList()).Skip(4).ToArray());
        await Run("-i", output, "-map", "0:a:0", "-ac", "1", "-ar", "8000", "-f", "s16le", decoded);

        var bytes = await File.ReadAllBytesAsync(decoded);
        Assert.Equal(tl.OutputDuration.TotalSeconds, bytes.Length / 16000.0, 0.15);

        // Alle 10 ms: laut genau dann, wenn dort ein Wort ist (40 ms um die Kanten zählen nicht)
        for (var block = 0; (block + 1) * 160 <= bytes.Length; block++)
        {
            var t = block * 0.01 + 0.005 - 2;
            if (words.Any(w => Math.Abs(t - w.From) < 0.04 || Math.Abs(t - w.To) < 0.04))
            {
                continue;
            }

            var level = Enumerable.Range(0, 80).Average(i => Math.Abs((int)BitConverter.ToInt16(bytes, block * 160 + i * 2)));
            Assert.True(level > 1000 == words.Any(w => t > w.From && t < w.To), $"Sekunde {t:0.00} der Aufnahme: Pegel {level:0}");
        }
    }

    /// <summary>
    /// In starker Zeitlupe ist viel Ton unter einem kurzen Balken: 0,8 s Aufnahme brauchen bei 0,1× nur 0,08 s vom Clip.
    /// Das darf nicht als „zu kurz“ verloren gehen.
    /// </summary>
    [Theory]
    [InlineData(5, 0.8)] // ganze Aufnahme in der Zeitlupe
    [InlineData(2, 1.8)] // 1 s vor dem Schnitt, die letzten 0,8 s danach in der Zeitlupe
    public void Place_ShortRestInStrongSlowMotionIsNotLost(double start, double length)
    {
        var speeds = new[] { SpeedRange.Create(Range(5, 8), 0.1, 0, 0, false) };
        var items = VoiceLayout.Place(Template(length), start, new[] { Range(0, 3), Range(5, 20) }, speeds, 20);
        var heard = items.Sum(i => Math.Min(length - i.SoundOffset, new SoundTiming(i, speeds).Total));
        Assert.Equal(length, heard, 0.05);
    }

    [Fact]
    public void Replace_LeavesBarsAlone_WhenTheClipChangedSince()
    {
        var none = Array.Empty<SpeedRange>();
        var before = new VoiceEdit(6);
        var louder = new VoiceEdit(6, [new VoicePart(0, 1, VoicePartKind.Volume, 6)]);

        // Erst eingefügt, dann 4–5 s aus dem Clip geschnitten
        var bar = VoiceLayout.Place(Template(6), 2, new[] { Range(0, 20) }, none, 20);
        var item = Assert.Single(VoiceLayout.Replace(bar, Template(6), before, louder, new[] { Range(0, 4), Range(5, 20) }, none, 20));
        Assert.Equal((2, 8, 0), (item.Start, Math.Round(item.End, 3), item.SoundOffset));

        // Den mittleren von drei Balken gelöscht: kommt nicht zurück
        var kept = new[] { Range(0, 4), Range(10, 12), Range(15, 20) };
        var bars = VoiceLayout.Place(Template(6), 2, kept, none, 20);
        Assert.Equal(3, bars.Count);
        bars.RemoveAt(1);
        var left = VoiceLayout.Replace(bars, Template(6), before, louder, kept, none, 20);
        Assert.Equal(bars.Select(b => (b.Start, b.End, b.SoundOffset)), left.Select(b => (b.Start, Math.Round(b.End, 3), Math.Round(b.SoundOffset, 3))));
    }

    [Fact]
    public void Replace_KeptPieceCutOutLeavesNothing()
    {
        // Im Clip nur Sekunde 4–5 der Aufnahme behalten und genau die dann rausgeschnitten
        var kept = new[] { Range(0, 20) };
        var none = Array.Empty<SpeedRange>();
        var bar = VoiceLayout.Place(Template(10), 2, kept, none, 20)[0];
        (bar.Start, bar.SoundOffset, bar.End) = (6, 4, 7);
        var after = new VoiceEdit(10);
        after.Set(3.5, 5.5, VoicePartKind.Cut);
        Assert.Empty(VoiceLayout.Replace([bar], Template(8), new VoiceEdit(10), after, kept, none, 20));
    }

    [Fact]
    public void Capture_NothingAfterTheCountdownIsEmptyAndSilent()
    {
        using var dir = new TempDir();
        var raw = Path.Combine(dir.Path, "roh.f32");
        var wav = Path.Combine(dir.Path, "a.wav");
        File.WriteAllBytes(raw, new byte[1000 * 2 * 4 + 3]); // letztes Stück nur halb geschrieben
        Assert.Equal(0, VoiceFile.FromCapture(raw, 2, Rate, 5000, wav));
        Assert.Empty(VoiceFile.Read(wav));
        Assert.Equal(0, VoiceFile.FromCapture(raw, 2, Rate, 0, wav));
        Assert.Equal(new float[1000], VoiceFile.Read(wav));
    }
}
