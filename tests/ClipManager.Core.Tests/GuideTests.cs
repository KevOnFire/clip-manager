using ClipManager.Core.Editing;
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

    [Theory]
    [InlineData(30)]
    [InlineData(144)]
    public void Spring_GlidesToTarget_WithoutOvershootOrJump(int fps)
    {
        var spring = new Spring();
        spring.To(100, 10);
        var (last, time, step) = (0.0, 0.0, 1.0 / fps);
        while (spring.Step(step))
        {
            Assert.InRange(spring.Value, last, 100);
            Assert.InRange(spring.Value - last, 0, 500 * step); // nie ein Sprung
            (last, time) = (spring.Value, time + step);
            Assert.True(time < 1.5);
        }

        Assert.Equal(100, spring.Value);
    }

    [Fact]
    public void Spring_NewTargetOnTheWay_KeepsItsSpeed()
    {
        var spring = new Spring();
        spring.To(100, 10);
        for (var i = 0; i < 12; i++)
        {
            spring.Step(1 / 60.0);
        }

        var before = spring.Value;
        spring.Step(1 / 60.0);
        var speed = spring.Value - before;
        spring.To(110, 10);
        before = spring.Value;
        spring.Step(1 / 60.0);
        Assert.InRange(spring.Value - before, speed * 0.7, speed * 1.4);
    }

    [Fact]
    public void SampleClip_PaintsWaveformOnlyForSilentTracks()
    {
        foreach (var track in new[] { 2, 3, 4 })
        {
            var peaks = SampleClip.SilentPeaks(track, 5600)!;
            Assert.Equal(5600, peaks.Length);
            Assert.All(peaks, p => Assert.InRange(p, 0, 1));
            Assert.Contains(peaks, p => p > 0.1);
        }

        Assert.All(new[] { 0, 1, 9 }, track => Assert.Null(SampleClip.SilentPeaks(track, 100)));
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

    [Fact]
    public void SampleClip_RemovesEverythingFromDatabase_ButNothingElse()
    {
        using var dir = new TempDir();
        var (sample, db, folder) = NewSample(dir);
        var own = Path.Combine(dir.Path, "Valorant 2026-12-01 20-00-00.mp4");
        var path = sample.Create(SampleTime);
        var category = db.AddCategory("Beste");
        foreach (var clip in new[] { path, own })
        {
            FillDatabase(db, clip, category.Id);
        }

        sample.Remove();
        Assert.Equal([own], db.GetEditedPaths());
        Assert.Equal([own], db.GetSeen());
        Assert.Equal([own], db.GetFavorites());
        Assert.Equal([own], db.GetHidden());
        Assert.Equal([own], db.GetDisplayNames().Keys);
        Assert.Equal([own], db.GetGames().Keys);
        Assert.Equal([own], db.GetClipIcons().Keys);
        Assert.Equal([own], db.GetCategoryMembers()[category.Id]);
        Assert.Empty(Directory.GetFiles(folder));
    }

    /// <summary>
    /// Die Datei ist schon weg (im Explorer gelöscht, vom Virenscanner geholt): Die Einträge müssen trotzdem verschwinden. Sonst gilt „Einen
    /// Clip schneiden“ in den ersten Schritten als erledigt, obwohl nur am Beispiel geübt wurde.
    /// </summary>
    [Fact]
    public void SampleClip_FileAlreadyGone_StillCleansDatabase()
    {
        using var dir = new TempDir();
        var (sample, db, _) = NewSample(dir);
        var path = sample.Create(SampleTime);
        db.SaveEdit(path, new ClipEditState());
        db.MarkSeen([path]);
        File.Delete(path);

        sample.Remove();
        Assert.Empty(db.GetEditedPaths());
        Assert.Empty(db.GetSeen());
        Assert.Empty(db.GetGames());
    }

    /// <summary>Nur Windows sperrt die Datei wirklich, unter Linux klappt das Löschen sofort. Beides darf nicht abstürzen.</summary>
    [Fact]
    public void SampleClip_LockedFile_DoesNotThrow_AndGoesNextTime()
    {
        using var dir = new TempDir();
        var (sample, db, folder) = NewSample(dir);
        var path = sample.Create(SampleTime);
        db.SetFavorite(path, true);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            sample.Remove();
            Assert.Null(sample.Folder);
            Assert.Empty(db.GetFavorites());

            // Neue Tour, obwohl der alte Clip noch daliegt
            var next = sample.Create(SampleTime.AddSeconds(1));
            Assert.NotEqual(path, next);
            Assert.True(File.Exists(next));
        }

        sample.Remove();
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public void SampleClip_KeepsForeignFilesInFolder()
    {
        using var dir = new TempDir();
        var (sample, _, folder) = NewSample(dir);
        Directory.CreateDirectory(Path.Combine(folder, "Unterordner"));
        var note = Path.Combine(folder, "notiz.txt");
        var deeper = Path.Combine(folder, "Unterordner", "fremd.mp4");
        File.WriteAllText(note, "x");
        File.WriteAllText(deeper, "x");

        sample.Create(SampleTime);
        sample.Remove();
        Assert.Equal([note], Directory.GetFiles(folder));
        Assert.True(File.Exists(deeper));
    }

    /// <summary>Fehlt die mitgelieferte Datei, meldet das Fenster den Fehler. Die Bibliothek darf dann keinen Tour-Ordner einlesen.</summary>
    [Fact]
    public void SampleClip_MissingSource_LeavesNoTour()
    {
        using var dir = new TempDir();
        var (sample, db, _) = NewSample(dir);
        sample.Create(SampleTime);
        File.Delete(Path.Combine(dir.Path, "Größe & Übung.mp4"));

        Assert.ThrowsAny<IOException>(() => sample.Create(SampleTime.AddSeconds(1)));
        Assert.Null(sample.Path);
        Assert.Null(sample.Folder);
        Assert.Empty(db.GetGames());
    }

    /// <summary>Beim Start wird beides entschieden: Egal in welcher Reihenfolge, das eine darf das andere nicht verfälschen.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Welcome_AndRecorder_DoNotDependOnOrder(bool recorderFirst)
    {
        foreach (var (settings, isNew) in new[]
        {
            (new AppSettings(), true),
            (new AppSettings { LastRunVersion = "0.300.0", ClipFolders = { "D:\\Clips" } }, false),
            (new AppSettings { ObsSetup = new ClipManager.Core.Obs.ObsSetupOptions() }, false),
            (new AppSettings { OwnRecording = new OwnRecordingMemory(false, "", 1) }, false),
        })
        {
            if (recorderFirst)
            {
                settings.DecideRecorder();
            }

            Assert.Equal(isNew, settings.DecideWelcome());
            settings.DecideRecorder();
            Assert.Equal(!isNew, settings.RecordWithObs);
        }
    }

    /// <summary>Einstellungen von vor diesem Feature kennen die Felder noch nicht.</summary>
    [Fact]
    public void Welcome_OldSettingsFile_IsNotNew()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(path, """{ "LastRunVersion": "0.300.0" }""");
        var settings = new SettingsStore(path).Load();
        Assert.Null(settings.WelcomePending);
        Assert.False(settings.TourSeen);
        Assert.False(settings.DecideWelcome());
    }

    [Fact]
    public void FirstSteps_AllDoneReachesCount()
    {
        var settings = new AppSettings { ClipFolders = { "D:\\Clips" }, TourSeen = true };
        settings.RememberExportTarget(null); // volle Qualität zählt auch
        Assert.Equal(FirstSteps.Count, FirstSteps.Of(settings, hasClip: true, hasCut: true).Done);
    }

    [Fact]
    public void Tour_StaysWhenNothingFollowsOnPage()
    {
        var last = Tour.Steps.Count - 1;
        Assert.Equal(last, Tour.NextOnPage(last, inEditor: true));
    }

    /// <summary>Was die Texte versprechen, muss Clippy auch können.</summary>
    [Fact]
    public void Texts_MatchWhatClippyDoes()
    {
        var search = GuideTopics.All.Single(t => t.Id == "suchen").Steps.Single(s => s.StartsWith("Datum", StringComparison.Ordinal));
        foreach (var text in new[] { search, Tour.Of(TourSpot.Search).Text })
        {
            var dates = System.Text.RegularExpressions.Regex.Matches(text, "„([^“]+)“").Select(m => m.Groups[1].Value).ToList();
            Assert.NotEmpty(dates);
            Assert.All(dates, d => Assert.NotNull(DateJump.Parse(d, new DateOnly(2026, 12, 29))));
        }

        // Die Beispiele aus der englischen Fassung
        Assert.All(new[] { "yesterday", "Nov 12" }, d => Assert.NotNull(DateJump.Parse(d, new DateOnly(2026, 12, 29))));

        var limit = AppSettings.DefaultLimits()[DiscordTier.Free];
        Assert.Contains(GuideTopics.All.Single(t => t.Id == GuideTopics.Export).Steps, s => s.Contains($" {limit} MB", StringComparison.Ordinal));
    }

    private static readonly DateTime SampleTime = new(2026, 12, 29, 20, 15, 3);

    private static (SampleClip Sample, LibraryDb Db, string Folder) NewSample(TempDir dir)
    {
        var source = Path.Combine(dir.Path, "Größe & Übung.mp4");
        File.WriteAllText(source, "x");
        var db = new LibraryDb(Path.Combine(dir.Path, "library.db"));
        var folder = Path.Combine(dir.Path, "Beispiel für Jörg");
        return (new SampleClip(source, folder, db), db, folder);
    }

    private static void FillDatabase(LibraryDb db, string path, long category)
    {
        db.SaveEdit(path, new ClipEditState());
        db.MarkSeen([path]);
        db.SetFavorite(path, true);
        db.SetHidden([path], true);
        db.SetDisplayName(path, "Übung");
        db.SetGame([path], "Valorant");
        db.SetClipIcon(path, "x.png");
        db.SetInCategory(category, [path], true);
    }
}
