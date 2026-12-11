using ClipManager.Core.Settings;
using ClipManager.Core.Updates;

namespace ClipManager.Core.Tests;

/// <summary>Wechsel auf eine ältere Version und wieder zurück.</summary>
public class VersionChangeTests
{
    [Fact]
    public void FillMissing_ErgaenztNurFehlendes_AuchInUnterobjekten()
    {
        var merged = SettingsStore.FillMissing(
            """{ "A": 1, "Obj": { "X": 1 } }""",
            """{ "A": 2, "B": 3, "Obj": { "X": 9, "Y": 4 } }""");
        var node = System.Text.Json.Nodes.JsonNode.Parse(merged)!;
        Assert.Equal(1, (int)node["A"]!);
        Assert.Equal(3, (int)node["B"]!);
        Assert.Equal(1, (int)node["Obj"]!["X"]!);
        Assert.Equal(4, (int)node["Obj"]!["Y"]!);
    }

    [Fact]
    public void FillMissing_KaputtesJson_BleibtUnveraendert() =>
        Assert.Equal("{ kaputt", SettingsStore.FillMissing("{ kaputt", """{ "A": 1 }"""));

    [Fact]
    public void Load_HoltEinstellungenZurueck_DieEineAlteVersionWeggelassenHat()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "settings.json");
        var store = new SettingsStore(path);
        var before = new AppSettings { BetaUpdates = true, AccentColor = "#FF0000" };
        store.Save(before);
        store.BackupForVersionChange();

        // Ältere Version hat gespeichert und kannte BetaUpdates/AccentColor nicht
        File.WriteAllText(path, """{ "Version": 1, "Tier": "Nitro" }""");

        var loaded = new SettingsStore(path).Load();
        Assert.True(loaded.BetaUpdates);
        Assert.Equal("#FF0000", loaded.AccentColor);
        Assert.Equal(DiscordTier.Nitro, loaded.Tier);              // Änderung der alten Version bleibt
        Assert.False(File.Exists(store.VersionChangeBackupPath));   // alles bekannt → Sicherung weg
        Assert.Contains("AccentColor", File.ReadAllText(path));
    }

    [Fact]
    public void Load_SicherungBleibt_WennDieseVersionNichtAllesKennt()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "settings.json");
        var store = new SettingsStore(path);
        File.WriteAllText(path, """{ "Version": 1 }""");
        File.WriteAllText(store.VersionChangeBackupPath, """{ "Version": 1, "AusDerZukunft": true }""");

        store.Load();
        Assert.True(File.Exists(store.VersionChangeBackupPath));
    }

    [Fact]
    public void BackupForVersionChange_ZweimalZurueck_BehaeltAlteSicherung()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "settings.json");
        var store = new SettingsStore(path);
        File.WriteAllText(path, """{ "Version": 1, "Neu": 5 }""");
        store.BackupForVersionChange();
        File.WriteAllText(path, """{ "Version": 1 }""");   // ältere Version hat „Neu“ weggelassen
        store.BackupForVersionChange();                    // nochmal weiter zurück

        Assert.Contains("\"Neu\"", File.ReadAllText(store.VersionChangeBackupPath));
    }

    [Fact]
    public void InstallChoices_NeuesteZuerst_BetaNurWennGewuenscht()
    {
        var releases = new[]
        {
            new ReleaseInfo(new Version(0, 150, 0), "v0.150.0", "z", null, 0),
            new ReleaseInfo(new Version(0, 154, 0), "v0.154.0-beta", "z", null, 0, IsBeta: true),
            new ReleaseInfo(new Version(0, 151, 0), "v0.151.0", "z", null, 0),
            new ReleaseInfo(new Version(0, 151, 0), "v0.151.0-beta", "z", null, 0, IsBeta: true),
        };

        Assert.Equal(new[] { "v0.151.0", "v0.150.0" }, UpdateChecker.InstallChoices(releases, false).Select(r => r.Tag));
        Assert.Equal(new[] { "v0.154.0-beta", "v0.151.0", "v0.150.0" }, UpdateChecker.InstallChoices(releases, true).Select(r => r.Tag));
    }
}
