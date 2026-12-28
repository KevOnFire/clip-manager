using ClipManager.Core.Export;

namespace ClipManager.Core.Tests;

public class FinishedExportsTests
{
    private const long Mb = 1024 * 1024;

    private static FinishedExport Clip(string path, double? limit, double mb, bool fits = true) => new(path, limit, (long)(mb * Mb), fits, "1080p");

    private static FinishedExports With(params FinishedExport[] clips)
    {
        var all = new FinishedExports(path => path != "weg");
        foreach (var clip in clips)
        {
            all.Add(clip);
        }

        return all;
    }

    [Fact]
    public void ForSize_TakesOnlyTheSameSize()
    {
        var all = With(Clip("klein", 20, 18.5), Clip("mittel", 50, 47));

        Assert.Equal("klein", all.ForSize(20)?.Path);
        Assert.Equal("mittel", all.ForSize(50)?.Path);
        Assert.Null(all.ForSize(500));
        Assert.Null(all.ForSize(null)); // eine kleine Fassung ist nie die volle Qualität
    }

    [Fact]
    public void ForSize_FullQualityIsEnoughWhenSmallEnough()
    {
        var all = With(Clip("voll", null, 45));

        Assert.Equal("voll", all.ForSize(null)?.Path);
        Assert.Equal("voll", all.ForSize(50)?.Path);
        Assert.Null(all.ForSize(20));
    }

    [Fact]
    public void ForSize_KeepsClipThatGotTooBig()
    {
        // Nochmal rechnen brächte dasselbe Ergebnis, rausziehen kann man ihn trotzdem.
        Assert.False(With(Clip("lang", 20, 22, fits: false)).ForSize(20)!.Fits);
    }

    [Fact]
    public void Best_TakesLargestThatFits()
    {
        var all = With(Clip("voll", null, 137), Clip("klein", 20, 18.5), Clip("mittel", 50, 47));

        Assert.Equal("voll", all.Best(1024 * Mb)?.Path);
        Assert.Equal("mittel", all.Best(100 * Mb)?.Path);
        Assert.Equal("klein", all.Best(20 * Mb)?.Path);
        Assert.Null(all.Best(10 * Mb));
    }

    [Fact]
    public void DeletedFilesAreIgnored()
    {
        var all = With(Clip("klein", 20, 18), Clip("weg", 20, 19), Clip("weg", null, 30));

        Assert.Equal("klein", all.ForSize(20)?.Path);
        Assert.Null(all.ForSize(null));
        Assert.Equal("klein", all.Best(50 * Mb)?.Path);
    }
}
