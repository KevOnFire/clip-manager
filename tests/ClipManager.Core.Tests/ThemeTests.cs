using ClipManager.Core.Settings;

namespace ClipManager.Core.Tests;

public class ThemeTests
{
    [Fact]
    public void StandardmaessigAus()
    {
        Assert.False(new AppSettings().Theme.Enabled);
    }

    [Theory]
    [InlineData(0, 0, 0.5, 1, 0.5)]     // links → rechts
    [InlineData(90, 0.5, 0, 0.5, 1)]    // oben → unten
    [InlineData(180, 1, 0.5, 0, 0.5)]   // rechts → links
    [InlineData(45, 0, 0, 1, 1)]        // Ecke oben links → unten rechts
    public void Verlaufspunkte(double angle, double x1, double y1, double x2, double y2)
    {
        var p = ThemeSettings.GradientPoints(angle);
        Assert.Equal(x1, p.X1, 5);
        Assert.Equal(y1, p.Y1, 5);
        Assert.Equal(x2, p.X2, 5);
        Assert.Equal(y2, p.Y2, 5);
    }

    [Fact]
    public void UngueltigeFarben_FallenAufVorlageZurueck()
    {
        var t = new ThemeSettings { Colors = new List<string> { "#FF0000", "rot" } };
        Assert.Equal(ThemeSettings.Presets[0].Colors, t.ValidColors());

        t.Colors = new List<string> { "#FF0000", "#00FF00", "kaputt", "#0000FF", "#111111", "#222222", "#333333" };
        Assert.Equal(new[] { "#FF0000", "#00FF00", "#0000FF", "#111111", "#222222" }, t.ValidColors());
    }

    [Fact]
    public void Staerke_WirdBegrenzt()
    {
        Assert.Equal(1, new ThemeSettings { Strength = 5 }.ValidStrength());
        Assert.Equal(0.1, new ThemeSettings { Strength = 0 }.ValidStrength());
        Assert.Equal(0.55, new ThemeSettings { Strength = double.NaN }.ValidStrength());
    }

    [Fact]
    public void WirdGespeichert()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(System.IO.Path.Combine(dir.Path, "s.json"));
        var s = new AppSettings();
        s.Theme.Enabled = true;
        s.Theme.Colors = new List<string> { "#112233", "#445566", "#778899" };
        s.Theme.Angle = 30;
        store.Save(s);
        var loaded = store.Load();
        Assert.True(loaded.Theme.Enabled);
        Assert.Equal(new[] { "#112233", "#445566", "#778899" }, loaded.Theme.Colors);
        Assert.Equal(30, loaded.Theme.Angle);
    }
}

public class AccentColorTests
{
    [Fact]
    public void Auto_NimmtBuntesteFarbeDesVerlaufs()
    {
        var s = new AppSettings();
        s.Theme.Enabled = true;
        s.Theme.Colors = new List<string> { "#200122", "#6F0000" };
        Assert.Equal("#6F0000", AccentColors.Resolve(s));
    }

    [Fact]
    public void OhneVerlauf_OderWindows_GibtNull()
    {
        var s = new AppSettings();
        Assert.Null(AccentColors.Resolve(s));
        s.Theme.Enabled = true;
        s.AccentColor = AccentColors.Windows;
        Assert.Null(AccentColors.Resolve(s));
    }

    [Fact]
    public void EigeneFarbe_GiltImmer()
    {
        var s = new AppSettings { AccentColor = "#3da5ff" };
        Assert.Equal("#3DA5FF", AccentColors.Resolve(s));
    }

    [Fact]
    public void Abstufungen_BleibenImFarbton_UndFolgenDerHelligkeit()
    {
        static int R(string hex) => Convert.ToInt32(hex.Substring(1, 2), 16);

        // Dunkelrot aus Kevs Verlauf: Knöpfe genau in dieser Farbe, bleibt rot (Grün = Blau)
        var shades = AccentColors.ShadesOf("#6F0000");
        Assert.Equal("#6F0000", shades.Primary);
        foreach (var hex in new[] { shades.System, shades.Primary, shades.Secondary, shades.Tertiary })
        {
            Assert.Equal(hex.Substring(3, 2), hex.Substring(5, 2));
            Assert.True(R(hex) > Convert.ToInt32(hex.Substring(3, 2), 16));
        }

        Assert.True(R(shades.Secondary) > R(shades.Primary));
        Assert.True(AccentColors.Luminance(shades.Tertiary) > AccentColors.Luminance(shades.Secondary));

        // Kev 10.12.: noch dunkleres Rot gewählt → Knöpfe werden auch dunkler (nicht wieder knallrot)
        var darker = AccentColors.ShadesOf("#590505");
        Assert.InRange(R(darker.Primary), 0x57, 0x5B);
        Assert.True(R(darker.Primary) < R(shades.Primary));

        // Ränder leuchten trotzdem sichtbar, aber dunkle Farben bleiben dunkler als helle
        var glow = AccentColors.GlowOf("#6F0000");
        Assert.True(R(glow.Secondary) >= 0xB0);
        Assert.True(AccentColors.Luminance(AccentColors.GlowOf("#590505").Secondary) < AccentColors.Luminance(AccentColors.GlowOf("#FF4D5E").Secondary));

        // Grau bleibt grau
        var gray = AccentColors.ShadesOf("#808080");
        Assert.Equal(gray.Secondary.Substring(1, 2), gray.Secondary.Substring(5, 2));
        var grayGlow = AccentColors.GlowOf("#808080");
        Assert.Equal(grayGlow.Secondary.Substring(1, 2), grayGlow.Secondary.Substring(5, 2));
    }

