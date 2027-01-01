using ClipManager.Core.Obs;
using ClipManager.Core.Toast;

namespace ClipManager.Core.Tests;

/// <summary>„Recording: Spiel“ beim Spielstart: Einstellungen, Designs und der Teil des OBS-Skripts, der den Start erkennt.</summary>
public partial class ToastEdgeTests
{
    private const string Valorant = """captures = { { hooked = true, audio = true, exe = "VALORANT-Win64-Shipping.exe", title = "VALORANT  " } }""";

    private static void StartsAre(string scenario, params string[] games)
    {
        if (RunLua(Valorant + "\n" + scenario) is { } r)
        {
            Assert.Equal(games, r.Signals.Where(s => s.Event == ToastSignal.Start).Select(s => s.Game));
        }
    }

    [Fact]
    public void Lua_Start_ComesOnce_WithNameAndExactTitle()
    {
        if (RunLua(Valorant + "\nwatch(60)") is not { } r)
        {
            return;
        }

        Assert.Equal([new ToastSignal(ToastSignal.Start, "Valorant", "VALORANT  ")], r.Signals);
        Assert.True(GameAudioStatus.Parse(r.Status, DateTimeOffset.FromUnixTimeSeconds(1800000060)).CanSignalStart);
    }

    [Fact]
    public void Lua_Start_WaitsAMoment() => StartsAre("watch(3)");

    [Fact]
    public void Lua_Start_TabbingOutAndIn_IsQuiet() => StartsAre("""
        watch(10)
        for _ = 1, 3 do
            captures[1].hooked = false
            watch(20)
            captures[1].hooked = true
            watch(10)
        end
        """, "Valorant");

    /// <summary>„Beliebige Vollbildanwendung“ springt beim Tabben auf ein anderes Programm und zurück.</summary>
    [Fact]
    public void Lua_Start_SwitchingBetweenTwoGames_EachOnce() => StartsAre("""
        local a = captures
        local b = { { hooked = true, audio = true, exe = "RustClient.exe", title = "Rust" } }
        watch(10)
        captures, pid = b, 200
        watch(10)
        captures, pid = a, 100
        watch(10)
        captures, pid = b, 200
        watch(10)
        """, "Valorant", "Rust");

    [Fact]
    public void Lua_Start_GameRestarted_ComesAgain_ClosingIsQuiet() => StartsAre("""
        watch(10)
        captures = {}
        watch(10)
        captures, pid = { { hooked = true, audio = true, exe = "VALORANT-Win64-Shipping.exe", title = "VALORANT  " } }, 101
        watch(10)
        captures = {}
        watch(60)
        """, "Valorant", "Valorant");

    [Fact]
    public void Lua_Start_OnlyWhileRecording() => StartsAre("recording = false watch(60)");

    [Fact]
    public void Lua_Start_RecordingBeginsLater_ComesThen() => StartsAre("recording = false watch(60) recording = true watch(1)", "Valorant");

    /// <summary>Aufnahme zwischendurch aus und an: Man ist nicht neu ins Spiel gegangen.</summary>
    [Fact]
    public void Lua_Start_RecordingToggled_SameGame_IsQuiet() => StartsAre("watch(5) recording = false watch(5) recording = true watch(5)", "Valorant");

    /// <summary>Fenster nicht zu finden: kurze Pause = Tabben, lange Pause = neu gestartet.</summary>
    [Theory]
    [InlineData(100, 1)]
    [InlineData(700, 2)]
    public void Lua_Start_ProcessUnknown(int pause, int times) => StartsAre($$"""
        pid = 0
        watch(10)
        captures[1].hooked = false
        watch({{pause}})
        captures[1].hooked = true
        watch(10)
        """, Enumerable.Repeat("Valorant", times).ToArray());

    /// <summary>OBS kennt nur den Titel vom Einhaken. Ändert das Spiel ihn, bevor aufgenommen wird, muss ein Neustart trotzdem auffallen.</summary>
    [Fact]
    public void Lua_Start_TitleChangesLater_RestartIsSeen() => StartsAre("""
        recording = false
        watch(1)
        window_title = "VALORANT 60 FPS"
        watch(20)
        recording = true
        watch(10)
        captures[1].hooked = false
        watch(20)
        captures[1].hooked, pid, window_title = true, 200, nil
        watch(10)
        """, "Valorant", "Valorant");

    [Fact]
    public void Lua_Start_ClippyItself_IsNoGame() => StartsAre("""captures[1].exe = "ClipManager.exe" watch(10)""");

    /// <summary>Wechselt das Spiel in der Wartezeit (Starter, dann das Spiel), zählen die 3 s für das neue von vorn.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(4, "Rust")]
    public void Lua_Start_GameChangesWhileWaiting(int seconds, params string[] games) => StartsAre($$"""
        watch(3)
        captures, pid = { { hooked = true, audio = true, exe = "RustClient.exe", title = "Rust" } }, 200
        watch({{seconds}})
        """, games);

    /// <summary>OBS bekommt das Spiel nie länger als 2 s zu fassen: Die Zeiten zählen nicht zusammen.</summary>
    [Fact]
    public void Lua_Start_FlickeringCapture_IsQuiet() => StartsAre("""
        for _ = 1, 10 do
            captures[1].hooked = true
            watch(3)
            captures[1].hooked = false
            watch(1)
        end
        """);

