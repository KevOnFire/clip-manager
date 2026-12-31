using ClipManager.Core.Settings;
using ClipManager.Core.Splash;

namespace ClipManager.Core.Tests;

public class SplashTests
{
    [Fact]
    public void Default_IsVollgetankt_AlsoAfterFirstBeta()
    {
        Assert.Equal(SplashDesigns.Fill, SplashDesigns.Pick(new SplashSettings(), new Random(1)).Id);

        // Die erste Beta hat ihren Standard mitgespeichert, ohne dass jemand gewählt hat.
        var old = System.Text.Json.JsonSerializer.Deserialize<SplashSettings>("""{ "Design": "baukasten", "Colors": { "neon": ["#112233"] } }""")!;
        Assert.Equal(SplashDesigns.Fill, SplashDesigns.Pick(old, new Random(1)).Id);
        Assert.Equal("#112233", Assert.Single(old.ColorsFor(SplashDesigns.Find(SplashDesigns.Neon))));
    }

    [Fact]
    public void Find_UnknownFallsBackToDefault()
    {
        Assert.Equal(SplashDesigns.Default, SplashDesigns.Find(null).Id);
        Assert.Equal(SplashDesigns.Default, SplashDesigns.Find("gibt es nicht").Id);
        Assert.Equal(SplashDesigns.Neon, SplashDesigns.Find("NEON").Id);
    }

    [Fact]
    public void AllDesignsAndPresets_AreValid()
    {
        Assert.Equal(SplashDesigns.All.Count, SplashDesigns.All.Select(d => d.Id).Distinct().Count());
        Assert.DoesNotContain(SplashDesigns.All, d => d.Id == SplashDesigns.Random);
        Assert.All(SplashDesigns.All.Select(d => d.Colors).Concat(SplashDesigns.Presets.Select(p => p.Colors)), colors =>
        {
            Assert.InRange(colors.Count, SplashSettings.MinColors, SplashSettings.MaxColors);
            Assert.All(colors, c => Assert.True(AppSettings.IsHexColor(c)));
        });
    }

    /// <summary>Die Kennungen stehen in settings.json: Umbenennen würde die Auswahl der Nutzer still zurücksetzen.</summary>
    [Theory]
    [InlineData("origami")]
    [InlineData("wasserfarbe")]
    [InlineData("schuppen")]
    [InlineData("baender")]
    [InlineData("feuer")]
    [InlineData("zeichenregen")]
    [InlineData("equalizer")]
    [InlineData("klangwellen")]
    [InlineData("synthwave")]
    public void NewDesigns_CanBeChosen_AndSurviveRestart(string id)
    {
        using var dir = new TempDir();
        var store = new SettingsStore(Path.Combine(dir.Path, "settings.json"));
        var settings = new AppSettings();
        settings.Splash.Design = id;
        settings.Splash.SetColors(SplashDesigns.Find(id), new[] { "#112233" });
        store.Save(settings);

        var loaded = store.Load().Splash;
        var design = SplashDesigns.Pick(loaded, new Random(1));
        Assert.Equal(id, design.Id);
        Assert.Equal(new[] { "#112233" }, loaded.ColorsFor(design));
        Assert.False(string.IsNullOrWhiteSpace(design.Name));
        Assert.False(string.IsNullOrWhiteSpace(design.Hint));
    }

    [Fact]
    public void EveryId_IsInTheList_AndHasItsOwnScene()
    {
        var ids = typeof(SplashDesigns).GetFields().Where(f => f.IsLiteral && f.Name is not (nameof(SplashDesigns.Random) or nameof(SplashDesigns.Default)))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);
        Assert.Equal(ids.Values.Order(), SplashDesigns.All.Select(d => d.Id).Order());

