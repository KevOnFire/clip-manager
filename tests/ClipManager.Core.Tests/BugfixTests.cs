using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Library;
using ClipManager.Core.Media;
using ClipManager.Core.Storage;

namespace ClipManager.Core.Tests;

/// <summary>Fehler aus der Komplett-Prüfung vom 25.12.2026, damit sie nicht wiederkommen.</summary>
public class BugfixTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    private static FfmpegPaths? Ffmpeg() =>
        FfmpegLocator.Locate(null, Environment.GetEnvironmentVariable("CLIPMANAGER_FFMPEG_DIR") ?? "-", Environment.GetEnvironmentVariable("PATH"));

    private static async Task MakeAsync(string ffmpeg, params string[] args)
    {
        var made = await new ProcessRunner().RunAsync(ffmpeg, new[] { "-hide_banner", "-loglevel", "error" }.Concat(args).ToList(), S(60));
        Assert.True(made.ExitCode == 0, made.StdErr);
    }

    [Theory]
    [InlineData("/R/a.mp4")]
    [InlineData("/R/A.mp4")]
    public void Umbenennen_GleicherName_BehaeltAlles(string newPath)
    {
        using var dir = new TempDir();
        var db = new LibraryDb(Path.Combine(dir.Path, "library.db"));
        const string old = "/R/a.mp4";
        db.SetFavorite(old, true);
        db.SaveEdit(old, new ClipEditState { In = 1, Out = 9 });
        db.SetDisplayName(old, "Ace");
        db.SetHidden(new[] { old }, true);
        db.SetGame(new[] { old }, "Valorant");

        db.MovePath(old, newPath);

        Assert.Equal(new[] { newPath }, db.GetFavorites());
        Assert.Equal(1, db.GetEdit(newPath)!.In);
        Assert.Equal("Ace", db.GetDisplayName(newPath));
        Assert.Contains(newPath, db.GetHidden());
        Assert.Equal("Valorant", db.GetGames()[newPath]);
    }

    [Fact]
    public void Schneiden_LaesstDenClipNieLeer()
    {
        var t = new EditTimeline(S(30));
        Assert.True(t.RemoveRange(S(10), S(20)));

        // Anfang in die Lücke geht, solange dahinter noch etwas kommt
        Assert.True(t.SetIn(S(12)));
        Assert.False(t.SetOut(S(18)));
        Assert.True(t.Undo());
        Assert.True(t.SetOut(S(18)));
        Assert.False(t.SetIn(S(12)));
        Assert.True(t.Undo());

        Assert.True(t.KeepOnly(S(12), S(18)));
        Assert.Equal(new[] { new TimeRange(S(12), S(18)) }, t.KeptRanges);
        Assert.True(t.Undo());
        Assert.Equal(2, t.KeptRanges.Count);
    }

    [Fact]
    public void RandZiehen_LaesstDenClipNieLeer()
    {
        var t = new EditTimeline(S(10));
        Assert.True(t.SetIn(S(5)));
        Assert.True(t.RemoveRange(S(6), S(10)));
        Assert.Equal(S(6), t.MoveSplit(S(6), S(3)));
        Assert.Equal(new[] { new TimeRange(S(5), S(6)) }, t.KeptRanges);
        Assert.Equal(S(7), t.MoveSplit(S(6), S(7)));
        Assert.Equal(new[] { new TimeRange(S(5), S(7)) }, t.KeptRanges);
    }

    [Fact]
    public void Einstellungen_VergessenVersehentlichEingeschaltetenMix()
    {
        var settings = new ClipManager.Core.Settings.AppSettings { Version = 1, TrackEnabledByDefault = { [0] = true } };
        ClipManager.Core.Settings.SettingsStore.Migrate(settings, "\"Version\"");
        Assert.Equal(new[] { 1, 2 }, settings.EnabledTracksFor(3).OrderBy(i => i));

        // Vom Assistenten oder von Hand festgelegt: bleibt
        var chosen = new ClipManager.Core.Settings.AppSettings { Version = 1, TrackEnabledByDefault = { [0] = true, [1] = false } };
        ClipManager.Core.Settings.SettingsStore.Migrate(chosen, "\"Version\"");
        Assert.Equal(2, chosen.TrackEnabledByDefault.Count);
    }

    [Fact]
    public void Rausschneiden_NimmtWinzigenRestAmRandMit()
    {
        var end = new EditTimeline(S(30));
        Assert.True(end.RemoveRange(S(20), S(29.95)));
        Assert.Equal(new[] { new TimeRange(S(0), S(20)) }, end.KeptRanges);

        var start = new EditTimeline(S(30));
        Assert.True(start.RemoveRange(S(0.05), S(10)));
        Assert.Equal(new[] { new TimeRange(S(10), S(30)) }, start.KeptRanges);

        // Alles rausschneiden geht weiter nicht
        Assert.False(new EditTimeline(S(30)).RemoveRange(S(0.05), S(29.95)));
    }

    [Fact]
    public void Rueckgaengig_GiltWiederAlsUngeschnitten()
    {
        for (var i = 0; i < 2000; i++)
        {
            var t = new EditTimeline(TimeSpan.FromTicks(300_000_000 + i * 12_347L));
            Assert.True(t.SetIn(S(3)));
            Assert.True(t.Undo());
            Assert.False(t.IsEdited, $"Länge {t.Duration}");
        }
    }

    [Fact]
    public void Aufraeumen_LaesstGeradeErzeugteSpurenLiegen()
    {
        using var dir = new TempDir();
        var old = dir.File("alt.wav", DateTime.UtcNow.AddHours(-1), 100);
        var fresh = dir.File("neu.wav", bytes: 500);

        CacheFolder.TrimToSize(dir.Path, 200, new[] { fresh });

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public async Task Tonspuren_AbbruchRaeumtAufUndWirftNicht()
    {
        using var dir = new TempDir();
        var cache = new AudioTrackCache(dir.Path, new HangingRunner());
        var clip = new ClipFile("/R/lang.mp4", "/R", 1, DateTime.UtcNow);
        using var cts = new CancellationTokenSource(50);

        Assert.Null(await cache.GetOrCreateAsync("ffmpeg", clip, 2, cts.Token));
        Assert.Empty(Directory.GetFiles(dir.Path));
        Assert.True(AudioTrackCache.TimeoutFor(20_000_000_000) > TimeSpan.FromMinutes(20));
    }

    /// <summary>150 Punkte (30 s KI-Verfolgen): Standbild und Export brachen vorher ab.</summary>
    [Fact]
    public async Task VieleZoomPunkte_GehenInExportUndStandbild()
    {
        if (Ffmpeg() is not { } ffmpeg)
        {
            return;
        }

        using var dir = new TempDir();
        var clip = Path.Combine(dir.Path, "clip.mp4");
        await MakeAsync(ffmpeg.Ffmpeg, "-f", "lavfi", "-i", "testsrc2=s=160x90:r=10:d=31", "-c:v", "mpeg4", "-y", clip);
        var key = new ZoomKey
        {
            Time = 0.2,
            Zoom = 2,
            Transition = 0.3,
            Advanced = true,
            Points = Enumerable.Range(0, 150).Select(i => new ZoomPoint(0.5 + i * 0.2, 0.5 + 0.2 * Math.Sin(i), 0.5 + 0.2 * Math.Cos(i), 2)).ToList(),
        };
        var plan = new ExportPlan(500, 96, 90, 10, long.MaxValue, false);
        var output = Path.Combine(dir.Path, "aus.mp4");
        var args = ExportCommand.Build(clip, output, new[] { new TimeRange(S(0), S(31)) }, Array.Empty<TrackEdit>(), plan, VideoEncoder.Cpu, 90, 10, zooms: new[] { key }, sourceWidth: 160);
        Assert.True(LongFilter.IsTooLong(args));

        var (exit, error) = await Exporter.RunFfmpegAsync(ffmpeg.Ffmpeg, args, S(31), null, CancellationToken.None);
        Assert.True(exit == 0, error);
        Assert.True(new FileInfo(output).Length > 1000);

        var still = await new StillExporter(new ProcessRunner()).RunAsync(
            new StillRequest(ffmpeg.Ffmpeg, clip, Path.Combine(dir.Path, "bild.png"), S(15), 10, 160, 90, Zooms: new[] { key }), CancellationToken.None);
        Assert.True(still.Success, still.Error);
    }

    /// <summary>Windows erlaubt 32.767 Zeichen: lange Filter gehen über eine Datei, kurze wie bisher.</summary>
    [Fact]
    public async Task LangerFilter_KommtAusEinerDatei()
    {
        var calls = new List<IReadOnlyList<string>>();
        string? seen = null;
        var filter = new string('x', 40_000);

        await LongFilter.RunAsync(
            new[] { "-i", "a", "-filter_complex", filter, "-y", "b" },
            args =>
            {
                calls.Add(args);
                seen = File.ReadAllText(args[3]);
                // Erst so tun, als wäre es ein altes FFmpeg
                return Task.FromResult(calls.Count == 1 ? (1, "Unrecognized option '/filter_complex'.") : (0, ""));
            },
            r => r);

        Assert.Equal(new[] { "-/filter_complex", "-filter_complex_script" }, calls.Select(c => c[2]));
        Assert.All(calls, c => Assert.True(c.Sum(a => a.Length) < 1000));
        Assert.Equal(filter, seen);
        Assert.False(File.Exists(calls[0][3]));

        calls.Clear();
        await LongFilter.RunAsync(new[] { "-filter_complex", "null" }, a => { calls.Add(a); return Task.FromResult((0, "")); }, r => r);
        Assert.Equal("null", calls.Single()[1]);
    }

    /// <summary>Ton beginnt 1 s nach dem Bild, der Piep kommt bei 3 s: Vorschau und Export müssen ihn dort lassen.</summary>
    [Fact]
    public async Task SpaeterBeginnenderTon_BleibtAnSeinerStelle()
    {
        if (Ffmpeg() is not { } ffmpeg)
        {
            return;
        }

        using var dir = new TempDir();
        var clip = Path.Combine(dir.Path, "clip.mp4");
        await MakeAsync(
            ffmpeg.Ffmpeg,
            "-f", "lavfi", "-i", "testsrc2=s=160x90:r=30:d=5",
            "-itsoffset", "1", "-f", "lavfi", "-i", "aevalsrc='if(gte(t,2),0.5*sin(2*PI*440*t),0)':s=48000:d=4",
            "-map", "0:v", "-map", "1:a", "-c:v", "mpeg4", "-c:a", "aac", "-y", clip);

        var info = new FileInfo(clip);
        var wavs = await new AudioTrackCache(Path.Combine(dir.Path, "wav"), new ProcessRunner())
            .GetOrCreateAsync(ffmpeg.Ffmpeg, new ClipFile(clip, dir.Path, info.Length, info.LastWriteTimeUtc), 1);
        Assert.InRange(FirstSound(wavs![0]), 2.95, 3.05);

        var plan = new ExportPlan(500, 128, 90, 30, long.MaxValue, false);
        foreach (var (from, expected) in new[] { (0.0, 3.0), (0.5, 2.5), (2.0, 1.0) })
        {
            var output = Path.Combine(dir.Path, "aus.mp4");
            var args = ExportCommand.Build(clip, output, new[] { new TimeRange(S(from), S(5)) }, ExportPlanner.DefaultMix(1), plan, VideoEncoder.Cpu, 90, 30);
            var (exit, error) = await Exporter.RunFfmpegAsync(ffmpeg.Ffmpeg, args, S(5), null, CancellationToken.None);
            Assert.True(exit == 0, error);
            var wav = Path.Combine(dir.Path, "aus.wav");
            await MakeAsync(ffmpeg.Ffmpeg, "-i", output, "-ac", "2", "-ar", "48000", "-c:a", "pcm_s16le", "-y", wav);
            Assert.InRange(FirstSound(wav), expected - 0.05, expected + 0.05);
        }
    }

    private static double FirstSound(string wav)
    {
        var data = File.ReadAllBytes(wav);
        for (var i = 100; i + 1 < data.Length; i += 2)
        {
            if (Math.Abs((int)BitConverter.ToInt16(data, i)) > 3000)
            {
                return (i - 44) / 4 / 48000.0;
            }
        }

        return -1;
    }

    /// <summary>Ein FFmpeg, das nie fertig wird und eine halbe Datei hinterlässt.</summary>
    private sealed class HangingRunner : IProcessRunner
    {
        public async Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            foreach (var output in arguments.Where(a => a.EndsWith(".wav", StringComparison.Ordinal)))
            {
                await File.WriteAllTextAsync(output, "halb", CancellationToken.None);
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new ProcessResult(0, "", "");
        }
    }
}
