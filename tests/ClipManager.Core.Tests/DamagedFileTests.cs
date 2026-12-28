using System.Diagnostics;
using ClipManager.Core.Library;
using ClipManager.Core.Recording;
using ClipManager.Core.Storage;
using ClipManager.Core.Updates;
using Microsoft.Data.Sqlite;

namespace ClipManager.Core.Tests;

/// <summary>Kaputte eigene Dateien, doppelt belegte Tasten und ein Clippy, das beim Update hängt.</summary>
public class DamagedFileTests
{
    private static readonly DateTime Now = new(2026, 12, 28, 13, 45, 0);

    [Fact]
    public void Library_Damaged_IsPutAsideAndStartsEmpty()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "library.db");
        var old = new string('x', 5000);
        File.WriteAllText(path, old);

        var (db, damaged) = LibraryDb.OpenOrStartOver(path, Now);

        Assert.Equal(Path.Combine(dir.Path, "library (kaputt 2026-12-28 13.45.00).db"), damaged);
        Assert.Equal(old, File.ReadAllText(damaged!));
        db.SetFavorite("/a.mp4", true);
        Assert.Single(db.GetFavorites());
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void Library_Healthy_KeepsEverything()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "library.db");
        new LibraryDb(path).SetFavorite("/a.mp4", true);

        var (db, damaged) = LibraryDb.OpenOrStartOver(path, Now);

        Assert.Null(damaged);
        Assert.Single(db.GetFavorites());
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void Library_OnlyLocked_IsNotTouched()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "library.db");
        Directory.CreateDirectory(path); // Lässt sich nicht öffnen, ist aber nicht kaputt
        Assert.Throws<SqliteException>(() => LibraryDb.OpenOrStartOver(path, Now));
        Assert.True(Directory.Exists(path));
        Assert.Single(Directory.GetFileSystemEntries(dir.Path));
    }

    [Fact]
    public void PutAside_NeverOverwritesAnEarlierOne()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "a.json");
        File.WriteAllText(path, "eins");
        var first = DamagedFile.PutAside(path, Now);
        File.WriteAllText(path, "zwei");
        File.WriteAllText(path + "-wal", "dazu");
        var second = DamagedFile.PutAside(path, Now, "-journal", "-wal");
        Assert.Equal("dazu", File.ReadAllText(second + "-wal"));
        Assert.Equal("eins", File.ReadAllText(first));
        Assert.Equal("zwei", File.ReadAllText(second));
        Assert.EndsWith("13.45.00, 2).json", second);
    }

    [Theory]
    [InlineData("{ kaputt")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{ "clip": 5 }""")]
    public void Recording_Damaged_IsPutAside(string content)
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "aufnahme.json");
        File.WriteAllText(path, content);
        var damaged = RecordingConfig.PutAsideIfDamaged(path, Now);
        Assert.Equal(content, File.ReadAllText(damaged!));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Recording_HealthyOrMissing_Stays()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "aufnahme.json");
        Assert.Null(RecordingConfig.PutAsideIfDamaged(path, Now));
        new RecordingConfig().Save(path);
        Assert.Null(RecordingConfig.PutAsideIfDamaged(path, Now));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Hotkeys_SameKeyForBoth_StaysOnlyOnClip()
    {
        var config = new RecordingConfig();
        config.Hotkeys.Clip = new() { Key = "OBS_KEY_F9", Ctrl = true, Label = "F9" };
        config.Hotkeys.Pause = new() { Key = "OBS_KEY_F9", Ctrl = true };
        var again = config.Copy();
        Assert.NotNull(again.Hotkeys.Clip);
        Assert.Null(again.Hotkeys.Pause);

        config.Hotkeys.Pause.Ctrl = false; // F9 und Strg + F9 sind zwei verschiedene
        Assert.NotNull(config.Copy().Hotkeys.Pause);
    }

    [Fact]
    public void Hotkeys_ClipKeyFromObs_WinsOverOwnPauseKey()
    {
        var before = new RecordingConfig();
        before.Hotkeys.Pause = new() { Key = "OBS_KEY_F9" };
        var imported = new RecordingConfig();
        imported.Hotkeys.Clip = new() { Key = "OBS_KEY_F9" };
        Assert.Null(imported.KeepFrom(before).Hotkeys.Pause);
    }

    /// <summary>Lässt das echte Skript gegen ein Programm laufen, das nicht von selbst aufhört.</summary>
    [Fact]
    public void Update_HangingClippy_IsEndedButNothingElse()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDir();
        using var hanging = Start("ping.exe", "-n 90 127.0.0.1");
        using var other = Start("ping.exe", "-n 90 127.0.0.1");
        try
        {
            // Falscher Name: Die Nummer gehört inzwischen einem anderen Programm
            Run(dir.Path, UpdateScript.BuildSetup(other.Id, @"C:\gibt-es-nicht.exe", "ClipManager.exe", 1));
            Assert.False(other.HasExited);

            Run(dir.Path, UpdateScript.BuildSetup(hanging.Id, @"C:\gibt-es-nicht.exe", "ping.exe", 1));
            Assert.True(hanging.WaitForExit(2000));
            Assert.False(other.HasExited);
        }
        finally
        {
            foreach (var p in new[] { hanging, other }.Where(p => !p.HasExited))
            {
                p.Kill();
            }
        }
    }

    private static Process Start(string exe, string arguments) =>
        Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false, CreateNoWindow = true })!;

    private static void Run(string folder, string script)
    {
        var file = Path.Combine(folder, "update.cmd");
        File.WriteAllText(file, script);
        using var cmd = Start("cmd.exe", $"/c \"\"{file}\"\"");
        Assert.True(cmd.WaitForExit(30000), "Das Skript wartet immer noch");
    }
}