    [Fact]
    public void Stops_PassendZumDesign_NimmtGanzenVerlauf()
    {
        var s = new AppSettings();
        s.Theme.Enabled = true;
        s.Theme.Colors = new List<string> { "#fc466b", "#3F5EFB" };
        Assert.Equal(new[] { "#FC466B", "#3F5EFB" }, AccentColors.Stops(s, "#FF72BE"));

        // Ohne eigenes Design oder mit „Windows“: Windows-Farbe
        s.AccentColor = AccentColors.Windows;
        Assert.Equal(new[] { "#FF72BE" }, AccentColors.Stops(s, "#ff72be"));
        s.AccentColor = AccentColors.Auto;
        s.Theme.Enabled = false;
        Assert.Equal(new[] { "#FF72BE" }, AccentColors.Stops(s, "#FF72BE"));

        // Eigene Farbe = eine Farbe, kein Verlauf
        s.Theme.Enabled = true;
        s.AccentColor = "#3DDC84";
        Assert.Equal(new[] { "#3DDC84" }, AccentColors.Stops(s, "#FF72BE"));
    }

    [Fact]
    public void Palette_WechseltMitDenFarben_UndWaehltLesbareSchrift()
    {
        var neon = AccentColors.PaletteOf(new[] { "#FC466B", "#3F5EFB" });
        var glut = AccentColors.PaletteOf(new[] { "#200122", "#6F0000" });
        Assert.Equal(2, neon.Stops.Count);
        Assert.NotEqual(neon.Signature, glut.Signature);
        Assert.Equal(neon.Signature, AccentColors.PaletteOf(new[] { "#FC466B", "#3F5EFB" }).Signature);

        // Blau: weiße Schrift, Gelb: dunkle Schrift
        Assert.False(AccentColors.PaletteOf(new[] { "#3DA5FF" }).DarkText);
        Assert.True(AccentColors.PaletteOf(new[] { "#FFC83D" }).DarkText);
        Assert.False(glut.DarkText);

        // Knöpfe einfarbig: bunteste Farbe des Verlaufs, eine einzelne Farbe bleibt sie selbst
        Assert.Equal(AccentColors.ShadesOf("#6F0000"), glut.Main);
        Assert.Equal(AccentColors.ShadesOf("#3DA5FF"), AccentColors.PaletteOf(new[] { "#3DA5FF" }).Main);
    }

    [Fact]
    public void Akzentfarben_HinzufuegenUndEntfernen_BleibenGemerkt()
    {
        var s = new AppSettings();
        Assert.Equal(AccentColors.Choices, s.AccentChoiceList());

        // Eigene Farbe kommt hinten dazu, doppelt nicht
        s.AddAccentChoice("#12ab34");
        s.AddAccentChoice("#12AB34");
        Assert.Equal(AccentColors.Choices.Count + 1, s.AccentChoiceList().Count);
        Assert.Equal("#12AB34", s.AccentChoiceList()[^1]);

        // Übersteht Speichern/Laden (JSON)
        var json = System.Text.Json.JsonSerializer.Serialize(s);
        var loaded = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!;
        Assert.Equal(s.AccentChoiceList(), loaded.AccentChoiceList());

        // Entfernen; war es die gewählte Farbe, gilt wieder „passend zum Design“
        loaded.AccentColor = "#12AB34";
        Assert.True(loaded.RemoveAccentChoice("#12ab34"));
        Assert.DoesNotContain("#12AB34", loaded.AccentChoiceList());
        Assert.Equal(AccentColors.Auto, loaded.AccentColor);

        // Auch Standardfarben lassen sich entfernen, andere Auswahl bleibt dann stehen
        loaded.AccentColor = "#3DA5FF";
        Assert.True(loaded.RemoveAccentChoice("#FF4D5E"));
        Assert.Equal("#3DA5FF", loaded.AccentColor);
        Assert.Equal(AccentColors.Choices.Count - 1, loaded.AccentChoiceList().Count);

        loaded.ResetAccentChoices();
        Assert.Equal(AccentColors.Choices, loaded.AccentChoiceList());
    }
}
