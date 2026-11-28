using ClipManager.Core.Library;

namespace ClipManager.Core.Tests;

public class PageOfTests
{
    [Fact]
    public void PageOf_FindsPageOfClip_IgnoringCase()
    {
        var clips = Enumerable.Range(0, 95)
            .Select(i => new ClipFile($@"C:\Clips\clip{i}.mp4", @"C:\Clips", 1, DateTime.UtcNow))
            .ToList();
        Assert.Equal(0, LibraryQuery.PageOf(clips, @"C:\Clips\clip0.mp4", 40));
        Assert.Equal(1, LibraryQuery.PageOf(clips, @"c:\clips\CLIP40.mp4", 40));
        Assert.Equal(2, LibraryQuery.PageOf(clips, @"C:\Clips\clip89.mp4", 40));
        Assert.Null(LibraryQuery.PageOf(clips, @"C:\Clips\weg.mp4", 40));
    }
}

public class SpreadColumnsTests
{
    [Theory]
    [InlineData(1560, 5, 316)]   // genau 5 Kacheln (5 × 312): Abstand wie bisher (+4 px, weil rechts kein Rand mehr bleibt)
    [InlineData(1800, 5, 376)]   // breiter: Abstände wachsen, statt rechts eine Lücke zu lassen
    [InlineData(1872, 6, 315.2)] // jetzt passt die 6. Kachel
    [InlineData(300, 1, 312)]    // nur eine Spalte
    public void SpreadColumns_FillsWidth(double width, int columns, double step)
    {
        var (c, s) = ClipManager.Core.Library.LibraryQuery.SpreadColumns(width, 312, 296);
        Assert.Equal(columns, c);
        Assert.Equal(step, s, 3);
        if (c > 1)
        {
            Assert.Equal(width, (c - 1) * s + 296, 3);
        }
    }
}
