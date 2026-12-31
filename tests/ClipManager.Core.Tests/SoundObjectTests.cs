using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Media;

namespace ClipManager.Core.Tests;

public class SoundObjectTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    private static OverlayItem Sound(double start, double end, double length = 10, double offset = 0) => new()
    {
        Kind = OverlayKind.Sound,
        Start = start,
        End = end,
        SoundPath = "snd.wav",
        SoundName = "Airhorn.mp3",
        SoundLength = length,
        SoundOffset = offset,
    };

    [Fact]
    public void Normalize_LimitsEndToSoundLength()
    {
        var item = Sound(2, 20, length: 3, offset: 1);
        item.Normalize(30);
        Assert.Equal(4, item.End, 3); // 2 + (3 − 1)
    }

    [Fact]
    public void Normalize_LoopMayBeLonger()
    {
        var item = Sound(2, 20, length: 3);
        item.Loop = true;
        item.Normalize(30);
        Assert.Equal(20, item.End, 3);
        Assert.Equal(0.5, item.SoundTimeAt(5.5)!.Value, 3); // 3.5 s in → zweite Runde bei 0,5
    }

    [Fact]
    public void Normalize_ClampsVolumeAndFades()
    {
        var item = Sound(0, 2);
        item.Volume = 5;
        item.FadeIn = 9;
        item.Normalize(10);
        Assert.Equal(OverlayItem.MaxSoundVolume, item.Volume);
        Assert.Equal(OverlayItem.MaxSoundFade, item.FadeIn);
        Assert.False(item.IsVisual);
        Assert.Equal("Airhorn.mp3", item.Label);
    }

    [Fact]
    public void Gain_FadesLinearAndScalesWhenTooLong()
    {
        var item = Sound(1, 3);
        item.FadeIn = 2;
        item.FadeOut = 2;
        item.Volume = 0.5;
        var (fadeIn, fadeOut) = item.SoundFades;
        Assert.Equal(1, fadeIn, 3);
        Assert.Equal(1, fadeOut, 3);
        Assert.Equal(0.25, item.SoundGainAt(1.5), 3);
        Assert.Equal(0.5, item.SoundGainAt(2), 3);
        Assert.Equal(0, item.SoundGainAt(3.5));
        Assert.Null(item.SoundTimeAt(0.5));
    }

    [Fact]
    public void SoundFilter_PlacesSoundAfterOffset()
    {
        var layer = new SoundLayer("a.wav", 5, 7, 1.5, 0.8, 0.2, 0.5, false);
        var filter = ExportCommand.SoundFilter(layer, S(2));
        Assert.Equal(
            "atrim=start=1.5:duration=2,asetpts=PTS-STARTPTS,aformat=sample_rates=48000:channel_layouts=stereo,"
            + "afade=t=in:st=0:d=0.2,afade=t=out:st=1.5:d=0.5,volume=0.8,adelay=delays=3000:all=1,asetpts=N/SR/TB,apad",
            filter);
    }

    [Fact]
    public void SoundFilter_CutsPartBeforeFirstRange()
    {
        var filter = ExportCommand.SoundFilter(new SoundLayer("a.wav", 1, 6, 0, 1, 0, 0, false), S(3));
        Assert.Contains("atrim=start=2,asetpts=PTS-STARTPTS,apad", filter);
        Assert.DoesNotContain("adelay", filter);
    }

    [Fact]
    public void Filter_MixesSoundLikeATrack()
    {
        var plan = new ExportPlan(2000, 128, 720, 30, 1, false);
        var ranges = new[] { new TimeRange(S(2), S(4)), new TimeRange(S(6), S(7.5)) };
        var sounds = new[] { new SoundLayer("a.wav", 3, 5, 0, 1, 0, 0, false) };
        var filter = ExportCommand.BuildFilter(ranges, S(2), ExportPlanner.DefaultMix(1), plan, 1080, 60, sounds: sounds);
        Assert.Contains("[1:a:0]atrim=start=0:duration=2", filter);
        Assert.Contains("[px0]asplit=2[sx0_0][sx0_1];", filter);
        Assert.Contains("[ax0_0][ax0_1]concat=n=2:v=0:a=1[tx0];", filter);
        Assert.Contains("[t0][tx0]amix=inputs=2:duration=longest:normalize=0[a]", filter);
    }

    [Fact]
    public void Command_AddsSoundInputsAfterLayersAndMapsAudio()
    {
        var plan = new ExportPlan(2000, 128, 720, 60, 1, false);
        var sounds = new[]
        {
            new SoundLayer("loop.wav", 0, 4, 0, 1, 0, 0, true),
            new SoundLayer("weg.wav", 50, 60, 0, 1, 0, 0, false), // liegt hinter dem Ende
        };
        var args = ExportCommand.Build("in.mp4", "out.mp4", new[] { new TimeRange(S(0), S(10)) }, Array.Empty<TrackEdit>(), plan, VideoEncoder.Cpu, 1080, 60, sounds: sounds).ToList();
        var loop = args.IndexOf("-stream_loop");
        Assert.True(loop > 0);
        Assert.Equal("loop.wav", args[loop + 3]);
        Assert.DoesNotContain("weg.wav", args);
        Assert.Contains("[a]", args);
        Assert.Contains("[tx0]anull[a]", args[args.IndexOf("-filter_complex") + 1]);
    }

    [Fact]
    public void Command_WithPremixedAudio_SoundsAreAlreadyInTheMix()
    {
        var plan = new ExportPlan(2000, 128, 720, 60, 1, false);
        var sounds = new[] { new SoundLayer("snd.wav", 0, 4, 0, 1, 0, 0, false) };
        var args = ExportCommand.Build("in.mp4", "out.mp4", new[] { new TimeRange(S(0), S(10)) }, ExportPlanner.DefaultMix(2), plan, VideoEncoder.Cpu, 1080, 60, sounds: sounds, premixedAudio: "mix.wav").ToList();
        Assert.DoesNotContain("snd.wav", args);
        var filter = args[args.IndexOf("-filter_complex") + 1];
        Assert.Contains("[1:a:0]atrim", filter);
        Assert.DoesNotContain("sp0", filter);
    }

    [Fact]
    public void ClipDucking_AddsDuckToEveryTrack()
    {
        var item = Sound(2, 5);
        item.DuckClip = true;
        var tracks = OverlaySounds.WithClipDucking(ExportPlanner.DefaultMix(3), new[] { item, Sound(6, 7) });
        Assert.All(tracks, t => Assert.Single(t.Ducked));
        Assert.Equal(OverlayItem.ClipDuckDb, tracks[0].Ducked[0].Db);
        var plain = ExportPlanner.DefaultMix(1);
        Assert.Same(plain, OverlaySounds.WithClipDucking(plain, new[] { Sound(1, 2) }));
    }

    [Fact]
    public void StateRoundTrip_KeepsSoundFields()
    {
        var tl = new EditTimeline(S(10));
        var item = Sound(1, 3, length: 5, offset: 0.5);
        item.Volume = 1.5;
        item.FadeOut = 0.4;
        item.Loop = true;
        item.DuckClip = true;
        tl.AddOverlay(item);
        var json = System.Text.Json.JsonSerializer.Serialize(tl.ToState());
        var back = new EditTimeline(S(10));
        back.Load(System.Text.Json.JsonSerializer.Deserialize<ClipEditState>(json)!);
        var s = Assert.Single(back.Overlays);
        Assert.Equal(OverlayKind.Sound, s.Kind);
        Assert.Equal(1.5, s.Volume);
        Assert.Equal(0.5, s.SoundOffset);
        Assert.True(s.Loop && s.DuckClip);
        Assert.Equal("snd.wav", s.SoundPath);
    }

    [Fact]
    public async Task RealFfmpeg_ImportAndExportWithSound()
    {
        var ffmpeg = FfmpegLocator.Locate(null, Environment.GetEnvironmentVariable("CLIPMANAGER_FFMPEG_DIR") ?? "-", Environment.GetEnvironmentVariable("PATH"));
        if (ffmpeg == null)
        {
            return; // Kein ffmpeg auf diesem Rechner.
        }

        using var dir = new TempDir();
        var runner = new ProcessRunner();
        var clip = Path.Combine(dir.Path, "clip.mp4");
        var song = Path.Combine(dir.Path, "song.mp4");
        var make = await runner.RunAsync(ffmpeg.Ffmpeg, new[]
        {
            "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=6",
            "-f", "lavfi", "-i", "sine=f=440:d=6", "-c:v", "mpeg4", "-c:a", "aac", "-y", clip,
        }, TimeSpan.FromSeconds(60));
        Assert.True(make.ExitCode == 0, make.StdErr);
        make = await runner.RunAsync(ffmpeg.Ffmpeg, new[]
        {
            "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=160x90:r=10:d=2",
            "-f", "lavfi", "-i", "sine=f=880:d=2", "-c:v", "mpeg4", "-c:a", "aac", "-y", song,
        }, TimeSpan.FromSeconds(60));
        Assert.True(make.ExitCode == 0, make.StdErr);

        // Ton aus einem Video wird zur WAV-Kopie
        var (wav, seconds) = await OverlaySounds.ImportAsync(runner, ffmpeg.Ffmpeg, song, Path.Combine(dir.Path, "sounds"));
        Assert.True(File.Exists(wav));
        Assert.InRange(seconds, 1.9, 2.2);
        var again = await OverlaySounds.ImportAsync(runner, ffmpeg.Ffmpeg, song, Path.Combine(dir.Path, "sounds"));
        Assert.Equal(wav, again.Path);

        // Video ohne Ton → verständlicher Fehler
        var silent = Path.Combine(dir.Path, "stumm.mp4");
        make = await runner.RunAsync(ffmpeg.Ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=160x90:r=10:d=1", "-c:v", "mpeg4", "-y", silent }, TimeSpan.FromSeconds(60));
        Assert.True(make.ExitCode == 0, make.StdErr);
        await Assert.ThrowsAsync<InvalidDataException>(() => OverlaySounds.ImportAsync(runner, ffmpeg.Ffmpeg, silent, Path.Combine(dir.Path, "sounds")));

        // Export: zwei Bereiche, Zeitlupe, ein Sound (wiederholt) und ein Sound vor dem ersten Bereich
        var output = Path.Combine(dir.Path, "out.mp4");
        var plan = new ExportPlan(500, 96, 180, 30, 1, false);
        var ranges = new[] { new TimeRange(S(1), S(3)), new TimeRange(S(4), S(6)) };
        var speeds = new[] { new SpeedRange(new TimeRange(S(4), S(5)), 0.5, 0, 0, false) };
        var sounds = new[]
        {
            new SoundLayer(wav, 2, 5.5, 0.5, 1.2, 0.2, 0.3, true),
            new SoundLayer(wav, 0, 1.5, 0, 1, 0, 0, false),
        };
        var args = ExportCommand.Build(clip, output, ranges, ExportPlanner.DefaultMix(1), plan, VideoEncoder.Cpu, 180, 30, speeds: speeds, sounds: sounds, sourceWidth: 320);
        var run = await runner.RunAsync(ffmpeg.Ffmpeg, args, TimeSpan.FromMinutes(2));
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.True(new FileInfo(output).Length > 1000);
        if (ffmpeg.Ffprobe != null)
        {
            var info = await new MediaInfoReader(runner).ReadAsync(ffmpeg.Ffprobe, output);
            Assert.NotNull(info);
            Assert.Single(info!.AudioTracks);
            Assert.InRange(info.Duration.TotalSeconds, 4.7, 5.4); // 2 + 1×2 + 1
        }
    }
}
