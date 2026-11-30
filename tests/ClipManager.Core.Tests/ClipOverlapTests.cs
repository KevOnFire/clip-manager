using ClipManager.Core.Library;

namespace ClipManager.Core.Tests;

public class ClipOverlapTests
{
    private static ClipFile Clip(string name) => new($@"F:\OBS Clips\{name}.mp4", @"F:\OBS Clips", 1, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    [Fact]
    public void SpeicherzeitAusObsNamen()
    {
        Assert.Equal(new DateTime(2026, 11, 29, 21, 36, 9), ClipOverlap.SavedAtFromName("Replay 2026-11-29 21-36-09"));
        Assert.Equal(new DateTime(2026, 11, 29, 21, 36, 9), ClipOverlap.SavedAtFromName("Clip_2026-11-29_21-36-09 (Kopie)"));
        Assert.Null(ClipOverlap.SavedAtFromName("mein clip"));
        Assert.Null(ClipOverlap.SavedAtFromName("Replay 2026-13-40 99-00-00"));
    }

    [Fact]
    public void FindetClipsDieWaehrendDesClipsGespeichertWurden()
    {
        var b = Clip("Replay 2026-11-29 21-37-09"); // 21:35:10–21:37:09
        var a = Clip("Replay 2026-11-29 21-36-09"); // in b bei 0:59
        var c = Clip("Replay 2026-11-29 21-36-53"); // in b bei 1:43
        var spaeter = Clip("Replay 2026-11-29 21-40-00");
        var frueher = Clip("Replay 2026-11-29 21-30-00");
        var ohneLaenge = Clip("Replay 2026-11-29 21-36-30");
        var len = TimeSpan.FromSeconds(119);
        var durations = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase)
        {
            [a.Path] = len, [b.Path] = len, [c.Path] = len, [spaeter.Path] = len, [frueher.Path] = len,
        };

        var found = ClipOverlap.SavedDuring(b, len, new[] { a, b, c, spaeter, frueher, ohneLaenge }, durations);
        Assert.Equal(new[] { a, c }, found.Select(f => f.Clip));
        Assert.Equal(TimeSpan.FromSeconds(59), found[0].At);
        Assert.Equal(TimeSpan.FromSeconds(103), found[1].At);

        // In a taucht b nicht auf (b wurde erst danach gespeichert)
        Assert.Empty(ClipOverlap.SavedDuring(a, len, new[] { b }, durations));
    }

    [Fact]
    public void GleicheSpielstelleImAnderenClip()
    {
        var b = Clip("Replay 2026-11-29 21-37-09"); // Start 21:35:10
        var a = Clip("Replay 2026-11-29 21-36-09"); // Start 21:34:10
        var len = TimeSpan.FromSeconds(119);
        // b bei 0:30 = 21:35:40 = a bei 1:30
        Assert.Equal(TimeSpan.FromSeconds(90), ClipOverlap.SamePlaceIn(b, len, TimeSpan.FromSeconds(30), a, len));
        // b bei 1:50 = 21:37:00 liegt nach a's Ende → a's Ende
        Assert.Equal(len, ClipOverlap.SamePlaceIn(b, len, TimeSpan.FromSeconds(110), a, len));
    }
}
