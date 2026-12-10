using ClipManager.Core.Library;

namespace ClipManager.Core.Tests;

public class HiddenClipsTests
{
    private static ClipFile Clip(string name, int minute) =>
        new($"/R/{name}.mp4", "/R", 1, new DateTime(2026, 11, 28, 12, minute, 0, DateTimeKind.Utc));

    [Fact]
    public void Versteckte_NormalWeg_ImFilterNurDiese()
    {
        var a = Clip("a", 3);
        var b = Clip("b", 2);
        var c = Clip("c", 1);
        var all = new[] { a, b, c };
        var none = new HashSet<string>();
        var durations = new Dictionary<string, TimeSpan>();
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { b.Path.ToUpperInvariant() };

        Assert.Equal(new[] { a, c }, LibraryQuery.Apply(all, new LibraryFilter(), none, durations, hidden: hidden));
        Assert.Equal(new[] { b }, LibraryQuery.Apply(all, new LibraryFilter(HiddenOnly: true), none, durations, hidden: hidden));

        // Wieder anzeigen: Clip steht wieder an seinem alten Platz (Sortierung wie vorher).
        hidden.Clear();
        Assert.Equal(new[] { a, b, c }, LibraryQuery.Apply(all, new LibraryFilter(), none, durations, hidden: hidden));
        Assert.Empty(LibraryQuery.Apply(all, new LibraryFilter(HiddenOnly: true), none, durations, hidden: hidden));
    }

    [Fact]
    public void Zaehlen_FuerReiter_VersteckteNurBeiVersteckt()
    {
        var a = Clip("a", 3) with { SizeBytes = 100 };
        var b = Clip("b", 2) with { SizeBytes = 200 };
        var c = Clip("c", 1) with { SizeBytes = 400 };
        var ci = StringComparer.OrdinalIgnoreCase;
        var favorites = new HashSet<string>(ci) { a.Path, b.Path };
        var edited = new HashSet<string>(ci) { b.Path.ToUpperInvariant(), c.Path };
        var hidden = new HashSet<string>(ci) { b.Path };

        var counts = LibraryQuery.Count(new[] { a, b, c }, favorites, edited, hidden);

        Assert.Equal(new LibraryCounts(All: 2, Favorites: 1, Edited: 1, Unedited: 1, Hidden: 1, AllBytes: 500), counts);
        Assert.Equal(new LibraryCounts(0, 0, 0, 0, 0, 0), LibraryQuery.Count(Array.Empty<ClipFile>(), favorites, edited, hidden));
    }

    [Fact]
    public void Db_MerktVersteckte_UndZiehtBeimUmbenennenMit()
    {
        using var dir = new TempDir();
        var db = new LibraryDb(Path.Combine(dir.Path, "library.db"));

        db.SetHidden(new[] { @"C:\a.mp4", @"C:\b.mp4" }, true);
        Assert.Equal(2, db.GetHidden().Count);
        Assert.Contains(@"c:\A.MP4", db.GetHidden());

        db.SetHidden(new[] { @"C:\a.mp4" }, false);
        Assert.Equal(new[] { @"C:\b.mp4" }, db.GetHidden());

        db.MovePath(@"C:\b.mp4", @"C:\b2.mp4");
        Assert.Equal(new[] { @"C:\b2.mp4" }, db.GetHidden());

        db.RemovePath(@"C:\b2.mp4");
        Assert.Empty(db.GetHidden());
    }
}
