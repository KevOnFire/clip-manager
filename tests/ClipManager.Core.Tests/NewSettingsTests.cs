using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ClipManager.Core.Settings;

namespace ClipManager.Core.Tests;

public sealed class NewSettingsTests
{
    private static readonly NewSetting First = NewSettings.All[0];

    private static AppSettings OldUser()
    {
        var settings = new AppSettings { LastRunVersion = "0.300.0" };
        Assert.True(NewSettings.Decide(settings));
        return settings;
    }

    [Fact]
    public void FirstStart_ShowsNoBadges()
    {
        var settings = new AppSettings();
        Assert.True(NewSettings.Decide(settings));
        Assert.All(NewSettings.All, n =>
        {
            Assert.False(NewSettings.IsNew(settings, n.Id));
            Assert.False(NewSettings.IsPageNew(settings, n.Page));
        });
    }

    [Fact]
    public void OldUser_GetsBadges_AndIsDecidedOnlyOnce()
    {
        var settings = OldUser();
        Assert.All(NewSettings.All, n =>
        {
            Assert.True(NewSettings.IsNew(settings, n.Id));
            Assert.True(NewSettings.IsPageNew(settings, n.Page));
        });
        Assert.False(NewSettings.Decide(settings));
    }

    [Fact]
    public void PressingPage_KeepsBadgeOnSetting()
    {
        var settings = OldUser();
        Assert.True(NewSettings.PressPage(settings, First.Page));
        Assert.False(NewSettings.PressPage(settings, First.Page));
        Assert.False(NewSettings.IsPageNew(settings, First.Page));
        Assert.True(NewSettings.IsNew(settings, First.Id));
    }

    [Fact]
    public void PressingEverySetting_ClearsPageToo()
    {
        var settings = OldUser();
        foreach (var n in NewSettings.All.Where(n => n.Page == First.Page))
        {
            Assert.True(NewSettings.Press(settings, n.Id));
            Assert.False(NewSettings.Press(settings, n.Id));
        }

        Assert.False(NewSettings.IsPageNew(settings, First.Page));
        Assert.All(NewSettings.All.Where(n => n.Page != First.Page), n => Assert.True(NewSettings.IsNew(settings, n.Id)));
    }

    [Fact]
    public void PageGetsBadgeAgain_WhenSomethingElseIsNew()
    {
        // Gemerkt ist nur etwas, das es längst nicht mehr als neu gibt
        var settings = new AppSettings { SeenNewSettings = ["alt", $"{First.Page}/alt"] };
        Assert.False(NewSettings.Decide(settings));
        Assert.True(NewSettings.IsPageNew(settings, First.Page));
    }

    [Fact]
    public void UnknownSetting_IsNeverNew()
    {
        var settings = OldUser();
        Assert.False(NewSettings.IsNew(settings, ""));
        Assert.False(NewSettings.IsPageNew(settings, "SecGibtEsNicht"));
    }

    /// <summary>Jeder Eintrag muss in der Oberfläche genau einmal vorkommen, und zwar in seinem Bereich, sonst führt das Schild ins Leere.</summary>
    [Fact]
    public void Entries_MatchSettingsView()
    {
        var found = new List<NewSetting>();
        var page = "";
        foreach (var line in File.ReadLines(ViewPath("SettingsView.xaml")))
        {
            page = Regex.Match(line, "<StackPanel x:Name=\"(Sec\\w+)\"") is { Success: true } section ? section.Groups[1].Value : page;
            found.AddRange(Regex.Matches(line, "\\b(?:New|Setting)=\"([^\"]+)\"").Select(m => new NewSetting(m.Groups[1].Value, page)));
        }

        // Die Seite „Einblendung“ hat eine eigene Datei
        found.AddRange(Regex.Matches(File.ReadAllText(ViewPath("ToastSettings.xaml")), "\\b(?:New|Setting)=\"([^\"]+)\"").Select(m => new NewSetting(m.Groups[1].Value, "SecToast")));
        Assert.Equal(NewSettings.All.OrderBy(n => n.Id), found.OrderBy(n => n.Id));
    }

    private static string ViewPath(string file, [CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "ClipManager", "Views", file);
}
