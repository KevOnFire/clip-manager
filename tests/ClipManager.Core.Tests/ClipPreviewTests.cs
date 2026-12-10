using ClipManager.Core.Editing;
using ClipManager.Core.Library;

namespace ClipManager.Core.Tests;

public class ClipPreviewTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void VorneGeschnitten_BildUndVorschauStartenAmNeuenAnfang()
    {
        var state = new ClipEditState { In = 12, Out = 40 };
        var kept = ClipPreview.KeptRanges(state, S(60));
        Assert.Equal(new[] { new TimeRange(S(12), S(40)) }, kept);

        var at = ClipPreview.ThumbnailAt(kept)!.Value;
        Assert.InRange(at.TotalSeconds, 12, 12.1);

        // Hover: vorne → Anfang, mittendrin weiter, hinten → wieder zum Anfang
        Assert.Equal(S(12), ClipPreview.JumpFrom(kept, S(0)));
        Assert.Null(ClipPreview.JumpFrom(kept, S(20)));
        Assert.Equal(S(12), ClipPreview.JumpFrom(kept, S(40)));
        Assert.Equal(0.5, ClipPreview.Progress(kept, S(26), S(60)), 3);
    }

    [Fact]
    public void Ungeschnitten_BleibtWieBisher()
    {
        Assert.Empty(ClipPreview.KeptRanges(null, S(60)));
        Assert.Null(ClipPreview.ThumbnailAt(Array.Empty<TimeRange>()));
        Assert.Null(ClipPreview.JumpFrom(Array.Empty<TimeRange>(), S(5)));
        Assert.Equal(0.25, ClipPreview.Progress(Array.Empty<TimeRange>(), S(15), S(60)), 3);

        // Nur das Ende gekürzt: Vorschaubild bleibt an der Standardstelle
        var kept = ClipPreview.KeptRanges(new ClipEditState { In = 0, Out = 30 }, S(60));
        Assert.Null(ClipPreview.ThumbnailAt(kept));
    }

    [Fact]
    public void MitteRausgeschnitten_VorschauSpringtDrueber()
    {
        var timeline = new EditTimeline(S(60));
        timeline.Load(new ClipEditState { In = 5, Out = 50, Splits = { 20, 30 }, Removed = { 20 } });
        var kept = ClipPreview.KeptRanges(timeline.ToState(), S(60));
        Assert.Equal(new[] { new TimeRange(S(5), S(20)), new TimeRange(S(30), S(50)) }, kept);

        Assert.Equal(S(30), ClipPreview.JumpFrom(kept, S(21)));
        Assert.Null(ClipPreview.JumpFrom(kept, S(35)));
        Assert.Equal(S(5), ClipPreview.JumpFrom(kept, S(55)));

        // Fortschritt zählt nur Behaltenes: 15 s + 5 s von 35 s
        Assert.Equal(20.0 / 35, ClipPreview.Progress(kept, S(35), S(60)), 3);
    }

    [Fact]
    public void LaengeUnbekannt_NimmtDieSchnitte()
    {
        var kept = ClipPreview.KeptRanges(new ClipEditState { In = 3, Out = 9 }, null);
        Assert.Equal(new[] { new TimeRange(S(3), S(9)) }, kept);
    }
}
