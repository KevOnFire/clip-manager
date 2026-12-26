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
}
