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

    [Theory]
    [InlineData(0, 1920, 1080, 60)]
    [InlineData(1, 1280, 720, 60)]
    [InlineData(2, 854, 480, 60)]
    [InlineData(3, 854, 480, 30)]
    public void Level_MakesItSmallerForSlowPcs(int level, int width, int height, double fps)
    {
        Assert.Equal((width, height), TempoFrames.SizeFor(2560, 1440, 2560, 1440, 0.5, level));
        Assert.Equal(fps, TempoFrames.FpsFor(60, 0.5, level));
    }

    /// <summary>Farben wie von FFmpeg selbst umgerechnet (Balken in BT.709).</summary>
    [Theory]
    [InlineData(16, 128, 128, 0, 0, 0)]
    [InlineData(235, 128, 128, 255, 255, 255)]
    [InlineData(126, 128, 128, 128, 128, 128)]
    [InlineData(63, 102, 240, 255, 0, 0)]
    [InlineData(173, 42, 26, 0, 255, 0)]
    [InlineData(32, 240, 118, 0, 0, 255)]
    public void Nv12_GivesTheRightColors(byte y, byte u, byte v, int r, int g, int b)
    {
        const int W = 6, H = 70;
        var source = new byte[Nv12.Size(W, H)];
        source.AsSpan(0, W * H).Fill(y);
        for (var i = W * H; i < source.Length; i += 2)
        {
            (source[i], source[i + 1]) = (u, v);
        }

        const int Stride = W * 4 + 8;
        var target = System.Runtime.InteropServices.Marshal.AllocHGlobal(Stride * H);
        try
        {
            Nv12.ToBgr32(source, W, H, target, Stride);
            var pixels = new byte[Stride * H];
            System.Runtime.InteropServices.Marshal.Copy(target, pixels, 0, pixels.Length);
            foreach (var (px, py) in new[] { (0, 0), (W - 1, 0), (0, H - 1), (W - 1, H - 1) })
            {
                var at = py * Stride + px * 4;
                Assert.InRange(pixels[at + 2], r - 3, r + 3);
                Assert.InRange(pixels[at + 1], g - 3, g + 3);
                Assert.InRange(pixels[at], b - 3, b + 3);
            }
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(target);
        }
    }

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
                light.Add(pixels[45 * 160 + 80]);
            }

            Assert.Equal(60, times.Count);
            Assert.Equal(1, times[0], 3);
            Assert.Equal(1 + 59 / 30.0, times[^1], 3);

            // Bild 30 hat Helligkeit 80, eins daneben wäre 2 anders
            Assert.InRange(light[0], 79, 81);
            Assert.All(light.Zip(light.Skip(1)), p => Assert.InRange(p.Second - p.First, 1, 4));

            // Im Vorrat liegen dieselben Bilder: 0,5 s Stelle + 1 s danach, das Video geht noch weiter
            using var store = new TempoStore(file, 1, 1.5, 30, 160, 90, 1 << 30);
            Assert.Null(store.At(1));
            await store.FillAsync(ffmpeg.Ffmpeg, _ => Task.FromResult<string?>(null));
            Assert.Equal((45, false), (store.Count, store.ReachesEnd));
            Assert.Equal(2.5, store.CoveredUntil, 3);
            Assert.Null(store.At(0.9));
            Assert.Null(store.At(2.5));
            foreach (var i in new[] { 0, 7, 44 })
            {
                Assert.Equal(light[i], store.At(1 + i / 30.0)![45 * 160 + 80]);
                Assert.Equal(light[i], store.At(1 + (i + 0.9) / 30.0)![45 * 160 + 80]);
            }

            // Zu wenig Speicher: nur der Anfang. Hinter dem letzten Bild: weniger, und das merkt er sich
            using var small = new TempoStore(file, 1, 1.5, 30, 160, 90, 10 * Nv12.Size(160, 90));
            await small.FillAsync(ffmpeg.Ffmpeg, _ => Task.FromResult<string?>(null));
            Assert.Equal((10, false), (small.Count, small.ReachesEnd));
            using var last = new TempoStore(file, 2, 2.8, 30, 160, 90, 1 << 30);
            await last.FillAsync(ffmpeg.Ffmpeg, _ => Task.FromResult<string?>(null));
            Assert.Equal((30, true), (last.Count, last.ReachesEnd));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