        // Ohne eigene Zeile in SplashScenes käme still der „Baukasten“ (default)
        var scenes = File.ReadAllText(ScenesPath());
        Assert.All(ids.Keys.Where(name => name != nameof(SplashDesigns.Build)), name => Assert.Contains($"case SplashDesigns.{name}:", scenes));
    }

    private static string ScenesPath([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "ClipManager", "Splash", "SplashScenes.cs");

    [Fact]
    public void Random_NeverTwiceInARow_AndReachesAll()
    {
        var settings = new SplashSettings { Design = SplashDesigns.Random };
        var random = new Random(1);
        var seen = new HashSet<string>();
        for (var i = 0; i < 200; i++)
        {
            var design = SplashDesigns.Pick(settings, random);
            Assert.NotEqual(settings.LastRandom, design.Id);
            settings.LastRandom = design.Id;
            seen.Add(design.Id);
        }

        Assert.Equal(SplashDesigns.All.Count, seen.Count);
    }

    [Fact]
    public void Colors_ArePerDesign_AndBrokenOnesAreIgnored()
    {
        var settings = new SplashSettings();
        var fill = SplashDesigns.Find(SplashDesigns.Fill);
        var neon = SplashDesigns.Find(SplashDesigns.Neon);
        Assert.False(settings.HasOwnColors(fill));

        settings.SetColors(fill, new[] { "#FF0000", "kaputt", "#00FF00" });
        Assert.Equal(new[] { "#FF0000", "#00FF00" }, settings.ColorsFor(fill));
        Assert.True(settings.HasOwnColors(fill));
        Assert.Equal(neon.Colors, settings.ColorsFor(neon));

        settings.Colors[fill.Id] = new List<string> { "nix" };
        Assert.Equal(fill.Colors, settings.ColorsFor(fill));
        settings.Colors[fill.Id] = Enumerable.Repeat("#123456", 20).ToList();
        Assert.Equal(SplashSettings.MaxColors, settings.ColorsFor(fill).Count);
        settings.ResetColors(fill);
        Assert.Equal(fill.Colors, settings.ColorsFor(fill));
        settings.Colors = null!;
        Assert.Equal(fill.Colors, settings.ColorsFor(fill));
    }

    [Theory]
    [InlineData(0, 2, "BCA")]
    [InlineData(2, 0, "CAB")]
    [InlineData(1, 1, "ABC")]
    [InlineData(0, 99, "BCA")]
    [InlineData(5, 0, "ABC")]
    public void Move_ChangesOrder(int from, int to, string expected) =>
        Assert.Equal(expected, string.Concat(SplashSettings.Move(new[] { "A", "B", "C" }, from, to)));

    [Fact]
    public void ColorAt_GoesThroughAllColors()
    {
        var colors = new[] { "#000000", "#FF0000", "#FFFFFF" };
        Assert.Equal("#000000", SplashDesigns.ColorAt(colors, -1));
        Assert.Equal("#800000", SplashDesigns.ColorAt(colors, 0.25));
        Assert.Equal("#FF0000", SplashDesigns.ColorAt(colors, 0.5));
        Assert.Equal("#FFFFFF", SplashDesigns.ColorAt(colors, 1));
        Assert.Equal("#123456", SplashDesigns.ColorAt(new[] { "#123456" }, 0.7));
    }

    [Fact]
    public void Settings_SurviveSaveAndLoad_AndOldFilesGetDefault()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(Path.Combine(dir.Path, "settings.json"));
        var settings = new AppSettings();
        settings.Splash.Design = SplashDesigns.Fill;
        settings.Splash.SetColors(SplashDesigns.Find(SplashDesigns.Fill), new[] { "#112233", "#445566" });
        store.Save(settings);
        var loaded = store.Load();
        Assert.Equal(SplashDesigns.Fill, loaded.Splash.Design);
        Assert.Equal(new[] { "#112233", "#445566" }, loaded.Splash.ColorsFor(SplashDesigns.Find(SplashDesigns.Fill)));

        File.WriteAllText(store.FilePath, "{ \"PreviewVolume\": 0.5 }");
        Assert.Equal(SplashDesigns.Default, SplashDesigns.Find(store.Load().Splash.Design).Id);
    }

    // ---------- Kaputte oder leere Werte in settings.json ----------

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{ \"Chosen\": null, \"Colors\": null, \"LastRandom\": null }")]
    [InlineData("{ \"Chosen\": \"\", \"Colors\": {} }")]
    [InlineData("{ \"Chosen\": \"gibtsnichtmehr\", \"Colors\": { \"gibtsnichtmehr\": [ \"#112233\" ] } }")]
    [InlineData("{ \"Colors\": { \"baukasten\": null } }")]
    [InlineData("{ \"Colors\": { \"baukasten\": [] } }")]
    [InlineData("{ \"Colors\": { \"baukasten\": [ null, \"\", \"rot\", \"#12345\", \"#GG0000\", \"#11223344\" ] } }")]
    public void Load_EmptyOrBrokenSplash_GivesDefault_AndCanBeUsed(string splashJson)
    {
        using var dir = new TempDir();
        var store = new SettingsStore(Path.Combine(dir.Path, "Übergröße", "settings.json"));
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        File.WriteAllText(store.FilePath, $"{{ \"PreviewVolume\": 0.25, \"Splash\": {splashJson} }}");

        var settings = store.Load();
        Assert.Equal(0.25, settings.PreviewVolume, 3); // die restlichen Einstellungen bleiben
        var design = SplashDesigns.Pick(settings.Splash, new Random(1));
        Assert.Equal(SplashDesigns.Default, design.Id);
        Assert.Equal(design.Colors, settings.Splash.ColorsFor(design));
        Assert.False(settings.Splash.HasOwnColors(design));

        // Zurücksetzen, Farben wählen und Speichern gehen danach auch
        settings.Splash.ResetColors(design);
        settings.Splash.SetColors(design, new[] { "#112233" });
        store.Save(settings);
        Assert.Equal(new[] { "#112233" }, store.Load().Splash.ColorsFor(design));
    }

    [Fact]
    public void Load_KeepsValidColorsBetweenBrokenOnes()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(Path.Combine(dir.Path, "settings.json"));
        File.WriteAllText(store.FilePath, "{ \"Splash\": { \"Colors\": { \"neon\": [ null, \"#aabbcc\", \"kaputt\", \"#010203\" ] } } }");
        Assert.Equal(new[] { "#aabbcc", "#010203" }, store.Load().Splash.ColorsFor(SplashDesigns.Find(SplashDesigns.Neon)));
    }

    [Fact]
    public void Random_SurvivesRestart_WithoutRepeating()
    {
        // Wie beim Programmstart: laden, auswählen, merken, speichern
        using var dir = new TempDir();
        var store = new SettingsStore(Path.Combine(dir.Path, "settings.json"));
        var first = new AppSettings();
        first.Splash.Design = SplashDesigns.Random;
        store.Save(first);
        Assert.DoesNotContain("IsRandom", File.ReadAllText(store.FilePath));

        string? last = null;
        for (var i = 0; i < 40; i++)
        {
            var settings = store.Load();
            Assert.True(settings.Splash.IsRandom);
            Assert.Equal(last, settings.Splash.LastRandom);
            var design = SplashDesigns.Pick(settings.Splash, new Random(i));
            Assert.NotEqual(last, design.Id);
            settings.Splash.LastRandom = last = design.Id;
            store.Save(settings);
        }
    }

    // ---------- Auswahl ----------

    [Fact]
    public void Random_OnlyTakesTheChosenOnes()
    {
        var settings = new SplashSettings { Design = SplashDesigns.Random, RandomFrom = [] };
        settings.SetInRandom(SplashDesigns.Find(SplashDesigns.Neon), true);
        settings.SetInRandom(SplashDesigns.Find(SplashDesigns.Fire), true);
        settings.SetInRandom(SplashDesigns.Find(SplashDesigns.Rain), true);
        settings.SetInRandom(SplashDesigns.Find(SplashDesigns.Rain), false);

        // Zwei angehakt = immer abwechselnd
        var random = new Random(1);
        for (var i = 0; i < 20; i++)
        {
            var id = SplashDesigns.Pick(settings, random).Id;
            Assert.Contains(id, new[] { SplashDesigns.Neon, SplashDesigns.Fire });
            Assert.NotEqual(settings.LastRandom, id);
            settings.LastRandom = id;
        }

        // Nur einer = immer der, auch zweimal hintereinander
        settings.SetInRandom(SplashDesigns.Find(SplashDesigns.Fire), false);
        settings.LastRandom = SplashDesigns.Neon;
        Assert.Equal(SplashDesigns.Neon, SplashDesigns.Pick(settings, random).Id);
    }

    [Fact]
    public void Random_AllTicked_IsRememberedAsAll_SoNewOnesJoin()
    {
        var settings = new SplashSettings();
        var neon = SplashDesigns.Find(SplashDesigns.Neon);
        Assert.True(settings.IsInRandom(neon));
        settings.SetInRandom(neon, false);
        Assert.False(settings.IsInRandom(neon));
        Assert.Equal(SplashDesigns.All.Count - 1, settings.RandomFrom!.Count);
        settings.SetInRandom(neon, true);
        Assert.Null(settings.RandomFrom);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("[ null, \"gibtsnichtmehr\" ]")]
    public void Random_NothingKnownChosen_TakesAll(string json)
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize<SplashSettings>($"{{ \"Chosen\": \"zufall\", \"RandomFrom\": {json} }}")!;
        Assert.Equal(SplashDesigns.All.Count, SplashDesigns.RandomChoices(settings).Count);
        Assert.NotNull(SplashDesigns.Pick(settings, new Random(1)));
    }

    [Fact]
    public void Random_ChoiceSurvivesRestart()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(Path.Combine(dir.Path, "settings.json"));
        var settings = new AppSettings();
        settings.Splash.RandomFrom = [SplashDesigns.Neon, SplashDesigns.Fire];
        store.Save(settings);
        Assert.Equal(new[] { SplashDesigns.Neon, SplashDesigns.Fire }, store.Load().Splash.RandomFrom);
    }

    [Fact]
    public void Pick_FixedDesign_IgnoresLastRandom()
    {
        var settings = new SplashSettings { Design = SplashDesigns.Neon, LastRandom = SplashDesigns.Neon };
        Assert.False(settings.IsRandom);
        Assert.All(Enumerable.Range(0, 20), i => Assert.Equal(SplashDesigns.Neon, SplashDesigns.Pick(settings, new Random(i)).Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("gibtsnichtmehr")]
    public void Random_WithoutKnownLast_CanPickEveryDesign(string? last)
    {
        var settings = new SplashSettings { Design = "ZUFALL", LastRandom = last };
        Assert.True(settings.IsRandom);
        var random = new Random(3);
        var seen = Enumerable.Range(0, 300).Select(_ => SplashDesigns.Pick(settings, random).Id).ToHashSet();
        Assert.Equal(SplashDesigns.All.Count, seen.Count);
    }

    // ---------- Farben ----------

    [Theory]
    [InlineData(1, 1)]
    [InlineData(8, 8)]
    [InlineData(9, 8)]
    public void SetColors_KeepsAtMostEight(int count, int expected)
    {
        var settings = new SplashSettings();
        var design = SplashDesigns.Find(null);
        var colors = Enumerable.Range(0, count).Select(i => $"#00000{i}").ToList();
        settings.SetColors(design, colors);
        Assert.Equal(colors.Take(expected), settings.ColorsFor(design));
        Assert.Equal(expected, settings.Colors[design.Id].Count);
    }

    [Fact]
    public void SetColors_WithNothingValid_KeepsPreviousColors()
    {
        var settings = new SplashSettings { Colors = null! };
        var design = SplashDesigns.Find(null);
        settings.SetColors(design, new[] { "#112233" });
        settings.SetColors(design, Array.Empty<string>());
        settings.SetColors(design, new[] { "kaputt", null! });
        Assert.Equal(new[] { "#112233" }, settings.ColorsFor(design));
    }

    [Fact]
    public void HasOwnColors_IgnoresCase_ButNotOrder()
    {
        var settings = new SplashSettings();
        var design = SplashDesigns.Find(null);
        settings.SetColors(design, design.Colors.Select(c => c.ToLowerInvariant()));
        Assert.False(settings.HasOwnColors(design));
        settings.SetColors(design, design.Colors.Reverse());
        Assert.True(settings.HasOwnColors(design));
    }

    [Theory]
    [InlineData("ABC", 2, 99, "ABC")]
    [InlineData("ABC", 2, -5, "CAB")]
    [InlineData("ABC", 0, -1, "ABC")]
    [InlineData("ABC", -1, 1, "ABC")]
    [InlineData("ABC", 3, 0, "ABC")]
    [InlineData("A", 0, 1, "A")]
    [InlineData("", 0, 0, "")]
    public void Move_AtTheEdges_LosesNothing(string colors, int from, int to, string expected)
    {
        var original = colors.Select(c => c.ToString()).ToList();
        Assert.Equal(expected, string.Concat(SplashSettings.Move(original, from, to)));
        Assert.Equal(colors, string.Concat(original)); // Eingabe bleibt unverändert
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(8)]
    public void ColorAt_HitsEveryColorExactly(int count)
    {
        var colors = Enumerable.Range(0, count).Select(i => $"#{i * 30:X2}{255 - (i * 30):X2}{i:X2}").ToList();
        for (var i = 0; i < count; i++)
        {
            Assert.Equal(colors[i], SplashDesigns.ColorAt(colors, (double)i / (count - 1)));
        }

        Assert.Equal(colors[^1], SplashDesigns.ColorAt(colors, 5));
    }

    [Fact]
    public void Mix_ClampsAmount_AndTakesLowercase()
    {
        Assert.Equal("#AABBCC", SplashDesigns.Mix("#aabbcc", "#000000", -1));
        Assert.Equal("#000000", SplashDesigns.Mix("#aabbcc", "#000000", 2));
    }

    // ---------- Logo ----------

    [Fact]
    public void Logo_PartsAreClosedPaths_CenteredInsideTheField()
    {
        // Die Szenen greifen über feste Plätze zu
        Assert.Equal(6, ClippyLogo.Wolf.Count);
        Assert.Equal(
            Enumerable.Range(0, 6),
            new[] { ClippyLogo.Ear, ClippyLogo.Mane, ClippyLogo.Band, ClippyLogo.Face, ClippyLogo.Headphone, ClippyLogo.Arrow });
        Assert.True(ClippyLogo.Film.Count > 12);

        Assert.All(ClippyLogo.Wolf.Concat(ClippyLogo.Film), part =>
        {
            var points = PathPoints(part.Data);
            Assert.All(points, InsideField);
            // Um die Mitte dreht und wächst das Teil beim Zusammensetzen
            Assert.Equal((points.Min(p => p.X) + points.Max(p => p.X)) / 2, part.X, 1.0);
            Assert.Equal((points.Min(p => p.Y) + points.Max(p => p.Y)) / 2, part.Y, 1.0);
        });
    }

    [Fact]
    public void Logo_EyeIsTheHoleInTheFace_AndOutlineIsOpenList()
    {
        PathPoints(ClippyLogo.Eye);
        Assert.Contains(ClippyLogo.Eye, ClippyLogo.Wolf[ClippyLogo.Face].Data);

        Assert.All(ClippyLogo.Outline, InsideField);
        Assert.NotEqual(ClippyLogo.Outline[0], ClippyLogo.Outline[^1]);
        // Keine doppelten Punkte hintereinander, sonst hat der Strich dort keine Richtung
        Assert.All(ClippyLogo.Outline.Zip(ClippyLogo.Outline.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));

        // Offene Linie nur aus M, L und Bögen (7 Werte)
        const string number = @"-?\d+(\.\d+)?";
        Assert.Matches($"^M{number} {number}(L{number} {number}|A{number} {number} {number} [01] [01] {number} {number})+$", ClippyLogo.Paperclip);
    }

    private static void InsideField((double X, double Y) p)
    {
        Assert.InRange(p.X, 0, ClippyLogo.Size);
        Assert.InRange(p.Y, 0, ClippyLogo.Size);
    }

    /// <summary>Prüft den Aufbau „M x yL x y…Z“ (auch mehrfach) und liefert alle Punkte.</summary>
    private static List<(double X, double Y)> PathPoints(string data)
    {
        const string point = @"\d+\.\d \d+\.\d";
        Assert.Matches($"^(M{point}(L{point}){{2,}}Z)+$", data);
        return data.Split('M', 'L', 'Z').Where(t => t.Length > 0).Select(t => t.Split(' '))
            .Select(t => (Parse(t[0]), Parse(t[1]))).ToList();

        static double Parse(string text) => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    }
}
