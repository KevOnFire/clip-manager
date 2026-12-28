using ClipManager.Core.Editing;
using ClipManager.Core.Media;

namespace ClipManager.Core.Tests;

public class TempoFramesTests
{
    private static SpeedRange Range(double start, double end, double speed) =>
        SpeedRange.Create(new TimeRange(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end)), speed);

    [Fact]
    public void Section_StartsEarlyAndEndsWithTheRange()
    {
        var speeds = new[] { Range(10, 13, 0.5) };
        Assert.Null(TempoFrames.Section(speeds, 7.9));
        Assert.Equal((10, 13, 0.5), TempoFrames.Section(speeds, 8));
        Assert.Equal((10, 13, 0.5), TempoFrames.Section(speeds, 12.9));
        Assert.Null(TempoFrames.Section(speeds, 13));
    }

    [Fact]
    public void Section_JoinsCloseRangesInAnyOrder()
    {
        var speeds = new[] { Range(30, 31, 0.5), Range(14, 16, 4), Range(10, 13, 0.5) };
        Assert.Equal((10, 16, 4), TempoFrames.Section(speeds, 11));
        Assert.Equal((14, 16, 4), TempoFrames.Section(speeds, 13.5));
        Assert.Null(TempoFrames.Section(speeds, 20));
    }

    [Theory]
    [InlineData(60.0, 0.5, 60)]
    [InlineData(120.0, 0.5, 60)]
    [InlineData(60.0, 4, 30)]
    [InlineData(null, 0.5, 30)]
    public void Fps_StaysBounded(double? source, double speed, double expected) =>
        Assert.Equal(expected, TempoFrames.FpsFor(source, speed));

    [Theory]
    [InlineData(2560, 1440, 3000, 1688, 0.5, 1920, 1080)]
    [InlineData(2560, 1440, 1000, 562.5, 0.5, 1000, 562)]
    [InlineData(1280, 720, 3000, 1688, 0.5, 1280, 720)]
    [InlineData(1920, 1080, 1920, 1080, 2, 1280, 720)]
    [InlineData(1080, 1920, 1080, 1920, 0.5, 1080, 1920)]
    [InlineData(3440, 1440, 3440, 1440, 0.5, 1920, 804)]
    public void Size_FitsDisplayAndStaysEven(double w, double h, double shownW, double shownH, double speed, int expectedW, int expectedH) =>
        Assert.Equal((expectedW, expectedH), TempoFrames.SizeFor(w, h, shownW, shownH, speed));

    /// <summary>Bilder kommen ab der Stelle, lückenlos und mit den richtigen Zeiten.</summary>
    [Fact]
    public async Task Read_StartsAtTheRequestedPicture()
    {
        if (FfmpegLocator.Locate(null, Environment.GetEnvironmentVariable("CLIPMANAGER_FFMPEG_DIR") ?? "-", Environment.GetEnvironmentVariable("PATH")) is not { } ffmpeg)
        {
            return;
        }

        var file = Path.Combine(Path.GetTempPath(), $"tempo-{Guid.NewGuid():N}.mp4");
        try
        {
            // Helligkeit steigt pro Bild um 2, dazu nur ein einziges Schlüsselbild.
            var made = await new ProcessRunner().RunAsync(
                ffmpeg.Ffmpeg,
                new[] { "-v", "error", "-y", "-f", "lavfi", "-i", "color=black:s=320x180:r=30:d=3,format=yuv420p,geq=lum=20+2*N:cb=128:cr=128", "-c:v", "libx264", "-g", "999", "-qp", "5", file },
                TimeSpan.FromSeconds(30));
            Assert.Equal(0, made.ExitCode);

            var times = new List<double>();
            var light = new List<int>();
            await foreach (var (time, pixels) in TempoFrames.ReadAsync(ffmpeg.Ffmpeg, file, 1, 30, 160, 90, null))
            {
                times.Add(time);
                light.Add(pixels[(45 * 160 + 80) * 4]);
            }

            Assert.Equal(60, times.Count);
            Assert.Equal(1, times[0], 3);
            Assert.Equal(1 + 59 / 30.0, times[^1], 3);

            // Bild 30 hat Helligkeit 80 → (80 − 16) · 255 / 219 ≈ 75, eins daneben wäre 2–3 anders
            Assert.InRange(light[0], 73, 76);
            Assert.All(light.Zip(light.Skip(1)), p => Assert.InRange(p.Second - p.First, 1, 4));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
