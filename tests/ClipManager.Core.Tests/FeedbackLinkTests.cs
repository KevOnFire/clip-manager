using ClipManager.Core.Feedback;

namespace ClipManager.Core.Tests;

public class FeedbackLinkTests
{
    private const string Info = "Clippy 0.280.0 Beta #63 · Windows 11 · NVIDIA GeForce RTX 4070";

    private static (string Title, string Body) Read(string url)
    {
        var query = new Uri(url).Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        Assert.Equal(new[] { "body", "title" }, query.Keys.Order());
        return (query["title"], query["body"]);
    }

    [Theory]
    [InlineData(FeedbackKind.Wish, "Wunsch: Clips zusammenfügen")]
    [InlineData(FeedbackKind.Bug, "Fehler: Clips zusammenfügen")]
    [InlineData(FeedbackKind.Praise, "Lob: Clips zusammenfügen")]
    public void Build_FillsTitleAndText(FeedbackKind kind, string title)
    {
        var page = FeedbackLink.Build(kind, "  Clips zusammenfügen\r\nWäre stark & schnell #1 \n", Info);

        Assert.StartsWith("https://github.com/KevOnFire/clip-manager/issues/new?", page.Url);
        Assert.Null(page.TextToCopy);
        var read = Read(page.Url);
        Assert.Equal(title, read.Title);
        Assert.Equal($"Clips zusammenfügen\r\nWäre stark & schnell #1\n\n---\n`{Info}`", read.Body);
    }

    [Fact]
    public void Build_WithoutPcInfo_SendsOnlyText() =>
        Assert.Equal("Super", Read(FeedbackLink.Build(FeedbackKind.Praise, "Super", null).Url).Body);

    [Theory]
    [InlineData("ä")]
    [InlineData("Wort ")]
    [InlineData("🐺")]
    public void Build_LongText_GoesToClipboard(string part)
    {
        var text = string.Concat(Enumerable.Repeat(part, FeedbackLink.MaxTextLength / part.Length)).Trim();
        var page = FeedbackLink.Build(FeedbackKind.Bug, text, Info);

        Assert.True(page.Url.Length <= FeedbackLink.MaxUrlLength);
        Assert.Equal(FeedbackLink.PasteHint, Read(page.Url).Body);
        Assert.StartsWith(text, page.TextToCopy);
        Assert.Contains(Info, page.TextToCopy);
    }

    [Fact]
    public void ShortTitle_CutsAtWordEnd()
    {
        var title = FeedbackLink.ShortTitle("Beim Exportieren bleibt der Balken bei achtzig Prozent stehen, wenn Zeitlupe drin ist");

        Assert.Equal("Beim Exportieren bleibt der Balken bei achtzig Prozent …", title);
    }

    [Fact]
    public void ShortTitle_DoesNotSplitEmoji() =>
        Assert.DoesNotContain('\uFFFD', Uri.UnescapeDataString(Uri.EscapeDataString(FeedbackLink.ShortTitle("a" + string.Concat(Enumerable.Repeat("🐺", 50))))));

    [Fact]
    public void Build_UrlLimit_ExactlyAtLimitStillFits()
    {
        // Titel bleibt gleich (erste Zeile), jedes "a" macht die Adresse genau ein Zeichen länger
        var free = FeedbackLink.MaxUrlLength - FeedbackLink.Build(FeedbackKind.Wish, "Titel\nb", null).Url.Length;
        var fits = "Titel\nb" + new string('a', free);

        var page = FeedbackLink.Build(FeedbackKind.Wish, fits, null);
        Assert.Equal(FeedbackLink.MaxUrlLength, page.Url.Length);
        Assert.Null(page.TextToCopy);
        Assert.Equal(fits, Read(page.Url).Body);

        var tooLong = FeedbackLink.Build(FeedbackKind.Wish, fits + "a", null);
        Assert.Equal(fits + "a", tooLong.TextToCopy);
        Assert.Equal(FeedbackLink.PasteHint, Read(tooLong.Url).Body);
    }

    [Fact]
    public void Build_Backticks_OnlyReplacedInPcInfo()
    {
        var body = Read(FeedbackLink.Build(FeedbackKind.Bug, "Knopf `Export` geht nicht", "Clippy `1` Beta #63").Url).Body;

        Assert.Equal("Knopf `Export` geht nicht\n\n---\n`Clippy '1' Beta #63`", body);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Build_BlankPcInfo_IsLeftOut(string info) =>
        Assert.Equal("Super", Read(FeedbackLink.Build(FeedbackKind.Praise, "Super", info).Url).Body);

    [Theory]
    [InlineData("\r\n\n  Erste Zeile \r\nZweite")]
    [InlineData("Erste Zeile\nZweite")]
    [InlineData("Erste Zeile\rZweite")]
    public void ShortTitle_TakesFirstLine(string text) => Assert.Equal("Erste Zeile", FeedbackLink.ShortTitle(text));

    [Fact]
    public void ShortTitle_LengthLimit()
    {
        var sixty = new string('a', 60);

        Assert.Equal(sixty, FeedbackLink.ShortTitle(sixty));
        Assert.Equal(sixty + " …", FeedbackLink.ShortTitle(sixty + "a"));
        // Wortende genau an der Grenze: das ganze Wort bleibt stehen
        Assert.Equal(sixty + " …", FeedbackLink.ShortTitle(sixty + " b"));
        // Einziges Leerzeichen weit vorne: hart kürzen statt fast alles wegzuwerfen
        Assert.Equal("ab " + new string('c', 57) + " …", FeedbackLink.ShortTitle("ab " + new string('c', 80)));
    }

    [Theory]
    [InlineData(58, true)] // Emoji endet genau an der Grenze und bleibt ganz
    [InlineData(59, false)] // Emoji läge über der Grenze und fällt ganz weg
    public void ShortTitle_EmojiAtLimit(int before, bool kept)
    {
        var start = new string('a', before);

        Assert.Equal(start + (kept ? "🐺" : "") + " …", FeedbackLink.ShortTitle(start + "🐺bbb"));
    }
}