    /// <summary>Mini-Programm kommt erst mitten im Spiel dazu: nicht verspätet melden, das nächste Spiel aber schon.</summary>
    [Fact]
    public void Lua_Start_MiniStartsLater_OnlyNextGame() => StartsAre("""
        mini = false
        watch(10)
        mini = true
        watch(60)
        captures, pid = { { hooked = true, audio = true, exe = "RustClient.exe", title = "Rust" } }, 200
        watch(10)
        """, "Rust");

    [Fact]
    public void Lua_Start_UnloadWhileWaiting_IsQuiet() => StartsAre("""
        watch(3)
        script_unload()
        assert(#timers == 0, "Takt läuft weiter")
        """);

    /// <summary>Clip in der Wartezeit und danach: Der Start kommt trotzdem genau einmal, mit demselben Namen (Umlaute, gekürzt ohne halbes Zeichen).</summary>
    [Fact]
    public void Lua_Start_AndClips_SameNameWithUmlauts()
    {
        const string title = "Größenwahn™: Üble Mächte über Köln Überall";
        if (RunLua($$"""
            captures = { { hooked = true, audio = true, exe = "Größe.exe", title = "{{title}}" } }
            watch(3)
            save("F:/Replay 2026-12-22 18-52-03.mp4")
            watch(5)
            save("F:/Replay 2026-12-22 18-52-08.mp4")
            """) is not { } r)
        {
            return;
        }

        Assert.Equal([ToastSignal.Clip, ToastSignal.Start, ToastSignal.Clip], r.Signals.Select(s => s.Event));
        Assert.All(r.Signals, s => Assert.Equal(("Größenwahn Üble Mächte über Köln", title), (s.Game, s.Title)));
    }

    /// <summary>Beide Prüfungen laufen nebeneinander, wie in OBS: Spielstart stört das Zählen beim stillen Mikro nicht.</summary>
    [Fact]
    public void Lua_Start_BesideSilentMic()
    {
        if (RunLua(Valorant + """

            mics = { { name = "M" } }
            for _ = 1, 20 do
                watch(1)
                seconds(1, 0)
            end
            """) is not { } r)
        {
            return;
        }

        Assert.Equal([(ToastSignal.Start, 0), (ToastSignal.MicSilent, 10), (ToastSignal.MicSilent, 20)], r.Signals.Select(s => (s.Event, s.Seconds)));
    }

    // ---------- Einstellungen ----------

    [Fact]
    public void Start_Config_OffByDefault_AndRoundTrip()
    {
        var c = ToastConfig.Parse("an=1");
        Assert.Equal((false, "Recording", "recneon", 3.4), (c.StartEnabled, c.StartText, c.StartLook.Design, c.StartLook.Duration));
        Assert.Equal(ToastBox.Default, c.StartBox());

        var look = new ToastLook("recmodul", 0.25, 1, 10, "DISPLAY2", 5, 150, 1.5, 70, "#112233");
        var back = ToastConfig.Parse(new ToastConfig
        {
            StartEnabled = true, StartText = "Läuft", StartLook = look,
            StartBoxColor = "#000000", StartBoxOpacity = 40, StartTextColor = "#FFD257", StartDot = false, StartLogo = false,
        }.Serialize());
        Assert.Equal((true, "Läuft", look), (back.StartEnabled, back.StartText, back.StartLook));
        Assert.Equal(new ToastBox(0xFF000000, 0.4, 0xFFFFD257, false), back.StartBox());
        Assert.False(back.StartLogo);
        Assert.True(back.Active && !back.Enabled && !back.MicEnabled);
    }

    /// <summary>Clip und Mikro behalten ihre Werte, wenn am Spielstart etwas geändert wird.</summary>
    [Fact]
    public void Start_HasOwnSettings_IndependentOfClipAndMic()
    {
        var c = new ToastConfig { X = 0.2, Size = 150, Color = "#00FF00", Duration = 1, Design = "lade", Text = "Clip!", HideFromCapture = true };
        var look = c.ForStart();
        Assert.Equal(("recneon", "Recording", 1.0, 100.0, 0xFFFF2F3F, 0xFFFF7A4D),
            (look.Design, look.DisplayText, look.X, look.Size, look.Colors().A, look.Colors().B));
        Assert.True(look.HideFromCapture);

        (look.Design, look.X, look.Y, look.Margin, look.Monitor) = ("recpille", 0.5, 1, 10, "DISPLAY2");
        (look.Duration, look.Size, look.Tempo, look.Opacity, look.Color) = (6, 200, 1.5, 70, "#112233");
        c.SetStartLook(look);
        c = ToastConfig.Parse(c.Serialize());
        Assert.Equal((0.2, 150.0, 1.0, "lade", "#00FF00", "Clip!", "mikro", 1.0),
            (c.X, c.Size, c.Duration, c.Design, c.Color, c.Text, c.MicDesign, c.MicX));
        Assert.Equal(new ToastLook("recpille", 0.5, 1, 10, "DISPLAY2", 6, 200, 1.5, 70, "#112233"), c.StartLook);
        Assert.Equal(0xFF112233, c.ForStart().Colors().A);
    }

