using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClipManager.Core.Library;
using ClipManager.Editor;
public static class P
{
    const BindingFlags B = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static object? Get(object o, string n) => o.GetType().GetField(n, B)?.GetValue(o);
    static void Call(object o, string n, params object[] a) => o.GetType().GetMethod(n, B)!.Invoke(o, a);

    // Echtes Clippy starten, Clip im Editor oeffnen, bis zum Ende laufen lassen und immer wieder auf Play.
    [STAThread]
    public static void Main(string[] a)
    {
        if (a[1] == "roh") { Roh(a[0]).GetAwaiter().GetResult(); return; }
        Assembly.SetEntryAssembly(Assembly.Load("ClipManager"));
        Start(a);
    }

    static async Task Roh(string file)
    {
        var ff = Environment.GetEnvironmentVariable("PATH")!.Split(';').Select(d => Path.Combine(d, "ffmpeg.exe")).First(File.Exists);
        await RohTest.Run(ff, file);
    }

    static void Start(string[] a)
    {
        var app = new ClipManager.App();
        app.InitializeComponent();
        var clock = Stopwatch.StartNew();
        void Say(string s) => Console.WriteLine($"ERG {clock.Elapsed.TotalSeconds,6:F2} {s}");
        var once = false;
        app.Startup += (_, _) => { };
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        t.Tick += async (_, _) =>
        {
            if (once || app.MainWindow is not ClipManager.MainWindow { IsLoaded: true } w) return;
            once = true;
            try { await Run(w, a[0], a[1], Say); } catch (Exception e) { Say("Exception " + e); }
            Environment.Exit(0);
        };
        t.Start();
        app.Run();
    }

