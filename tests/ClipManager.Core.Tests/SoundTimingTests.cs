using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Media;

namespace ClipManager.Core.Tests;

/// <summary>Sounds mit „Zeitlupe / Zeitraffer ignorieren“ (Kev, 26.12.2026).</summary>
public class SoundTimingTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    private static SpeedRange Speed(double start, double end, double speed, double ramp = 0) => new(new TimeRange(S(start), S(end)), speed, ramp, ramp);

    private static OverlayItem Sound(double start, double end, double length = 10, double offset = 0) => new()
    {
        Kind = OverlayKind.Sound,
        Start = start,
        End = end,
        SoundPath = "snd.wav",
        SoundLength = length,
        SoundOffset = offset,
        KeepSpeed = true,
    };

    [Fact]
    public void SlowMotion_SoundAdvancesInRealTime()
    {
        var item = Sound(1, 5, offset: 0.5);
        var timing = new SoundTiming(item, new[] { Speed(2, 4, 0.5) });
        Assert.Equal(6, timing.Total, 3); // 1 + 2/0,5 + 1
        Assert.Equal(3, timing.ElapsedAt(3), 3);
        Assert.Equal(3.5, timing.FileTimeAt(3)!.Value, 3);
        Assert.Null(timing.FileTimeAt(5));
    }

    [Fact]
    public void WithoutOptionOrSpeed_SameAsBefore()
    {
        var speeds = new[] { Speed(2, 4, 0.5) };
        var off = Sound(1, 5);
        off.KeepSpeed = false;
        Assert.False(SoundTiming.IsFree(off, speeds));
        Assert.Equal(2, new SoundTiming(off, speeds).ElapsedAt(3), 3);
        Assert.False(SoundTiming.IsFree(Sound(5, 6), speeds)); // Zeitlupe liegt woanders
        Assert.True(SoundTiming.IsFree(Sound(1, 5), speeds));
    }

    [Fact]
    public void Fades_CountInRealTime()
    {
        var item = Sound(0, 2);
        item.FadeOut = 2;
        var timing = new SoundTiming(item, new[] { Speed(0, 2, 0.5) });
        Assert.Equal(1, timing.GainAt(0.9), 3); // läuft 4 s, Ausblenden erst ab Sekunde 2
        Assert.Equal(0.5, timing.GainAt(1.5), 3);
    }

    [Theory]
    [InlineData(0.5, 3)] // 1 s normal, 2 s Sound brauchen in der Zeitlupe nur 1 s vom Clip
    [InlineData(2, 5)] // im Zeitraffer (2–4) ist in 2 s vom Clip nur 1 s Sound zu hören, danach normal
    public void MaxEnd_FollowsSpeed(double speed, double expected) =>
        Assert.Equal(expected, SoundTiming.MaxEnd(Sound(1, 2, length: 3), new[] { Speed(2, 4, speed) }, 20), 3);

    [Fact]
    public void LeftEdge_KeepsRestInPlace()
    {
        var speeds = new[] { Speed(2, 4, 0.5) };
        var item = Sound(3, 5, offset: 3);
        Assert.Equal(1, SoundTiming.MinStart(item, speeds), 3); // 2 s in der Zeitlupe, 1 s davor
        Assert.Equal(1, SoundTiming.OffsetFor(item, speeds, 2), 3);
        Assert.Equal(5, SoundTiming.OffsetFor(item, speeds, 4), 3);
        item.KeepSpeed = false;
        Assert.Equal(2, SoundTiming.OffsetFor(item, speeds, 2), 3);
        Assert.Equal(0, SoundTiming.MinStart(item, speeds), 3);
    }

    [Fact]
    public void Timeline_FullBarFollowsToggleAndSpeedChanges()
    {
        var tl = new EditTimeline(S(20));
        var plain = Sound(2, 5, length: 3);
        plain.KeepSpeed = false;
        var id = tl.AddOverlay(plain).Id;
        tl.SetSpeedRange(S(2), S(6), 0.5, 0, 0);
        Assert.Equal(5, tl.FindOverlay(id)!.End, 3); // ohne Haken bleibt alles
        tl.UpdateOverlay(id, o => o.KeepSpeed = true);
        Assert.Equal(3.5, tl.FindOverlay(id)!.End, 3);
        tl.ChangeSpeedAt(S(3), 2, 0, 0, false);
        Assert.Equal(7, tl.FindOverlay(id)!.End, 3); // 4 s im Zeitraffer = 2 s Sound, dann noch 1 s
        tl.RemoveSpeedAt(S(3));
        Assert.Equal(5, tl.FindOverlay(id)!.End, 3);
        tl.Undo();
        Assert.Equal(7, tl.FindOverlay(id)!.End, 3);
        tl.UpdateOverlay(id, o => o.KeepSpeed = false);
        Assert.Equal(5, tl.FindOverlay(id)!.End, 3);
    }

    [Fact]
    public void Timeline_ShortenedBarKeepsItsLength()
    {
        var tl = new EditTimeline(S(20));
        var item = Sound(2, 3, length: 8);
        item.KeepSpeed = false;
        var id = tl.AddOverlay(item).Id;
        tl.SetSpeedRange(S(2), S(3), 0.75, 0.3, 0.3);
        tl.UpdateOverlay(id, o => o.KeepSpeed = true);
        Assert.Equal(3, tl.FindOverlay(id)!.End, 3);
    }

    [Fact]
    public void Timeline_ShortenedBarGetsItsLengthBack()
    {
        var tl = new EditTimeline(S(20));
        var item = Sound(2, 6, length: 8);
        item.KeepSpeed = false;
        var id = tl.AddOverlay(item).Id;
        tl.SetSpeedRange(S(2), S(10), 0.1, 0, 0);
        tl.UpdateOverlay(id, o => o.KeepSpeed = true);
        Assert.Equal(2.8, tl.FindOverlay(id)!.End, 3);
        tl.UpdateOverlay(id, o => o.Volume = 0.5);
        tl.UpdateOverlay(id, o => o.KeepSpeed = false);
        Assert.Equal(6, tl.FindOverlay(id)!.End, 3);

        // Zeitlupe über den Balken hinweg und wieder weg geschoben
        tl.UpdateOverlay(id, o => o.KeepSpeed = true);
        tl.MoveSpeedRange(0, S(4), recordUndo: false);
        tl.MoveSpeedRange(0, S(12), recordUndo: false);
        Assert.Equal(6, tl.FindOverlay(id)!.End, 3);
        Assert.Null(tl.FindOverlay(id)!.WishLength);
    }

    [Fact]
    public void BarAtClipEnd_IsNotFull()
    {
        Assert.False(SoundTiming.IsFull(Sound(17, 20, length: 60), Array.Empty<SpeedRange>(), 20));
        Assert.True(SoundTiming.IsFull(Sound(17, 20, length: 3), Array.Empty<SpeedRange>(), 20));
    }

    [Fact]
    public void State_KeepsOption()
    {
        var tl = new EditTimeline(S(20));
        tl.AddOverlay(Sound(2, 3));
        var json = System.Text.Json.JsonSerializer.Serialize(tl.ToState());
        var back = new EditTimeline(S(20));
        back.Load(System.Text.Json.JsonSerializer.Deserialize<ClipEditState>(json)!);
        Assert.True(Assert.Single(back.Overlays).KeepSpeed);
    }

    [Fact]
    public void Export_WithPlugins_OnlyFreeSoundsAreAdded()
    {
        var plan = new ExportPlan(2000, 128, 720, 60, 1, false);
        var speeds = new[] { Speed(2, 4, 0.5) };
        var sounds = new[] { SoundLayer.From(Sound(1, 5)), SoundLayer.From(Sound(6, 7)) with { Path = "normal.wav" } };
        var args = ExportCommand.Build("in.mp4", "out.mp4", new[] { new TimeRange(S(0), S(10)) }, ExportPlanner.DefaultMix(2), plan, VideoEncoder.Cpu, 1080, 60,
            speeds: speeds, sounds: sounds, premixedAudio: "mix.wav").ToList();
        Assert.Contains("snd.wav", args);
        Assert.DoesNotContain("normal.wav", args);
        var filter = args[args.IndexOf("-filter_complex") + 1];
        Assert.Contains("[2:a:0]atrim=start=0:duration=6", filter);
        Assert.Contains("amix=inputs=2:duration=longest:normalize=0[a]", filter);
    }

    /// <summary>
    /// Die Vorschau lässt den Sound neben dem gestreckten Ton einfach normal weiterlaufen. Dafür muss die Stelle, die der
    /// Strecker meldet, zur Rechnung passen, auch mit weichen Übergängen.
    /// </summary>
    [Theory]
    [InlineData(0.1, 0)]
    [InlineData(0.1, 0.3)]
    [InlineData(0.25, 0)]
    [InlineData(0.75, 0.3)]
    [InlineData(3, 0.3)]
    [InlineData(4, 0)]
    public void Preview_StaysInStepWithTempoStream(double speed, double ramp)
    {
        // Mehrere Stellen unter einem Sound: Abweichungen dürfen sich nicht aufsummieren.
        var speeds = new[] { Speed(0.505, 1.11, speed, ramp), Speed(1.513, 2.12, speed, ramp), Speed(2.517, 3.13, speed, ramp) };
        var timing = new SoundTiming(Sound(0, 4, length: 60), speeds);
        var stream = new TempoStream((b, o, n) => { Array.Clear(b, o, n); return n; }, t => SpeedMap.SpeedAt(speeds, t), 48000, 2);
        stream.Reset(0);
        var buffer = new float[3264];
        long frames = 0;
        double worst = 0, jump = 0, last = 0;
        while (stream.NextSource < 3.9)
        {
            var drift = timing.ElapsedAt(stream.NextSource) - frames / 48000.0;
            worst = Math.Max(worst, Math.Abs(drift));
            jump = Math.Max(jump, Math.Abs(drift - last));
            last = drift;
            frames += stream.Read(buffer, 0, buffer.Length) / 2;
        }

        Assert.InRange(jump, 0, 0.05); // ab 0,1 s auf einmal würde die Vorschau neu ansetzen (Knacken)

        // Pro Stelle höchstens 80 ms: Übergänge rechnet der Export in 0,1-s-Stufen, die Vorschau stufenlos
        // (bei 0,1× macht allein das rund 60 ms pro Stelle aus).
        Assert.InRange(worst, 0, 0.08 * speeds.Length);
    }

    [Fact]
    public async Task RealFfmpeg_SoundKeepsSpeedInSlowMotionAndAcrossCut()
    {
        var ffmpeg = FfmpegLocator.Locate(null, Environment.GetEnvironmentVariable("CLIPMANAGER_FFMPEG_DIR") ?? "-", Environment.GetEnvironmentVariable("PATH"));
        if (ffmpeg == null)
        {
            return; // Kein ffmpeg auf diesem Rechner.
        }

        using var dir = new TempDir();
        var runner = new ProcessRunner();
        async Task Run(params string[] args)
        {
            var result = await runner.RunAsync(ffmpeg.Ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(args).ToList(), TimeSpan.FromSeconds(60));
            Assert.True(result.ExitCode == 0, result.StdErr);
        }

        var clip = Path.Combine(dir.Path, "clip.mp4");
        var wav = Path.Combine(dir.Path, "snd.wav");
        var output = Path.Combine(dir.Path, "out.mp4");
        var decoded = Path.Combine(dir.Path, "out.raw");
        await Run("-f", "lavfi", "-i", "testsrc2=s=160x90:r=30:d=6", "-c:v", "mpeg4", clip);

        // Sound: 1 s Ton, 1 s still, 1 s Ton
        await Run("-f", "lavfi", "-i", "sine=f=880:r=48000:d=3", "-af", "volume=0:enable='between(t,1,2)'", "-ac", "2", wav);

        // Zeitlupe 0,5× von 2 bis 4, Sound ab 2 (im Clip 1,5 s lang). 2,25–2,75 ist rausgeschnitten.
        var ranges = new[] { new TimeRange(S(0), S(2.25)), new TimeRange(S(2.75), S(6)) };
        var sounds = new[] { SoundLayer.From(Sound(2, 3.5, length: 3)) with { Path = wav } };
        var plan = new ExportPlan(300, 96, 90, 30, 1, false);
        await Run(ExportCommand.Build(clip, output, ranges, Array.Empty<TrackEdit>(), plan, VideoEncoder.Cpu, 90, 30, sourceWidth: 160,
            speeds: new[] { Speed(2, 4, 0.5) }, sounds: sounds).Skip(4).ToArray());
        await Run("-i", output, "-map", "0:a:0", "-ac", "1", "-ar", "8000", "-f", "s16le", decoded);

        var bytes = await File.ReadAllBytesAsync(decoded);
        double Level(double from, double to)
        {
            double sum = 0;
            var (a, b) = ((int)(from * 8000), (int)(to * 8000));
            for (var i = a; i < b; i++)
            {
                sum += Math.Abs((int)BitConverter.ToInt16(bytes, i * 2));
            }

            return sum / (b - a);
        }

        Assert.InRange(bytes.Length / 16000.0, 6.9, 7.2); // 2 + 0,5 + 2,5 + 2: Ton so lang wie das Bild
        Assert.True(Level(0.2, 1.9) < 20);
        Assert.True(Level(2.1, 2.45) > 500); // erster Ton, abgeschnitten nach 0,5 s
        Assert.True(Level(2.6, 2.9) < 20); // nach dem Schnitt bei Sekunde 1,5 des Sounds: still
        Assert.True(Level(3.1, 3.9) > 500); // zweiter Ton dauert genau 1 s, nicht 2
        Assert.True(Level(4.1, 6.8) < 20);
    }
}
