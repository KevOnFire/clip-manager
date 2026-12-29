using ClipManager.Core.Guide;
using ClipManager.Core.Library;
using ClipManager.Core.Recording;
using ClipManager.Core.Settings;

namespace ClipManager.Core.Tests;

/// <summary>Einrichtung beim ersten Start, Tour und Anleitung.</summary>
public class GuideTests
{
    [Fact]
    public void Welcome_ComesForNewUsers_AndStaysUntilDone()
    {
        var settings = new AppSettings();
        Assert.True(settings.DecideWelcome());

        // Mittendrin zugemacht: beim nächsten Start wieder, auch wenn schon ein Ordner drinsteht
        settings.AddClipFolder(Path.GetTempPath());
        settings.LastRunVersion = "0.400.0";
        Assert.True(settings.DecideWelcome());

        settings.WelcomePending = false;
        Assert.False(settings.DecideWelcome());
    }

    [Fact]
    public void Welcome_NeverForExistingUsers()
    {
        Assert.False(new AppSettings { LastRunVersion = "0.300.0" }.DecideWelcome());
        Assert.False(new AppSettings { OwnRecording = new OwnRecordingMemory(false, "", 1) }.DecideWelcome());
        var withFolder = new AppSettings();
        withFolder.AddClipFolder(Path.GetTempPath());
        Assert.False(withFolder.DecideWelcome());
        withFolder.ClipFolders.Clear();
        Assert.False(withFolder.DecideWelcome());
    }

    [Fact]
    public void Welcome_StateSurvivesSaving()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(Path.Combine(dir.Path, "settings.json"));
        var settings = new AppSettings();
        settings.DecideWelcome();
        store.Save(settings);
        Assert.True(store.Load().WelcomePending);
    }

    [Fact]
    public void Setup_RecordsWholeDesktopByDefault() => Assert.Equal(RecordingPicture.Monitor, new RecordingSetup().Picture);

    [Fact]
    public void Tour_ShowsEverySpotOnce()
    {
        Assert.Equal(Enum.GetValues<TourSpot>(), Tour.Steps.Select(s => s.Spot).Order());
        Assert.All(Tour.Steps, s => Assert.False(string.IsNullOrWhiteSpace(s.Title) || string.IsNullOrWhiteSpace(s.Text)));
    }

    [Fact]
    public void Tour_FollowsWhenUserChangesPage()
    {
        var star = Tour.Steps.ToList().FindIndex(s => s.Spot == TourSpot.Star);
        Assert.Equal(TourSpot.Ends, Tour.Steps[Tour.NextOnPage(star, inEditor: true)].Spot);
        var cut = Tour.Steps.ToList().FindIndex(s => s.Spot == TourSpot.Cut);
        Assert.Equal(TourSpot.Help, Tour.Steps[Tour.NextOnPage(cut, inEditor: false)].Spot);
        Assert.Equal(cut, Tour.NextOnPage(cut, inEditor: true));
    }

    [Fact]
    public void Topics_AreCompleteAndUnique()
    {
        Assert.Equal(GuideTopics.All.Count, GuideTopics.All.Select(t => t.Id).Distinct().Count());
        foreach (var id in new[] { GuideTopics.Start, GuideTopics.Keys, GuideTopics.Clip, GuideTopics.Cut, GuideTopics.Export })
        {
            Assert.Contains(GuideTopics.All, t => t.Id == id);
        }

        Assert.All(GuideTopics.All.Where(t => t.Id is not (GuideTopics.Start or GuideTopics.Keys)), t => Assert.NotEmpty(t.Steps));

        // Gruppen stehen am Stück, sonst käme eine Überschrift doppelt
        var groups = GuideTopics.All.Select(t => t.Group).ToList();
        Assert.Equal(groups.Distinct().Count(), 1 + groups.Zip(groups.Skip(1)).Count(p => p.First != p.Second));
    }

    [Theory]
    [InlineData("schere", GuideTopics.Cut)]
    [InlineData("SCHERE", GuideTopics.Cut)]
    [InlineData("vollbild", GuideTopics.Keys)]
    [InlineData("discord", GuideTopics.Export)]
    public void Search_FindsTopic(string search, string id) => Assert.Contains(GuideTopics.Find(search), t => t.Id == id);

    [Theory]
    [InlineData("ton", "ton")]
    [InlineData("schere", GuideTopics.Cut)]
    [InlineData("", GuideTopics.Start)]
    [InlineData("quietscheente", GuideTopics.Start)]
    public void Search_OpensBestTopic(string search, string id) => Assert.Equal(id, GuideTopics.Best(search));

    [Fact]
    public void Search_EmptyShowsAll_NonsenseNothing()
    {
        Assert.Equal(GuideTopics.All.Count, GuideTopics.Find("  ").Count);
        Assert.Equal(GuideTopics.All.Count, GuideTopics.Find(null).Count);
        Assert.Empty(GuideTopics.Find("schere quietscheente"));
    }

    [Fact]
    public void FirstSteps_CountsWhatIsDone()
    {
        var settings = new AppSettings();
        settings.DecideWelcome();
        Assert.Equal(0, FirstSteps.Of(settings, hasClip: false, hasCut: false).Done);
        settings.AddClipFolder(Path.GetTempPath());
        settings.WelcomePending = false;
        settings.TourSeen = true;
        var steps = FirstSteps.Of(settings, hasClip: true, hasCut: false);
        Assert.Equal((true, true, true, false, false, 3), (steps.SetUp, steps.HasClip, steps.TourSeen, steps.HasCut, steps.HasExported, steps.Done));
    }

    [Fact]
    public void SampleClip_IsNewestAndLeavesNothingBehind()
    {
        using var dir = new TempDir();
        var source = Path.Combine(dir.Path, "quelle.mp4");
        File.WriteAllText(source, "x");
        var db = new LibraryDb(Path.Combine(dir.Path, "library.db"));
        var folder = Path.Combine(dir.Path, "Beispiel");
        var sample = new SampleClip(source, folder, db);
        Assert.Null(sample.Folder);
        sample.Remove(); // Noch nie eine Tour gemacht

        var now = new DateTime(2026, 12, 29, 20, 15, 3);
        var path = sample.Create(now);
        Assert.Equal((folder, path), (sample.Folder, sample.Path));
        Assert.Equal(now, new ClipFile(path, folder, 1, DateTime.UtcNow).RecordedLocal);
        db.SetFavorite(path, true);

        sample.Remove();
        Assert.Null(sample.Folder);
        Assert.Empty(Directory.GetFiles(folder));
        Assert.DoesNotContain(path, db.GetFavorites());

        // Abgestürzt mitten in der Tour: Der Rest verschwindet beim nächsten Start
        sample.Create(now);
        new SampleClip(source, folder, db).Remove();
        Assert.Empty(Directory.GetFiles(folder));
    }
}
