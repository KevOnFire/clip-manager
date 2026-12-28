using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Media;

namespace ClipManager.Core.Tests;

/// <summary>Discord-Sound aus einer Stelle einer Tonspur: Grenzen, Dateiname, Lautstärke und der echte Weg mit FFmpeg.</summary>
public class DiscordSoundTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static TimeRange R(double from, double to) => new(S(from), S(to));

    [Theory]
    [InlineData("Valorant", "Valorant")]
    [InlineData("  Was?! <laut>  ", "Was ! laut")]
    [InlineData("", "Clippy")]
    [InlineData("...", "Clippy")]
    [InlineData(null, "Clippy")]
    [InlineData("con", "_con")]
    [InlineData("COM1.x", "_COM1.x")]
    public void FileName_IsAlwaysAllowed(string? name, string expected) => Assert.Equal(expected, DiscordSound.FileName(name));

    [Fact]
    public void FileName_LongName_IsCutWithoutHalfEmoji()
    {
        var name = DiscordSound.FileName(new string('a', 31) + "😀");
        Assert.Equal(new string('a', 31), name);
        Assert.Equal(32, DiscordSound.FileName(new string('b', 80)).Length);
    }

    [Fact]
    public void Selection_NeverLongerThanDiscordAllows()
    {
        var kept = new[] { R(0, 20) };
        var fit = ClipSelection.Fit(R(3.123, 14), S(0), S(20), kept, null, DiscordSound.Limits);
        Assert.Equal(3.12, fit.Start.TotalSeconds, 3);
        Assert.Equal(5, fit.Duration.TotalSeconds, 3);
        Assert.Equal(5, ClipSelection.MoveEnd(R(2, 4), S(15), S(20), kept, null, DiscordSound.Limits).Duration.TotalSeconds, 3);
        Assert.Equal(5, ClipSelection.MoveStart(R(9, 10), S(0), S(0), kept, null, DiscordSound.Limits).Duration.TotalSeconds, 3);
        Assert.Equal(0.3, ClipSelection.MoveEnd(R(2, 4), S(1), S(20), kept, null, DiscordSound.Limits).Duration.TotalSeconds, 3);
    }

    [Fact]
    public void Selection_SlowMotionAndCutsCount()
    {
        // Halbes Tempo: 2,5 s im Clip sind schon 5 s Sound.
        var slow = new[] { new SpeedRange(R(0, 20), 0.5, 0, 0, false) };
        var fit = ClipSelection.Fit(R(4, 9), S(0), S(20), new[] { R(0, 20) }, slow, DiscordSound.Limits);
        Assert.Equal(2.5, fit.Duration.TotalSeconds, 2);

        // Rausgeschnittenes zählt nicht: 3 s Lücke, also 8 s im Clip.
        var cut = ClipSelection.Fit(R(0, 20), S(0), S(20), new[] { R(0, 2), R(5, 20) }, null, DiscordSound.Limits);
        Assert.Equal(8, cut.Duration.TotalSeconds, 2);
    }

    [Fact]
    public void Solo_OnlyChosenTrackEvenIfSwitchedOff()
    {
        var timeline = new EditTimeline(S(10));
        timeline.InitTracks(3, new[] { 1, 2 }); // Spur 1 (Mix) ist im Editor aus
        timeline.MuteTrackRange(0, S(2), S(3));
        timeline.RemoveRange(S(5), S(6));
        timeline.SetTrackVolume(2, 0);

        var solo = timeline.Solo(0);
        Assert.Equal(0, Assert.Single(solo.AudibleTracks).Index);
        Assert.Single(solo.Tracks[0].Muted);
        Assert.Equal(timeline.KeptRanges, solo.KeptRanges);
        Assert.Equal(1, Assert.Single(timeline.Solo(2).AudibleTracks).Volume);

        // Das Original bleibt, wie es ist.
        Assert.False(timeline.Tracks[0].Enabled);
        Assert.Equal(0, timeline.Tracks[2].Volume);
    }

    [Theory]
    [InlineData("{ \"input_i\" : \"-23.40\", \"input_tp\" : \"-3.1\" }", -23.4)]
    [InlineData("[Parsed_loudnorm_1 @ 0x1]\n{\n\"input_i\" : \"-inf\"\n}\n", null)]
    [InlineData("nichts", null)]
    [InlineData("{kaputt}", null)]
    public void ParseLoudness_ReadsFfmpegOutput(string text, double? expected) => Assert.Equal(expected, DiscordSoundExporter.ParseLoudness(text));

    [Fact]
    public void Gain_QuietIsRaisedButNotEndlessly()
    {
        Assert.Equal(4, DiscordSoundExporter.Gain(-20), 3);
        Assert.Equal(-6, DiscordSoundExporter.Gain(-10), 3);
        Assert.Equal(DiscordSoundExporter.MaxGain, DiscordSoundExporter.Gain(-55), 3);
    }

    // ---------- Mit echtem FFmpeg ----------

    private static FfmpegPaths? Find() =>
        FfmpegLocator.Locate(null, Environment.GetEnvironmentVariable("CLIPMANAGER_FFMPEG_DIR") ?? "-", Environment.GetEnvironmentVariable("PATH"));

    /// <summary>Clip mit drei Spuren: leiser Ton 440 Hz, lauter Ton 880 Hz, Stille.</summary>
    private static async Task<string> MakeClipAsync(FfmpegPaths ffmpeg, string folder)
    {
        var video = Path.Combine(folder, "clip.mp4");
        var make = await new ProcessRunner().RunAsync(
            ffmpeg.Ffmpeg,
            new[]
            {
                "-hide_banner", "-loglevel", "error",
                "-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=12",
                "-f", "lavfi", "-i", "aevalsrc=0.02*sin(440*2*PI*t):s=48000:d=12",
                "-f", "lavfi", "-i", "aevalsrc=0.9*sin(880*2*PI*t):s=48000:d=12",
                "-f", "lavfi", "-i", "anullsrc=r=48000:d=12",
                "-map", "0", "-map", "1", "-map", "2", "-map", "3", "-shortest",
                "-c:v", "mpeg4", "-c:a", "aac", "-y", video,
            },
            TimeSpan.FromSeconds(60));
        Assert.True(make.ExitCode == 0, make.StdErr);
        return video;
    }

    private static TrackEdit Track(int index) => new(index, true, 1, Array.Empty<TimeRange>());

    private static async Task<(double Seconds, double Loudness)> MeasureAsync(FfmpegPaths ffmpeg, string file)
    {
        var info = await new MediaInfoReader(new ProcessRunner()).ReadAsync(ffmpeg.Ffprobe!, file);
        var measured = await new ProcessRunner().RunAsync(ffmpeg.Ffmpeg, DiscordSoundExporter.MeasureArgs(file), TimeSpan.FromSeconds(60));
        return (info!.Duration.TotalSeconds, DiscordSoundExporter.ParseLoudness(measured.StdErr) ?? double.NaN);
    }

    [Fact]
    public async Task Export_QuietAndLoudTrackEndUpEquallyLoudAndFitDiscord()
    {
        if (Find() is not { Ffprobe: not null } ffmpeg)
        {
            return;
        }

        using var dir = new TempDir();
        var clip = await MakeClipAsync(ffmpeg, dir.Path);
        foreach (var track in new[] { 0, 1 })
        {
            var output = Path.Combine(dir.Path, $"ton{track}.mp3");
            var result = await new DiscordSoundExporter().RunAsync(
                new DiscordSoundRequest(ffmpeg.Ffmpeg, clip, output, new[] { R(3, 8) }, Track(track)), CancellationToken.None);
            Assert.True(result.Success, result.Error);
            Assert.InRange(result.Bytes, 1000, DiscordSound.MaxBytes);
            var (seconds, loudness) = await MeasureAsync(ffmpeg, output);
            Assert.InRange(seconds, 4.95, 5.2);
            Assert.InRange(loudness, DiscordSoundExporter.TargetLoudness - 1.5, DiscordSoundExporter.TargetLoudness + 1.5);
        }

        Assert.Empty(Directory.GetFiles(dir.Path, "*.part.*"));
    }

    [Fact]
    public async Task Export_VeryShortCutAndSlowMotion_HaveTheRightLength()
    {
        if (Find() is not { Ffprobe: not null } ffmpeg)
        {
            return;
        }

        using var dir = new TempDir();
        var clip = await MakeClipAsync(ffmpeg, dir.Path);
        var output = Path.Combine(dir.Path, "ton.mp3");

        async Task<double> LengthOf(IReadOnlyList<TimeRange> ranges, IReadOnlyList<SpeedRange>? speeds = null)
        {
            var result = await new DiscordSoundExporter().RunAsync(
                new DiscordSoundRequest(ffmpeg.Ffmpeg, clip, output, ranges, Track(1), speeds), CancellationToken.None);
            Assert.True(result.Success, result.Error);
            return (await MeasureAsync(ffmpeg, output)).Seconds;
        }

        Assert.InRange(await LengthOf(new[] { R(1, 1.3) }), 0.28, 0.4);
        Assert.InRange(await LengthOf(new[] { R(1, 2), R(4, 5.5) }), 2.45, 2.6);
        Assert.InRange(await LengthOf(new[] { R(2, 4) }, new[] { new SpeedRange(R(2, 4), 0.5, 0, 0, false) }), 3.95, 4.1);
    }

    [Fact]
    public async Task Export_SilentOrMutedPart_SaysSo()
    {
        if (Find() is not { } ffmpeg)
        {
            return;
        }

        using var dir = new TempDir();
        var clip = await MakeClipAsync(ffmpeg, dir.Path);
        var output = Path.Combine(dir.Path, "ton.mp3");
        foreach (var track in new[] { Track(2), Track(1) with { Muted = new[] { R(0, 12) } } })
        {
            var result = await new DiscordSoundExporter().RunAsync(
                new DiscordSoundRequest(ffmpeg.Ffmpeg, clip, output, new[] { R(3, 5) }, track), CancellationToken.None);
            Assert.True(result.Silent);
            Assert.False(File.Exists(output));
        }
    }

    [Fact]
    public async Task Export_WithPlugins_TakesTheFinishedSound()
    {
        if (Find() is not { Ffprobe: not null } ffmpeg)
        {
            return;
        }

        // Fertiger Ton beginnt schon an der Stelle (hier 6 s im Clip) und ist genau so lang wie sie.
        using var dir = new TempDir();
        var mix = Path.Combine(dir.Path, "mix.wav");
        var make = await new ProcessRunner().RunAsync(
            ffmpeg.Ffmpeg, new[] { "-loglevel", "error", "-f", "lavfi", "-i", "sine=f=500:d=3", "-y", mix }, TimeSpan.FromSeconds(30));
        Assert.True(make.ExitCode == 0, make.StdErr);
        var output = Path.Combine(dir.Path, "ton.mp3");
        var result = await new DiscordSoundExporter().RunAsync(
            new DiscordSoundRequest(ffmpeg.Ffmpeg, mix, output, new[] { R(6, 9) }, Track(4), null, Premixed: true), CancellationToken.None);
        Assert.True(result.Success, result.Error);
        Assert.InRange((await MeasureAsync(ffmpeg, output)).Seconds, 2.95, 3.1);
    }
}