    /// <summary>Was man an einem Design ändert, lässt die anderen in Ruhe. Nur Platz und Monitor gelten für alle (Kev, 01.01.2027).</summary>
    [Fact]
    public void Start_EachDesign_HasOwnStyle()
    {
        var c = ToastConfig.Parse("start=1");
        c.PickStart("recfarbe");
        Assert.Equal(new ToastStartStyle(), c.StartStyle("recfarbe"));
        c.StartLook = c.StartLook with { X = 0.3, Size = 150, Opacity = 60, Color = "#112233" };
        (c.StartBoxOpacity, c.StartDot, c.StartLogo) = (30, false, false);
        var own = c.StartStyle("recfarbe");

        c = ToastConfig.Parse(c.Serialize());
        Assert.Equal(own, c.StartStyle("recfarbe"));
        Assert.All(ToastDesigns.Start.Where(d => d.Id != "recfarbe"), d => Assert.Equal(new ToastStartStyle(), c.StartStyle(d.Id)));

        // Nur für die Kachel angesehen: ändert nichts an der Auswahl
        Assert.Equal(100, c.ForStart("recpille").Size);
        Assert.Equal("recfarbe", c.StartLook.Design);

        c.PickStart("recpille");
        c.StartBoxOpacity = 80;
        c = ToastConfig.Parse(c.Serialize());
        Assert.Equal((0.3, 100.0, true), (c.StartLook.X, c.StartLook.Size, c.StartLogo));
        c.PickStart("recfarbe");
        Assert.Equal(own, c.StartStyle("recfarbe"));
        Assert.Equal(80, c.StartStyle("recpille").BoxOpacity);
    }

    /// <summary>Alte Datei, in der die Werte noch für alle galten: Sie bleiben, nur die zwei in Spielfarben fangen mit voller Deckkraft an.</summary>
    [Theory]
    [InlineData("recfarbe")]
    [InlineData("recpille")]
    public void Start_OldFile_KeepsValues_GameColorsOpaque(string chosen)
    {
        var c = ToastConfig.Parse($"startdesign={chosen}\nstartgroesse=130\nstartdeckkraft=70\nstartkastendeckkraft=40");
        foreach (var d in ToastDesigns.Start)
        {
            var s = c.StartStyle(d.Id);
            Assert.Equal(ToastDesigns.UsesGameColors(d.Id) ? (130.0, 100.0, -1.0) : (130, 70, 40), (s.Size, s.Opacity, s.BoxOpacity));
        }

        // Danach selbst durchsichtig gestellt: bleibt so
        c.PickStart("recgleiten");
        c.StartBoxOpacity = 50;
        Assert.Equal(0.5, ToastConfig.Parse(c.Serialize()).StartBox().BoxOpacity);
    }

    [Theory]
    [InlineData("kaputt")]
    [InlineData("x|NaN||9999|rot|blau|-5|?|1|1")]
    public void Start_BrokenStyle_IsHarmless(string text)
    {
        var c = ToastConfig.Parse("startdesign=recneon\nstartstil.recpille=" + text).ForStart("recpille");
        Assert.Equal(("recpille", 3.4, 100.0, 1.0, 100.0, "auto"), (c.Design, c.Duration, c.Size, c.Tempo, c.Opacity, c.Color));
        Assert.Equal(ToastBox.Default, c.StartBox());
    }

    [Fact]
    public void Start_NeverSet_StartsWhereClipIs()
    {
        var s = ToastConfig.Parse("x=0\ny=1\ngroesse=150\nrand=10\nmonitor=alle\ndeckkraft=80\nfarbe=#00FF00\ndauer=1\ntempo=2").StartLook;
        Assert.Equal(new ToastLook("recneon", 0, 1, 10, "alle", 3.4, 150, 1, 80, "auto"), s);
    }

    [Theory]
    [InlineData("startkastendeckkraft=0", null, 0.0)]
    [InlineData("startkastendeckkraft=-1", null, null)]
    [InlineData("startkastendeckkraft=250", null, 1.0)]
    [InlineData("startkastendeckkraft=NaN", null, null)]
    [InlineData("startkasten=schwarz", null, null)]
    [InlineData("startkasten=#ffffff\nstartkastendeckkraft=50", 0xFFFFFFFF, 0.5)]
    public void Start_Box_Limits(string text, uint? color, double? opacity)
    {
        var box = ToastConfig.Parse(text).StartBox();
        Assert.Equal((color, opacity), (box.Color, box.BoxOpacity));
    }

    [Theory]
    [InlineData("startdesign=neon", "recneon", 3.4)] // Clip-Design
    [InlineData("startdesign=gif:abc\nstartdauer=0.5", "recneon", 2)]
    [InlineData("startdesign=recwolf\nstartdauer=99", "recwolf", 8)]
    public void Start_Look_Limits(string text, string design, double duration)
    {
        var s = ToastConfig.Parse(text).StartLook;
        Assert.Equal((design, duration), (s.Design, s.Duration));
    }

    [Fact]
    public void Start_EmptyWord_IsRecording() => Assert.Equal("Recording", new ToastConfig { StartText = " " }.ForStart().DisplayText);

    // ---------- Designs ----------

    [Fact]
    public void Start_Designs_AreTheOnesKevPicked_AndNowhereElse()
    {
        Assert.Equal([
            "recneon", "recpille", "reclasche", "recgleiten", "recfarbe", "recwolf", "recglitch", "recmodul",
            "reclinie", "recring", "reckante", "rectippen", "recwechsel", "reckontur", "recstaub", "reclicht", "recsturm", "recfinale",
        ], ToastDesigns.Start.Select(d => d.Id));
        Assert.DoesNotContain(ToastDesigns.All.Concat(ToastDesigns.Mic), d => d.Id.StartsWith("rec", StringComparison.Ordinal));
        Assert.All(ToastDesigns.Start, d => Assert.Same(d, ToastDesigns.Find(d.Id)));
        Assert.Equal("neon", ToastConfig.Parse("design=recneon").Design);
    }

