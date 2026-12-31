using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Media;

namespace ClipManager.Core.Tests;

/// <summary>Volle Qualität behält die einzelnen Tonspuren (Kev, 31.12.2026).</summary>
public class SeparateAudioTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    private static TrackEdit Track(int index, bool on = true, double volume = 1) => new(index, on, volume, Array.Empty<TimeRange>());

    /// <summary>Wie OBS: Spur 1 (Mix) aus, der Rest an.</summary>
    private static TrackEdit[] Obs(int count) => Enumerable.Range(0, count).Select(i => Track(i, i > 0)).ToArray();

    [Fact]
    public void Plan_NewMixFirstThenEveryTrackAtItsPlace()
    {
        var plan = SeparateAudio.Plan(Obs(5), [1, 2, 3, 4], hasSounds: false)!;

        Assert.True(plan.MixFirst);
        Assert.Equal([1, 2, 3, 4], plan.Stems.Select(s => s.Edit.Index));
        Assert.DoesNotContain(plan.Stems, s => s.Silent);
        Assert.Equal(5, plan.Count);
        Assert.Null(plan.EnabledAfterwards([1, 2, 3, 4]));
    }

    [Fact]
    public void Plan_SwitchedOffTrackStaysSilentButKeepsItsNumber()
    {
        TrackEdit[] tracks = [Track(0, false), Track(1), Track(2, false), Track(3, volume: 0), Track(4, false)];
        var plan = SeparateAudio.Plan(tracks, [1, 2, 3], hasSounds: false)!; // Spur 5 ist von Haus aus aus

        Assert.Equal([false, true, true, false], plan.Stems.Select(s => s.Silent));
        Assert.Null(plan.EnabledAfterwards([1, 2, 3]));
    }

    [Fact]
    public void Plan_FirstTrackOnIsKeptAsItIs()
    {
        TrackEdit[] tracks = [Track(0), Track(1, false), Track(2, false)];
        var plan = SeparateAudio.Plan(tracks, [1, 2], hasSounds: false)!;

        Assert.False(plan.MixFirst);
        Assert.Equal([0, 1, 2], plan.Stems.Select(s => s.Edit.Index));

        // Sonst wäre der neue Clip beim Öffnen stumm: von selbst sind nur Spur 2 und 3 an
        Assert.Equal([0], plan.EnabledAfterwards([1, 2])!);
    }

    [Fact]
    public void Plan_SoundsGetTheirOwnTrackAtTheEnd()
    {
        var plan = SeparateAudio.Plan(Obs(3), [1, 2], hasSounds: true)!;

        Assert.Equal(4, plan.Count);
        Assert.Null(plan.EnabledAfterwards([1, 2, 3]));
        Assert.Equal([1, 2, 3], plan.EnabledAfterwards([1, 2])!);
    }

    [Fact]
    public void Plan_NothingToSeparate()
    {
        Assert.Null(SeparateAudio.Plan([Track(0)], [0], hasSounds: true));
        Assert.Null(SeparateAudio.Plan([Track(0, false), Track(1, false)], [1], hasSounds: false));
    }

    [Fact]
    public void Finished_OwnFirstTrackIsOnlyForKeeping()
    {
        var keep = new FinishedExport("spuren", null, 100, true, "", SeparateAudio.Plan([Track(0), Track(1)], [1], false));
        var all = new FinishedExports(_ => true);
        all.Add(keep);

        // Andere Programme spielen nur Spur 1, da fehlte Spur 2
        Assert.Null(all.ForSize(null));
        Assert.Null(all.Best(1000));
        Assert.Same(keep, all.ForKeeping(separate: true));
        Assert.Null(all.ForKeeping(separate: false));

        var mixed = new FinishedExport("mix", null, 100, true, "", SeparateAudio.Plan(Obs(3), [1, 2], false));
        all.Add(mixed);
        Assert.Same(mixed, all.ForSize(null));
        Assert.Same(mixed, all.ForKeeping(separate: true));
    }

    [Fact]
    public void Reread_NoticesReplacedFile()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "clip.mp4");
        File.WriteAllBytes(path, new byte[10]);
        var old = new Library.ClipFile(path, dir.Path, 10, File.GetLastWriteTimeUtc(path));
        Assert.Equal(old, Library.ClipFile.Reread(old));

        File.WriteAllBytes(path, new byte[4]);
        Assert.Equal(4, Library.ClipFile.Reread(old).SizeBytes);
        File.Delete(path);
        Assert.Equal(old, Library.ClipFile.Reread(old));
    }

    [Theory]
    [InlineData(VideoEncoder.Nvidia, "-forced-idr")]
    [InlineData(VideoEncoder.Amd, "-forced_idr")]
    [InlineData(VideoEncoder.Cpu, "-forced-idr")]
    public void Build_ForcesRealKeyframes(VideoEncoder encoder, string option)
    {
        var args = ExportCommand.Build("in.mp4", "out.mp4", [new TimeRange(S(0), S(5))], [], Exporter.FullQualityPlan(1080, 60), encoder, 1080, 60).ToList();

        Assert.Equal("1", args[args.IndexOf(option) + 1]);
        Assert.Equal("expr:gte(t,n_forced*1)", args[args.IndexOf("-force_key_frames") + 1]);
    }

    /// <summary>Drei Spuren mit eigenen Tönen, geschnitten, mit Zeitlupe, Sound und Plugin-WAV: jede Spur enthält nur ihren Ton.</summary>
    [Fact]
    public async Task Export_KeepsTracksApart()
    {
        if (FfmpegLocator.Locate(null, Environment.GetEnvironmentVariable("CLIPMANAGER_FFMPEG_DIR") ?? "-", Environment.GetEnvironmentVariable("PATH")) is not { Ffprobe: not null } ffmpeg)
        {
            return;
        }

        using var dir = new TempDir();
        var runner = new ProcessRunner();
        async Task<string> Run(params string[] args)
        {
            var result = await runner.RunAsync(ffmpeg.Ffmpeg, ["-hide_banner", .. args], TimeSpan.FromSeconds(60));
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdErr;
        }

        string In(string name) => Path.Combine(dir.Path, name);
        await Run("-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=160x90:r=30:d=6",
            "-f", "lavfi", "-i", "sine=f=300:d=6", "-f", "lavfi", "-i", "sine=f=1000:d=6", "-f", "lavfi", "-i", "sine=f=3000:d=6",
            "-map", "0", "-map", "1", "-map", "2", "-map", "3", "-c:v", "libx264", "-c:a", "aac", "-y", In("in.mp4"));
        await Run("-loglevel", "error", "-f", "lavfi", "-i", "sine=f=6000:r=48000:d=2", "-y", In("sound.wav"));
        await Run("-loglevel", "error", "-f", "lavfi", "-i", "sine=f=9000:r=48000:d=5", "-y", In("plugin.wav"));

        TrackEdit[] tracks = [Track(0, false), Track(1), Track(2, false)];
        var plan = SeparateAudio.Plan(tracks, [1], hasSounds: true, i => $"Name {i}")!;
        plan = plan with { Stems = [plan.Stems[0], plan.Stems[1] with { Premixed = In("plugin.wav") }] };
        TimeRange[] ranges = [new(S(1), S(2.5)), new(S(3.5), S(5))];
        SpeedRange[] speeds = [new(new TimeRange(S(4), S(5)), 0.5, 0, 0, false)];
        SoundLayer[] sounds = [new(In("sound.wav"), 1.5, 3, 0, 1, 0, 0, false), new(In("sound.wav"), 4, 5, 0, 1, 0, 0, false, KeepSpeed: true)];
        var request = new ExportRequest(ffmpeg.Ffmpeg, In("in.mp4"), In("out.mp4"), ranges, tracks.Where(t => t.Enabled).ToList(),
            90, 30, VideoEncoder.Cpu, null, SourceWidth: 160, Speeds: speeds, Sounds: sounds, Separate: plan);
        var result = await new Exporter().RunAsync(request, null, CancellationToken.None);
        Assert.True(result.Success, result.Error);

        var info = (await new MediaInfoReader(runner).ReadAsync(ffmpeg.Ffprobe!, In("out.mp4")))!;
        Assert.Equal(["Name 0", "Name 1", "Name 2", "Eigene Sounds"], info.AudioTracks.Select(t => t.Title));
        Assert.Equal(4, info.Duration.TotalSeconds, 0.1);

        async Task<bool> Hears(int track, int frequency)
        {
            var log = await Run("-i", In("out.mp4"), "-map", $"0:a:{track}", "-af", $"bandpass=f={frequency}:w=100,bandpass=f={frequency}:w=100,volumedetect", "-f", "null", "-");
            var line = log.Split('\n').Last(l => l.Contains("max_volume:"));
            return double.Parse(line.Split("max_volume:")[1].Replace("dB", "").Trim(), System.Globalization.CultureInfo.InvariantCulture) > -40;
        }

        int[] tones = [300, 1000, 3000, 6000, 9000];
        bool[][] expected =
        [
            [false, true, false, true, false], // neuer Mix: Spur 2 und die Sounds
            [false, true, false, false, false],
            [false, false, false, false, true], // von Haus aus aus, bleibt drin (hier mit Plugin)
            [false, false, false, true, false],
        ];
        for (var track = 0; track < expected.Length; track++)
        {
            for (var i = 0; i < tones.Length; i++)
            {
                Assert.True(expected[track][i] == await Hears(track, tones[i]), $"Spur {track + 1}, {tones[i]} Hz");
            }
        }

        // Jede Sekunde ein Schlüsselbild, sonst kann der Windows-Player nicht einsteigen
        var packets = await runner.RunAsync(ffmpeg.Ffprobe!, ["-v", "error", "-select_streams", "v", "-show_entries", "packet=flags", "-of", "csv=p=0", In("out.mp4")], TimeSpan.FromSeconds(30));
        Assert.True(packets.StdOut.Split('\n').Count(l => l.StartsWith('K')) >= 4);
    }
}