    static async Task Run(ClipManager.MainWindow w, string file, string mode, Action<string> say)
    {
        var fi = new FileInfo(file);
        var ctor = typeof(ClipFile).GetConstructors()[0];
        w.OpenEditor((ClipFile)ctor.Invoke(ctor.GetParameters().Select(p =>
            p.ParameterType == typeof(string) ? (object)(p.Name!.Contains("ame") ? fi.Name : fi.FullName)
            : p.ParameterType == typeof(long) ? fi.Length : p.ParameterType == typeof(DateTime) ? fi.LastWriteTimeUtc : null!).ToArray()), null);
        await Task.Delay(300);
        var ed = (EditorView)Get(w, "_editor")!;
        var player = (MediaElement)Get(ed, "Player")!; var picture = (FrameworkElement?)Get(ed, "VideoPicture") ?? player; var tempo = (FrameworkElement?)Get(ed, "TempoPicture") ?? new Border { Visibility = Visibility.Collapsed };
        player.MediaFailed += (_, e) => say("AUSFALL: " + e.ErrorException?.Message);
        player.MediaEnded += (_, _) => say($"MediaEnded bei Player {player.Position.TotalSeconds:F2}");
        for (var i = 0; i < 150 && !(bool)Get(ed, "_playing")!; i++) await Task.Delay(100);
        say($"laeuft, Laenge {ed.Duration?.TotalSeconds:F2}, Ton aus Spuren: {Get(ed, "_audio") != null}");
        var tl = (ClipManager.Core.Editing.EditTimeline)Get(ed, "_timeline")!;
        double Pos() => ((TimeSpan)typeof(EditorView).GetProperty("Position", B)!.GetValue(ed)!).TotalSeconds;
        // Bildnummer steht als 12 helle/dunkle Streifen im Bild
        int Shown()
        {
            var v = new System.Windows.Media.DrawingVisual();
            using (var dc = v.RenderOpen()) dc.DrawRectangle(new System.Windows.Media.VisualBrush(picture) { Stretch = System.Windows.Media.Stretch.Fill }, null, new Rect(0, 0, 120, 10));
            var r = new System.Windows.Media.Imaging.RenderTargetBitmap(120, 10, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            r.Render(v);
            var px = new byte[120 * 10 * 4]; r.CopyPixels(px, 480, 0);
            var n = 0; for (var b = 0; b < 12; b++) if (px[5 * 480 + (b * 10 + 5) * 4 + 1] > 128) n |= 1 << b;
            return n;
        }
        var (from, to, speed) = new[] { (20.0, 23.0, .75), (36.3, 39.3, .75), (20.0, 24.0, .5), (20.0, 22.0, .25), (20.0, 26.0, 2.0) }[int.Parse(mode)];
        foreach (var lead in new[] { 0.03, 3.0 })
        {
            Call(ed, "SetPlaying", false); await Task.Delay(400);
            foreach (var s in tl.Speeds.ToList()) tl.RemoveSpeedAt(s.Range.Start + TimeSpan.FromMilliseconds(100));
            tl.SetSpeedRange(TimeSpan.FromSeconds(from), TimeSpan.FromSeconds(to), speed);
            Call(ed, "Seek", TimeSpan.FromSeconds(from - lead)); await Task.Delay(1500);
            Call(ed, "TogglePlay");
            var sw = Stopwatch.StartNew(); var lines = new List<string>(); int last = -1, neu = 0; double drin = 0, vor = 0; double since = 0, worst = 0, worstAt = 0, off = 0, next = 0; var set = 0; var cover = false; var swaps = ""; double inside = 0; var ratio = player.SpeedRatio;
            while (sw.Elapsed.TotalSeconds < 20 && (bool)Get(ed, "_playing")!)
            {
                await Task.Delay(20);
                var t = sw.Elapsed.TotalSeconds; var p = Pos(); var n = Shown();
                if (p > to + 3) break;
                if (tempo.IsVisible != cover) { cover = tempo.IsVisible; swaps += $" {(cover ? "FFmpeg" : "Player")}@{p:F2}"; }
                if (player.SpeedRatio != ratio) { ratio = player.SpeedRatio; set++; }
                if (p >= from && p < to) { drin += t - vor; if (n != last) neu++; } vor = t; if (n != last) { last = n; since = t; }
                if (t - since > worst) { worst = t - since; worstAt = p; }
                if (p >= from && t - since > inside) inside = t - since;
                if (t > 1 && p >= from + .1) off = Math.Max(off, Math.Abs(p - n / 60.0));
                if (t >= next) { next = t + .15; lines.Add($"{t:F2}: Ton {p:F2} Player {player.Position.TotalSeconds:F2} Bild {n / 60.0:F2} x{player.SpeedRatio:F3} f{Get(ed, "_syncFactor")}"); }
            }
            say($"{from}-{to} {speed}x Vorlauf {lead}: STANDBILD ab Stelle {inside:F2}s (gesamt {worst:F2}s bei {worstAt:F2}){swaps}, Bilder/s {neu / Math.Max(.1, drin):F0}, Bild/Ton max {off:F2}, Tempo umgestellt {set}x, Dauer {sw.Elapsed.TotalSeconds:F1}");
            foreach (var l in lines) say("   " + l);
        }
        // Mitten in die laufende Stelle klicken: wie lange, bis das richtige Bild da ist und laeuft
        Call(ed, "SetPlaying", false); Call(ed, "Seek", TimeSpan.FromSeconds(from)); await Task.Delay(2500); Call(ed, "TogglePlay"); await Task.Delay(1200);
        foreach (var to2 in new[] { .3, 1.2, .6, 1.5, 0, .9, .1, 1.0 })
        {
            Call(ed, "Seek", TimeSpan.FromSeconds(from + to2));
            var sw = Stopwatch.StartNew(); double? good = null; int last = -1, neu = 0;
            while (sw.ElapsedMilliseconds < 1300)
            {
                await Task.Delay(10);
                var p = Pos(); var n = Shown();
                if (n != last) { neu++; last = n; }
                if (good is null && tempo.IsVisible && Math.Abs(p - n / 60.0) < .1) good = sw.Elapsed.TotalMilliseconds;
            }
            say($"Sprung auf {from + to2:F1}: STANDBILD {(good is { } g ? $"{g:F0} ms" : "nie")} bis zum richtigen Bild, {neu} Bilder in 1,3 s");
        }
        say("fertig");
    }
}
// 1798535682