    [Fact]
    public void Start_Layout_StaysOnEveryMonitor()
    {
        foreach (var m in MicMonitors)
        foreach (var d in ToastDesigns.Start)
        foreach (var size in new[] { 50.0, 100, 250 })
        foreach (var (x, y) in new[] { (0.0, 0.0), (1, 0), (0, 1), (1, 1), (0.5, 0.5), (0.2, 0.6) })
        {
            var c = new ToastConfig { StartLook = new ToastLook(d.Id, x, y, 32, "spiel", 3, size, 1, 100, "auto") }.ForStart();
            var l = ToastLayout.Compute(c, d, m);
            var where = $"{d.Id} {size} {x}/{y} {m}: {l}";
            Assert.True(l.Window.X >= m.X && l.Window.Y >= m.Y && l.Window.Right <= m.Right && l.Window.Bottom <= m.Bottom, where);
            Assert.True(l.Box.X >= m.X - 1 && l.Box.Right <= m.Right + 1 && l.Box.Y >= m.Y - 1 && l.Box.Bottom <= m.Bottom + 1, where);
        }
    }

    /// <summary>
    /// Kürzeste Dauer und langsamstes Tempo zugleich: Die Animation braucht trotzdem ihre Mindestzeit, sonst ist sie schon beim
    /// Verschwinden, bevor der Name da ist („Punkt klappt auf“, „Spielmodul“). Bei der Mikro-Warnung ist es genauso gelöst.
    /// </summary>
    [Fact]
    public void Start_ShortAndSlow_StillShowsName()
    {
        foreach (var d in ToastDesigns.Start)
        {
            var c = ToastConfig.Parse($"startdesign={d.Id}\nstartdauer=2\nstarttempo=0.5").ForStart();
            var played = d.Seconds(c) * c.Tempo;
            Assert.True(played >= ToastDesigns.StartShortest, $"{d.Id}: nur {played} s der Animation");
        }
    }

    /// <summary>Zeichenzeit läuft nie zurück, Anfang und Ende bewegen sich, dazwischen wird nicht neu gezeichnet.</summary>
    [Fact]
    public void Start_DrawTime_StandsStillInTheMiddle()
    {
        foreach (var d in ToastDesigns.Start)
        foreach (var duration in new[] { ToastDesigns.StartShortest, 3.4, 8 })
        {
            var last = 0.0;
            for (var t = 0.0; t <= duration; t += 1 / 240.0)
            {
                var drawn = ToastRenderer.DrawTime(d, t, duration);
                var still = t > d.StillFrom && t < duration - d.StillTail;
                Assert.True(drawn >= last && drawn <= t, $"{d.Id} {duration} {t}: {drawn}");
                Assert.True(still ? drawn == d.StillFrom : t - drawn < 1.001 / d.FrameRate, $"{d.Id} {duration} {t}: {drawn}");
                last = drawn;
            }

            // Beim Ring läuft die Zeit ab, beim Tippen blinkt der Cursor
            var alwaysMoves = d.Id is "recring" or "rectippen";
            Assert.True(alwaysMoves || duration < 3 || d.StillFrom < duration - d.StillTail, $"{d.Id} steht nie still");
        }
    }

