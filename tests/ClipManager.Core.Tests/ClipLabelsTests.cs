using ClipManager.Core.Library;

namespace ClipManager.Core.Tests;

public class ClipLabelsTests
{
    [Fact]
    public void Kachelzeile_IstKurz_UndHatImmerDieGroesse()
    {
        var now = new DateTime(2026, 12, 10, 11, 0, 0);
        var clip = new DateTime(2026, 12, 10, 1, 12, 0);
        var line = ClipLabels.TileLine(clip, now, ClipLabels.Format(1080, 59.94), 187L * 1024 * 1024);
        Assert.Equal("10.12. 01:12 · 1080p60 · 187 MB", line);
        // Passt mit ~5,5 px pro Zeichen auf den Glasstreifen (gut 200 px)
        Assert.True(line.Length <= 36);

        Assert.Equal("03.01.25 09:05 · 1,2 GB", ClipLabels.TileLine(new DateTime(2025, 1, 3, 9, 5, 0), now, null, 1288490189L));
    }

    [Fact]
    public void Format_OhneInfos()
    {
        Assert.Null(ClipLabels.Format(0, 60));
        Assert.Equal("1440p", ClipLabels.Format(1440, double.NaN));
    }
}
