using ClipManager.Core.Editing;
using ClipManager.Core.Media;

namespace ClipManager.Core.Tests;

/// <summary>Hover-Vorschau in der Bibliothek: nur Bilder, nur der behaltene Teil, wieder von vorne.</summary>
public class HoverFramesTests
{
    private static TimeRange Range(double from, double to) => new(TimeSpan.FromSeconds(from), TimeSpan.FromSeconds(to));

    [Theory]
    [InlineData(null, 30)]
    [InlineData(0.0, 30)]
    [InlineData(24.0, 24)]
    [InlineData(144.0, 60)]
    public void Fps_FollowsTheClip_UpTo60(double? source, double expected) => Assert.Equal(expected, HoverFrames.FpsFor(source));

    /// <summary>1 s rot, 1 s grün, 1 s blau; behalten sind Rot und Blau. MKV mit zwei Tonspuren wie aus OBS.</summary>
    [Fact]
    public async Task CutMkv_ShowsKeptPartsOnly_AndStartsOver()
    {
        if (FfmpegLocator.Locate(null, Environment.GetEnvironmentVariable("CLIPMANAGER_FFMPEG_DIR") ?? "-", Environment.GetEnvironmentVariable("PATH")) is not { } ffmpeg)
        {
            return;
        }

        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "Clip.mkv");
        var made = await new ProcessRunner().RunAsync(
            ffmpeg.Ffmpeg,
            new[]
            {
                "-v", "error",
                "-f", "lavfi", "-i", "color=red:s=640x360:r=30:d=1", "-f", "lavfi", "-i", "color=lime:s=640x360:r=30:d=1",
                "-f", "lavfi", "-i", "color=blue:s=640x360:r=30:d=1", "-f", "lavfi", "-i", "sine=d=3",
                "-filter_complex", "[0][1][2]concat=n=3[v]", "-map", "[v]", "-map", "3:a", "-map", "3:a",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", file,
            },
            TimeSpan.FromSeconds(60));
        Assert.True(made.ExitCode == 0, made.StdErr);

        var seen = new List<(double Due, double At, char Color)>();
        await foreach (var frame in HoverFrames.ReadAsync(ffmpeg.Ffmpeg, file, new[] { Range(0, 1), Range(2, 3) }, 30, null))
        {
            Assert.Equal(HoverFrames.FrameBytes, frame.Pixels.Length);
            var at = HoverFrames.FrameBytes / 2 + HoverFrames.Stride / 2;
            var (b, g, r) = (frame.Pixels[at], frame.Pixels[at + 1], frame.Pixels[at + 2]);
            seen.Add((frame.Due, frame.Position.TotalSeconds, r > 200 ? 'r' : g > 200 ? 'g' : b > 200 ? 'b' : '?'));
            if (seen.Count == 75)
            {
                break;
            }
        }

        Assert.Equal(new string('r', 30) + new string('b', 30) + new string('r', 15), string.Concat(seen.Select(s => s.Color)));
        Assert.All(seen.Select((s, i) => (s.Due, i)), x => Assert.Equal(x.i / 30.0, x.Due, 6));
        Assert.Equal(2, seen[30].At, 3);
        Assert.Equal(0, seen[60].At, 3);
    }

    [Fact]
    public async Task BrokenFile_EndsInsteadOfLoopingForever()
    {
        if (FfmpegLocator.Locate(null, Environment.GetEnvironmentVariable("CLIPMANAGER_FFMPEG_DIR") ?? "-", Environment.GetEnvironmentVariable("PATH")) is not { } ffmpeg)
        {
            return;
        }

        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "Kaputt.mkv");
        await File.WriteAllTextAsync(file, "kein Video");
        await foreach (var _ in HoverFrames.ReadAsync(ffmpeg.Ffmpeg, file, Array.Empty<TimeRange>(), 30, null))
        {
            Assert.Fail("Hier dürfte kein Bild kommen.");
        }
    }
}