    /// <summary>Echtes GDI+ gibt es nur unter Windows. Jedes Design mit und ohne Kasten, kurzer und viel zu langer Name.</summary>
    [Fact]
    public void Start_Designs_DrawAndVanish()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var graphics = new ToastGraphics();
        foreach (var d in ToastDesigns.Start)
        foreach (var box in new[] { "", "startkastendeckkraft=0\nstartpunkt=0", "startkasten=#FFFFFF\nstartkastendeckkraft=50" })
        foreach (var game in new[] { "Rust", "Warhammer 40.000: Space Marine 2 – Ultimate Edition" })
        {
            var config = ToastConfig.Parse($"startdesign={d.Id}\n{box}\n{OwnStyles}").ForStart();
            var (a, b) = config.Colors();
            using var r = new ToastRenderer(config, ToastLayout.Compute(config, d, FullHd),
                new ToastScene(a, b, config.DisplayText, game, null, null, "", 0, 0));
            int Visible()
            {
                var pixels = new byte[r.Canvas.Stride * r.Canvas.Height];
                System.Runtime.InteropServices.Marshal.Copy(r.Canvas.Pixels, pixels, 0, pixels.Length);
                return Enumerable.Range(0, pixels.Length / 4).Count(i => pixels[i * 4 + 3] > 40);
            }

            r.Draw(config.Duration / 2);
            Assert.True(Visible() > 500, $"{d.Id} {box} {game}: {Visible()}");
            r.Draw(config.Duration);
            Assert.True(Visible() < 60, $"{d.Id} {box} {game} am Ende noch da: {Visible()}");
        }
    }

    // ---------- Bild für Bild (echtes GDI+, nur unter Windows) ----------

    private const string RedDead = "Red Dead Redemption 2";

    private static byte[] Pixels(ToastCanvas c)
    {
        c.Flush();
        var pixels = new byte[c.Stride * c.Height];
        System.Runtime.InteropServices.Marshal.Copy(c.Pixels, pixels, 0, pixels.Length);
        return pixels;
    }

    private static ToastRenderer StartRenderer(ToastDesign d, string extra, string game = RedDead, ToastImage? logo = null)
    {
        var config = ToastConfig.Parse($"startdesign={d.Id}\n{extra}\n{OwnStyles}").ForStart();
        var (a, b) = config.Colors();
        return new ToastRenderer(config, ToastLayout.Compute(config, d, FullHd), new ToastScene(a, b, config.DisplayText, game, null, null, "", 0, 0) { Logo = logo });
    }

    /// <summary>Genau die Sekunde <paramref name="t"/> zeichnen, auch wenn das Programm dort das stehende Bild behält.</summary>
    private static byte[] Moving(ToastRenderer r, double t)
    {
        var (c, l) = (r.Canvas, r.Layout);
        c.Clear();
        c.Unit = l.Scale;
        c.Translate(l.Box.X - l.Window.X, l.Box.Y - l.Window.Y);
        c.Scale(l.Scale, l.Scale);
        r.Design.Draw(c, t, r.Seconds, r.Scene);
        return Pixels(c);
    }

    /// <summary>So viele Pixel sehen deutlich anders aus.</summary>
    private static int Different(byte[] a, byte[] b, int more = 24) =>
        Enumerable.Range(0, a.Length / 4).Count(i => Enumerable.Range(i * 4, 4).Any(k => Math.Abs(a[k] - b[k]) > more));

    /// <summary>Punkte am Rand werden abgeschnitten, Punkte außerhalb schreiben nicht neben den Speicher (daneben liegt eine Schutzzone).</summary>
    [Fact]
    public void Canvas_Dots_AtAndBeyondTheEdge()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        const int size = 10, bytes = size * size * 4, guard = 4096;
        var memory = new byte[bytes + 2 * guard];
        Array.Fill(memory, (byte)0xAB);
        using var graphics = new ToastGraphics();
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(memory, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            using var c = new ToastCanvas(size, size, pin.AddrOfPinnedObject() + guard);
            byte[] Drawn(params ToastDot[] dots)
            {
                c.Clear();
                c.Dots(dots);
                return Pixels(c);
            }

            const uint white = 0xFFFFFFFF;
            Assert.All(Drawn(), b => Assert.Equal(0, b));
            Assert.All(Drawn(new(-3, 5, 4, white), new(13, 5, 4, white), new(5, -3, 4, white), new(5, 13, 4, white),
                new(-1e6, -1e6, 2, white), new(1e6, 1e6, 2, white), new(1e12, 5, 2, white), new(5, 5, 0, white), new(5, 5, 4, 0x00FFFFFF)), b => Assert.Equal(0, b));

            // In jeder Ecke bleibt genau ein Viertel übrig: 2 × 2 Pixel
            foreach (var (x, y) in new[] { (0, 0), (size, 0), (0, size), (size, size) })
            {
                var corner = Drawn(new ToastDot(x, y, 4, white));
                Assert.Equal(4 * 4, corner.Count(b => b == 255));
                Assert.Equal(4 * 4, corner.Count(b => b != 0));
            }

            // Halb auf dem Pixel = halbe Deckkraft, Farbe vormultipliziert (B, G, R, A)
            var half = Drawn(new ToastDot(5, 5.5, 1, 0xFFFF0000));
            Assert.Equal(new byte[] { 0, 0, 128, 128, 0, 0, 128, 128 }, half[((5 * size + 4) * 4)..((5 * size + 6) * 4)]);
            Assert.All(memory[..guard].Concat(memory[^guard..]), b => Assert.Equal(0xAB, b));
        }
        finally
        {
            pin.Free();
        }
    }

    /// <summary>Punkte liegen auf der Schrift, lassen nichts aus und werden nur einmal gerechnet.</summary>
    [Fact]
    public void Canvas_TextDots_CoverTheText_ComputedOnce()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        const double step = 1.5;
        const int left = 20, middle = 40;
        using var graphics = new ToastGraphics();
        using var c = new ToastCanvas(840, 160);
        foreach (var (text, size, weight) in new[] { ("Überwatch", 32.0, 600), (RedDead, 30, 900) })
        {
            c.Clear();
            var dots = c.TextDots(text, size, weight, step);
            Assert.Same(dots, c.TextDots(text, size, weight, step));
            // Doppelt so groß wie der Text: Unter Wine rutschen Buchstaben sonst auf ganze Pixel
            c.Scale(2, 2);
            c.Text(text, left, middle, size, weight, 0xFFFFFFFF);
            var pixels = Pixels(c);
            int Alpha(int x, int y) => pixels[y * c.Stride + x * 4 + 3];

            var on = dots.Count(d => Alpha((int)(2 * (left + d.X)), (int)(2 * (middle + d.Y))) > 60);
            Assert.True(dots.Count > 300 && on > dots.Count * 0.95, $"{text}: {on} von {dots.Count} Punkten auf der Schrift");
            var solid = (from y in Enumerable.Range(0, c.Height) from x in Enumerable.Range(0, c.Width) where Alpha(x, y) > 250 select (x, y)).ToList();
            var covered = solid.Count(p => dots.Any(d => Math.Abs(left + d.X - (p.x + 0.5) / 2) <= step && Math.Abs(middle + d.Y - (p.y + 0.5) / 2) <= step));
            Assert.True(covered > solid.Count * 0.98, $"{text}: {covered} von {solid.Count} Pixeln haben einen Punkt");
        }

        Assert.Empty(c.TextDots("", 32, 600, step));
    }

    /// <summary>Anderer Abstand = andere Punkte, auch wenn derselbe Text schon gerechnet ist.</summary>
    [Fact]
    public void Canvas_TextDots_OtherStep_IsNotTheOldResult()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var graphics = new ToastGraphics();
        using var c = new ToastCanvas(10, 10);
        var fine = c.TextDots("Rust", 32, 600, 1.5).Count;
        var coarse = c.TextDots("Rust", 32, 600, 3).Count;
        Assert.True(coarse < fine / 2, $"Abstand 1,5: {fine} Punkte, Abstand 3: {coarse}");
    }

    /// <summary>Umriss nur zum Teil ziehen und eine Form aussparen; danach gilt beides nicht mehr.</summary>
    [Fact]
    public void Canvas_PartialStroke_AndClipOut()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var graphics = new ToastGraphics();
        using var c = new ToastCanvas(100, 100);
        using var box = new ToastPath().Box(20, 20, 60, 60);
        int Count(Action draw)
        {
            c.Clear();
            draw();
            var pixels = Pixels(c);
            return Enumerable.Range(0, pixels.Length / 4).Count(i => pixels[i * 4 + 3] > 127);
        }

        int Stroke(double drawn) => Count(() => c.Stroke(box, 0xFFFFFFFF, 2, drawn: drawn));
        var whole = Stroke(-1);
        Assert.InRange(whole, 460, 500);
        Assert.InRange(Stroke(240 + 10), whole - 4, whole);
        Assert.InRange(Stroke(120), whole * 0.45, whole * 0.55);
        Assert.InRange(Stroke(0), 0, 4);

        using var all = new ToastPath().Box(0, 0, 100, 100);
        Assert.Equal(100 * 100 - 60 * 60, Count(() =>
        {
            c.Save();
            c.ClipOut(box);
            c.Fill(all, 0xFFFFFFFF);
            c.Restore();
        }));
        Assert.Equal(100 * 100, Count(() => c.Fill(all, 0xFFFFFFFF)));
    }

    /// <summary>
    /// Im stehenden Teil hält das Programm ein Bild fest. Bewegt sich da im Design noch etwas, springt es am Ende. Auch die
    /// Nachbarbilder davor und danach dürfen nur wenig anders sein (nur „Glitch“ zuckt mit Absicht).
    /// </summary>
    [Fact]
    public void Start_StandingPart_DoesNotJump()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        const double duration = 4, frame = 1 / 60.0;
        using var graphics = new ToastGraphics();
        using var logo = GreenLogo();
        var jumps = new List<string>();
        foreach (var d in ToastDesigns.Start.Where(d => d.StillFrom < duration))
        foreach (var game in new[] { "Rust", "Warhammer 40.000: Space Marine 2 – Ultimate Edition" })
        {
            using var r = StartRenderer(d, $"startdauer={duration}", game, logo);
            var end = duration - d.StillTail;
            var still = Moving(r, d.StillFrom);
            foreach (var t in new[] { d.StillFrom + 0.02, (d.StillFrom + end) / 2, end })
            {
                var moved = Different(still, Moving(r, t), 3);
                if (moved > 0)
                {
                    jumps.Add($"{d.Id} {game} bewegt sich noch bei {t:0.00} s: {moved} Pixel");
                }
            }

            // Kurzer Name: Bei langen verschiebt schon die kleinste Bewegung viele Kanten
            if (d.Id == "recglitch" || game != "Rust")
            {
                continue;
            }

            var visible = Different(still, new byte[still.Length]);
            foreach (var t in new[] { d.StillFrom - frame, end + frame })
            {
                var share = Different(still, Moving(r, t)) / (double)visible;
                if (share > 0.15)
                {
                    jumps.Add($"{d.Id} springt bei {t:0.00} s: {share:P0} der Pixel");
                }
            }
        }

        Assert.True(jumps.Count == 0, string.Join("\n", jumps));
    }

    /// <summary>Kürzeste Dauer: Es gibt einen Moment, in dem der ganze Name dasteht (verglichen mit dem stehenden Bild bei 8 s).</summary>
    [Fact]
    public void Start_ShortestDuration_WholeNameIsSeen()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        const string look = "startkasten=#000000\nstartkastendeckkraft=100\nstartschrift=#FFFFFF\n";
        static bool White(byte[] p, int i, int from) => p[i * 4] > from && p[i * 4 + 1] > from && p[i * 4 + 2] > from;
        using var graphics = new ToastGraphics();
        using var logo = GreenLogo();
        foreach (var d in ToastDesigns.Start)
        foreach (var game in new[] { "Rust", RedDead, "Warhammer 40.000: Space Marine 2 – Ultimate Edition" })
        {
            using var brief = StartRenderer(d, look + $"startdauer={ToastDesigns.StartShortest}", game, logo);
            using var calm = StartRenderer(d, look + "startdauer=8", game, logo);
            // Zwei Zeitpunkte, damit der ablaufende Ring nicht mitzählt
            var (early, late) = (Moving(calm, 2.4), Moving(calm, 6.5));
            var name = Enumerable.Range(0, early.Length / 4).Where(i => White(early, i, 235) && White(late, i, 235)).ToList();
            Assert.True(name.Count > 50, $"{d.Id} {game}: Name nicht gefunden");
            var best = Enumerable.Range(10, 25).Select(k => k * 0.05).Max(t =>
            {
                var p = Moving(brief, t);
                return name.Count(i => White(p, i, 170)) / (double)name.Count;
            });
            Assert.True(best > 0.9, $"{d.Id} {game}: höchstens {best:P0} vom Namen zu sehen");
        }
    }

    private static ToastImage GreenLogo() =>
        new(Enumerable.Range(0, 32 * 32).SelectMany(_ => new byte[] { 0, 255, 0, 255 }).ToArray(), 32, 32);

    /// <summary>
    /// Logo vor dem Namen: ganz zu sehen, quadratisch, links vom Namen, auch bei viel zu langen Namen, und am Ende wieder weg.
    /// Ausgeschaltet oder ohne Bild sieht alles aus wie ohne Logo.
    /// </summary>
    [Fact]
    public void Start_Logo_StandsInFrontOfTheName()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var graphics = new ToastGraphics();
        using var logo = GreenLogo();
        foreach (var d in ToastDesigns.Start)
        foreach (var x in new[] { 0, 1 })
        foreach (var game in new[] { "Rust", "Warhammer 40.000: Space Marine 2 – Ultimate Edition" })
        {
            var where = $"{d.Id} {x} {game}";
            var look = $"startx={x}\nstartkasten=#000000\nstartkastendeckkraft=100\nstartschrift=#0000FF";
            using var with = StartRenderer(d, look, game, logo);
            using var without = StartRenderer(d, look, game);
            using var off = StartRenderer(d, look + "\nstartlogo=0", game, logo);
            var (p, plain) = (Moving(with, 2.2), Moving(without, 2.2));
            Assert.Equal(plain, Moving(off, 2.2));

            List<(int X, int Y)> Find(byte[] pixels, Func<byte, byte, byte, bool> match) => Enumerable.Range(0, pixels.Length / 4)
                .Where(i => match(pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2])).Select(i => (i % with.Canvas.Width, i / with.Canvas.Width)).ToList();
            var green = Find(p, (b, g, r) => b < 60 && g > 200 && r < 60);
            Assert.True(green.Count > 0, $"{where}: Logo fehlt");
            Assert.Empty(Find(plain, (b, g, r) => b < 60 && g > 200 && r < 60));
            var side = ToastDesigns.StartLogoSide(d.Id) * with.Layout.Scale;
            var (left, right) = (green.Min(q => q.X), green.Max(q => q.X));
            Assert.InRange(right - left + 1, side - 3, side + 2);
            Assert.InRange(green.Max(q => q.Y) - green.Min(q => q.Y) + 1, side - 3, side + 2);

            // Blaue Schrift auf Höhe der Logo-Mitte: der Name fängt gleich rechts daneben an
            var middle = (green.Min(q => q.Y) + green.Max(q => q.Y)) / 2;
            var name = Find(p, (b, g, r) => b > 200 && g < 60 && r < 60).Where(q => q.X > right && Math.Abs(q.Y - middle) < side / 3).ToList();
            Assert.True(name.Count > 0 && name.Min(q => q.X) - right < side * 0.6, $"{where}: Name steht nicht neben dem Logo");
            Assert.True(name.Max(q => q.X) < with.Layout.Box.Right - with.Layout.Window.X, $"{where}: Name ragt raus");
            Assert.Empty(Find(Moving(with, with.Seconds), (b, g, r) => g > 60 && b < g / 2 && r < g / 2));
        }
    }

    // ---------- Hintergrund in den Farben des Spiels ----------

    /// <summary>Icon aus einer linken und einer rechten Farbe (0xAARRGGBB), vormultipliziert wie aus der Zeichenfläche.</summary>
    private static byte[] Icon(uint left, uint right) => Enumerable.Range(0, 32 * 32).SelectMany(i =>
    {
        var c = i % 32 < 16 ? left : right;
        var a = c >> 24;
        return new[] { (byte)((c & 255) * a / 255), (byte)((c >> 8 & 255) * a / 255), (byte)((c >> 16 & 255) * a / 255), (byte)a };
    }).ToArray();

    private static (int B, int G, int R) At(byte[] p, double x, double y)
    {
        var i = ((int)(y * ToastGameColors.Height) * ToastGameColors.Width + (int)(x * ToastGameColors.Width)) * 4;
        return (p[i], p[i + 1], p[i + 2]);
    }

    /// <summary>Egal welches Icon: überall deckend, nie so hell, dass man weiße Schrift nicht mehr liest, und nie ein schwarzes Loch.</summary>
    [Theory]
    [InlineData(0xFFFFFFFF, 0xFFFFFFFF)]
    [InlineData(0xFF000000, 0xFF000000)]
    [InlineData(0xFFFFFF00, 0xFF00FFFF)]
    [InlineData(0x00000000, 0xFF00FF00)]
    [InlineData(0x00000000, 0x00000000)]
    public void GameColors_AlwaysReadable(uint left, uint right)
    {
        var (p, bright) = ToastGameColors.Compute(Icon(left, right), 32);
        Assert.Equal(0xFFu, bright >> 24);
        for (var y = 0; y < ToastGameColors.Height; y++)
        for (var x = 0; x < ToastGameColors.Width; x++)
        {
            var i = (y * ToastGameColors.Width + x) * 4;
            var light = (0.114 * p[i] + 0.587 * p[i + 1] + 0.299 * p[i + 2]) / 255;
            Assert.Equal(255, p[i + 3]);
            // Ganz oben kommt noch der Lichtrand dazu
            Assert.InRange(light, 0.1, ToastGameColors.Brightest + 0.1);
        }
    }

    [Fact]
    public void GameColors_KeepTheColorsOfTheIcon_WhereTheyWere()
    {
        var (p, _) = ToastGameColors.Compute(Icon(0xFFE01020, 0xFF1040E0), 32);
        var (left, right) = (At(p, 0.1, 0.5), At(p, 0.9, 0.5));
        Assert.True(left.R > 3 * left.B && right.B > 3 * right.R, $"{left} {right}");
        // Weicher Übergang: von Punkt zu Punkt nur kleine Schritte
        Assert.All(Enumerable.Range(1, ToastGameColors.Width - 1), x =>
        {
            var (a, b) = (At(p, (x - 0.5) / ToastGameColors.Width, 0.5), At(p, (x + 0.5) / ToastGameColors.Width, 0.5));
            Assert.InRange(Math.Abs(a.R - b.R) + Math.Abs(a.B - b.B), 0, 24);
        });

        // Durchsichtiges zählt nicht mit, auch dort steht die Farbe vom Rest
        var (half, bright) = ToastGameColors.Compute(Icon(0x00000000, 0xFF10C040), 32);
        Assert.True(At(half, 0.05, 0.5) is var q && q.G > 2 * q.R && q.G > 2 * q.B, $"{q}");
        Assert.True((bright >> 8 & 255) > 200 && (bright >> 16 & 255) < 80, $"{bright:X}");
    }

    /// <summary>Banner in Spielfarbe, auch wenn das Logo vor dem Namen aus ist. Eigene Kastenfarbe geht vor, ohne Icon bleibt es dunkel.</summary>
    [Fact]
    public void Start_GameColors_FillTheBanner()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var graphics = new ToastGraphics();
        using var logo = GreenLogo();
        static int Green(byte[] p) => Enumerable.Range(0, p.Length / 4).Count(i => p[i * 4 + 1] > 80 && p[i * 4] < 60 && p[i * 4 + 2] < 60);
        foreach (var d in ToastDesigns.Start.Where(d => ToastDesigns.UsesGameColors(d.Id)))
        foreach (var x in new[] { "0", "0.5", "1" })
        {
            int Count(string extra, ToastImage? icon)
            {
                using var r = StartRenderer(d, $"startx={x}\nstartlogo=0\n{extra}", RedDead, icon);
                return Green(Moving(r, 2.3));
            }

            Assert.True(Count("", logo) > 8000, $"{d.Id} {x}: {Count("", logo)}");
            Assert.Equal(0, Count("", null));
            Assert.Equal(0, Count("startkasten=#000000", logo));
        }
    }

    [Fact]
    public void Start_Logo_IsOnByDefault_AndEveryDesignHasRoom()
    {
        Assert.True(ToastConfig.Parse("start=1").StartLogo);
        Assert.False(ToastConfig.Parse("startlogo=0").StartLogo);
        Assert.All(ToastDesigns.Start, d => Assert.InRange(ToastDesigns.StartLogoSide(d.Id), 15, d.Height * 0.6));
    }

    /// <summary>Kennzeichnet eine Datei, in der schon jedes Design eigene Werte hat. Sonst fingen die zwei in Spielfarben mit voller Deckkraft an.</summary>
    private const string OwnStyles = "startstil.recneon=";

    /// <summary>Kasten und Punkt aus den Einstellungen kommen bei jedem Design an.</summary>
    [Fact]
    public void Start_BoxAndDot_AreUsedByEveryDesign()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var graphics = new ToastGraphics();
        foreach (var d in ToastDesigns.Start)
        {
            byte[] Shot(int opacity, int dot)
            {
                using var r = StartRenderer(d, $"startkasten=#00FF00\nstartkastendeckkraft={opacity}\nstartpunkt={dot}");
                return Moving(r, 2.4);
            }

            static int Green(byte[] p) => Enumerable.Range(0, p.Length / 4).Count(i => p[i * 4] < 40 && p[i * 4 + 1] > 220 && p[i * 4 + 2] < 40);
            var full = Shot(100, 1);
            Assert.True(Green(full) > 3000, $"{d.Id}: Kasten fehlt, nur {Green(full)} Pixel");
            Assert.Equal(0, Green(Shot(0, 1)));

            // Diese drei haben von sich aus keinen Punkt, der Strich bzw. Cursor bleibt
            var changed = Different(full, Shot(100, 0));
            Assert.True(d.Id is "reclinie" or "reckante" or "rectippen" ? changed == 0 : changed > 100, $"{d.Id}: Punkt ändert {changed} Pixel");
        }
    }

    [Fact]
    public void Start_Signal_RoundTrip()
    {
        foreach (var name in new[] { ToastSignal.Start, ToastSignal.StartTest })
        {
            var s = new ToastSignal(name, "Überwatch", "Overwatch  ");
            Assert.Equal(s, ToastSignal.Parse(System.Text.Encoding.UTF8.GetString(s.ToBytes())));
        }
    }

    /// <summary>Namen stehen in Lua und C# doppelt: läuft auch ohne luajit (Windows auf GitHub).</summary>
    [Fact]
    public void Lua_Start_UsesSameNames() => Assert.Contains($"event={ToastSignal.Start}", File.ReadAllText(RepoFile("obs", Script)));
}
