using System.Globalization;
using System.Text;

namespace ClipManager.Core.Toast;

/// <summary>Aussehen und Platz einer Einblendung, die eigene Werte neben denen der Clip-Einblendung hat.</summary>
public sealed record ToastLook(string Design, double X, double Y, double Margin, string Monitor,
    double Duration, double Size, double Tempo, double Opacity, string Color);

/// <summary>
/// Was sich jedes Design von „Recording: Spiel“ für sich merkt (Kev, 01.01.2027). Platz, Monitor und das Wort davor gelten für alle.
/// </summary>
public sealed record ToastStartStyle(double Duration = 3.4, double Size = 100, double Tempo = 1, double Opacity = 100,
    string Color = ToastConfig.AutoColor, string BoxColor = ToastConfig.AutoColor, double BoxOpacity = -1,
    string TextColor = ToastConfig.AutoColor, bool Dot = true, bool Logo = true)
{
    public string Write() => string.Create(CultureInfo.InvariantCulture,
        $"{Duration:0.####}|{Size:0.####}|{Tempo:0.####}|{Opacity:0.####}|{Color}|{BoxColor}|{BoxOpacity:0.####}|{TextColor}|{(Dot ? 1 : 0)}|{(Logo ? 1 : 0)}");

    /// <returns>null = nicht zu lesen. Auf erlaubte Werte achtet <see cref="ToastConfig.Clamped"/>, sobald das Design gewählt ist.</returns>
    public static ToastStartStyle? Read(string text)
    {
        var p = text.Split('|');
        double Num(int i) => double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;
        return p.Length < 10 ? null : new(Num(0), Num(1), Num(2), Num(3), p[4], p[5], Num(6), p[7], p[8] == "1", p[9] == "1");
    }
}

/// <summary>
/// Einstellungen der Clip-Einblendung (kleine Animation auf dem Monitor, wenn OBS einen Clip gespeichert hat).
/// Liegt als eigene kleine Textdatei <c>%AppData%\ClipManager\einblendung.txt</c> (Zeilen <c>schluessel=wert</c>), weil
/// zwei Programme sie benutzen: Clippy (Einstellungen) und das Mini-Programm im Tray (<c>ClippyMini.exe</c>), das ohne
/// JSON und Datenbank auskommen soll. Diese Datei wird in beide Programme eingebaut.
/// </summary>
public sealed class ToastConfig
{
    public const string FileName = "einblendung.txt";
    public static string DefaultText => Tr(GermanText, EnglishText);

    private const string GermanText = "Clip gespeichert";
    private const string EnglishText = "Clip saved";

    public const string DefaultStartText = "Recording";
    public const string AutoColor = "auto";

    public const string MonitorGame = "spiel";
    public const string MonitorPrimary = "haupt";
    public const string MonitorAll = "alle";

    /// <summary>Einblendung zeigen (und Mini-Programm laufen lassen). Standard aus: startet sonst ungefragt ein Programm mit Windows.</summary>
    public bool Enabled { get; set; }

    /// <summary>Warnen, wenn vom Mikro länger nichts in OBS ankommt. Unabhängig von der Clip-Einblendung.</summary>
    public bool MicEnabled { get; set; }

    /// <summary>Kennung aus <see cref="ToastDesigns.Mic"/>.</summary>
    public string MicDesign { get; set; } = "mikro";

    /// <summary>So viele Minuten muss es ganz still sein.</summary>
    public double MicMinutes { get; set; } = 5;

    /// <summary>Nach der Warnung bleibt ein kleines Symbol stehen, bis das Mikro wieder geht.</summary>
    public bool MicSymbol { get; set; } = true;

    // Die Mikro-Warnung hat alles, was die Clip-Einblendung auch hat, mit eigenen Werten
    public double MicX { get; set; } = 1;

    public double MicY { get; set; }

    public double MicDuration { get; set; } = 3.6;

    public double MicSize { get; set; } = 100;

    public double MicTempo { get; set; } = 1;

    public double MicOpacity { get; set; } = 100;

    public double MicMargin { get; set; } = 32;

    /// <summary>"auto" = Warn-Orange (<see cref="ToastDesigns.MicColor"/>), sonst "#RRGGBB".</summary>
    public string MicColor { get; set; } = AutoColor;

    public string MicMonitor { get; set; } = MonitorGame;

    /// <summary>„Recording: Spiel“ zeigen, wenn OBS ein neu gestartetes Spiel aufnimmt.</summary>
    public bool StartEnabled { get; set; }

    /// <summary>Das Wort vor dem Spiel (leer = Standard).</summary>
    public string StartText { get; set; } = DefaultStartText;

    /// <summary>Farbe des Kastens: "auto" = wie im Design, sonst "#RRGGBB".</summary>
    public string StartBoxColor { get; set; } = AutoColor;

    /// <summary>Deckkraft des Kastens in Prozent, 0 = ohne Kasten, −1 = wie im Design.</summary>
    public double StartBoxOpacity { get; set; } = -1;

    /// <summary>"auto" = weiß oder dunkel, je nach Kasten.</summary>
    public string StartTextColor { get; set; } = AutoColor;

    /// <summary>Aufnahme-Punkt vor dem Text.</summary>
    public bool StartDot { get; set; } = true;

    /// <summary>Logo des Spiels vor dem Namen.</summary>
    public bool StartLogo { get; set; } = true;

    public ToastBox StartBox() => new(
        TryHex(StartBoxColor, out var box) ? box : null, StartBoxOpacity < 0 ? null : StartBoxOpacity / 100,
        TryHex(StartTextColor, out var text) ? text : null, StartDot);

    public ToastLook StartLook { get; set; } = new(ToastDesigns.Start[0].Id, 1, 0, 32, MonitorGame, 3.4, 100, 1, 100, AutoColor);

    /// <summary>Werte der Designs, die gerade nicht gewählt sind. Die des gewählten stehen in <see cref="StartLook"/> und den Feldern darüber.</summary>
    private Dictionary<string, ToastStartStyle> _startStyles = [];

    public ToastStartStyle StartStyle(string design) => design != StartLook.Design
        ? _startStyles.GetValueOrDefault(design) ?? new ToastStartStyle()
        : new(StartLook.Duration, StartLook.Size, StartLook.Tempo, StartLook.Opacity, StartLook.Color,
            StartBoxColor, StartBoxOpacity, StartTextColor, StartDot, StartLogo);

    /// <summary>Anderes Design für „Recording: Spiel“ wählen: Das bisherige behält seine Werte, das neue bringt seine eigenen mit.</summary>
    public void PickStart(string design)
    {
        var s = StartStyle(design);
        // Neue Liste, denn Kopien (Clamped) teilen sich die alte
        _startStyles = new(_startStyles) { [StartLook.Design] = StartStyle(StartLook.Design) };
        StartLook = StartLook with { Design = design, Duration = s.Duration, Size = s.Size, Tempo = s.Tempo, Opacity = s.Opacity, Color = s.Color };
        (StartBoxColor, StartBoxOpacity, StartTextColor, StartDot, StartLogo) = (s.BoxColor, s.BoxOpacity, s.TextColor, s.Dot, s.Logo);
    }

    /// <summary>Clippy nimmt selbst auf (ohne OBS). Das Mini-Programm startet die Aufnahme und passt auf sie auf.</summary>
    public bool Recording { get; set; }

    /// <summary>Die Aufnahme mit Adminrechten starten, für Spiele, die selbst so laufen (<see cref="RecorderAdmin"/>).</summary>
    public bool RecordingAdmin { get; set; }

    /// <summary>Ton nach jedem Clip der eigenen Aufnahme (WAV), leer = keiner. Bei OBS spielt ihn das Skript.</summary>
    public string ClipSound { get; set; } = "";

    /// <summary>0 bis 100.</summary>
    public double ClipSoundVolume { get; set; } = 100;

    /// <summary>
    /// Steht die Aufnahme überhaupt in der Datei? Eine ältere Clippy-Version kennt sie nicht und lässt sie beim Speichern weg.
    /// </summary>
    public bool KnowsRecording { get; private set; }

    /// <summary>Das Mini-Programm hat etwas zu tun.</summary>
    public bool Active => Enabled || MicEnabled || StartEnabled || Recording;

    /// <summary>Im Tray „Einblendung zeigen“ abgehakt: Mini-Programm läuft weiter, zeigt aber nichts.</summary>
    public bool Paused { get; set; }

    /// <summary>Mini-Programm mit Windows starten.</summary>
    public bool Autostart { get; set; } = true;

    /// <summary>Kennung aus <see cref="ToastDesigns.All"/> oder ein eigenes GIF (<see cref="ToastGifs"/>).</summary>
    public string Design { get; set; } = "neon";

    /// <summary>Lage 0 (links/oben) … 1 (rechts/unten) im freien Platz des Monitors.</summary>
    public double X { get; set; } = 1;

    public double Y { get; set; }

    /// <summary>Sekunden.</summary>
    public double Duration { get; set; } = 2.8;

    /// <summary>Prozent, 100 = Maße für einen 1080p-Monitor.</summary>
    public double Size { get; set; } = 100;

    /// <summary>Wie schnell die Bewegung läuft (0,5–2×). Die Dauer bleibt gleich.</summary>
    public double Tempo { get; set; } = 1;

    /// <summary>Deckkraft in Prozent.</summary>
    public double Opacity { get; set; } = 100;

    /// <summary>Abstand zum Rand in Pixeln (bezogen auf 1080p).</summary>
    public double Margin { get; set; } = 32;

    /// <summary>"auto" = passend zu Clippy, sonst "#RRGGBB".</summary>
    public string Color { get; set; } = AutoColor;

    /// <summary>Farben für „auto“, von Clippy eingetragen (das Mini-Programm kennt das Design nicht). Zweite leer = hellere Fassung.</summary>
    public string Accent { get; set; } = "#F0203A";

    public string Accent2 { get; set; } = "#B41FD6";

    public string Text { get; set; } = DefaultText;

    /// <summary>In Clippy fest gewählte Sprache ("de" oder "en"), leer = wie Windows. Trägt Clippy ein, auch die Aufnahme liest es.</summary>
    public string Language { get; set; } = "";

    public bool ShowGame { get; set; } = true;

    public bool ShowTime { get; set; } = true;

    /// <summary>"spiel", "haupt", "alle" oder ein Gerätename wie <c>\\.\DISPLAY2</c>.</summary>
    public string Monitor { get; set; } = MonitorGame;

    /// <summary>
    /// Bei Bildschirmaufnahmen unsichtbar (WDA_EXCLUDEFROMCAPTURE). Standard aus: OBS nimmt mit der Spielaufnahme sowieso
    /// nur das Spiel auf, und Fenster, die sich vor Aufnahmen verstecken, sehen manche Anti-Cheats nicht gern.
    /// </summary>
    public bool HideFromCapture { get; set; }

    /// <summary>Pfad zu ffmpeg.exe, falls in Clippy ein eigener eingestellt ist (fürs Vorschaubild). Leer = Ordner neben der exe.</summary>
    public string Ffmpeg { get; set; } = "";

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipManager", FileName);

    /// <summary>Erste und zweite Farbe der Animation.</summary>
    public (uint A, uint B) Colors()
    {
        if (TryHex(Color, out var own))
        {
            return (own, Lighter(own, 0.4));
        }

        if (!TryHex(Accent, out var a))
        {
            return (0xFFF0203A, 0xFFB41FD6);
        }

        return (a, TryHex(Accent2, out var b) ? b : Lighter(a, 0.4));
    }

    /// <summary>Kopie, in der Design, Platz, Dauer, Farbe … die Werte der Mikro-Warnung sind. Zurück mit <see cref="SetMicLook"/>.</summary>
    public ToastConfig MicLook()
    {
        var c = Clamped();
        (c.Design, c.X, c.Y, c.Margin, c.Monitor) = (c.MicDesign, c.MicX, c.MicY, c.MicMargin, c.MicMonitor);
        (c.Duration, c.Size, c.Tempo, c.Opacity) = (c.MicDuration, c.MicSize, c.MicTempo, c.MicOpacity);
        (c.Color, c.Accent, c.Accent2) = (c.MicColor, ToastDesigns.MicColor, "");
        return c;
    }

    public void SetMicLook(ToastConfig look)
    {
        (MicDesign, MicX, MicY, MicMargin, MicMonitor) = (look.Design, look.X, look.Y, look.Margin, look.Monitor);
        (MicDuration, MicSize, MicTempo, MicOpacity, MicColor) = (look.Duration, look.Size, look.Tempo, look.Opacity, look.Color);
    }

    /// <summary>So wird ein Teil der Mikro-Warnung gezeigt (Warnung selbst, Symbol danach, „geht wieder“).</summary>
    public ToastConfig ForMic(string design)
    {
        var c = MicLook();
        c.Design = design;
        if (ToastDesigns.MicSeconds(design) is { } seconds)
        {
            (c.Duration, c.Tempo) = (seconds, 1);
        }
        else
        {
            // Der Strich durchs Mikro muss immer noch zu sehen sein, auch bei langsamem Tempo
            c.Duration = Math.Max(c.Duration, ToastDesigns.MicShortest / c.Tempo);
        }

        return c;
    }

    /// <summary>
    /// So wird „Recording: Spiel“ gezeigt: Kopie, in der Design, Platz, Dauer, Farbe und Text die eigenen Werte sind.
    /// Zurück mit <see cref="SetStartLook"/>.
    /// </summary>
    public ToastConfig ForStart()
    {
        var c = Clamped();
        var s = c.StartLook;
        (c.Design, c.X, c.Y, c.Margin, c.Monitor) = (s.Design, s.X, s.Y, s.Margin, s.Monitor);
        (c.Duration, c.Size, c.Tempo, c.Opacity) = (s.Duration, s.Size, s.Tempo, s.Opacity);
        (c.Color, c.Accent, c.Accent2) = (s.Color, ToastDesigns.StartColor, ToastDesigns.StartColor2);
        // Der Name muss immer noch zu lesen sein, auch bei langsamem Tempo
        c.Duration = Math.Max(c.Duration, ToastDesigns.StartShortest / c.Tempo);
        c.Text = c.StartText.Length > 0 ? c.StartText : DefaultStartText;
        return c;
    }

    /// <summary>Wie <see cref="ForStart()"/>, aber für ein anderes Design mit dessen eigenen Werten (Kacheln in den Einstellungen).</summary>
    public ToastConfig ForStart(string design)
    {
        var c = (ToastConfig)MemberwiseClone();
        c.PickStart(design);
        return c.ForStart();
    }

    public void SetStartLook(ToastConfig c) =>
        StartLook = new ToastLook(c.Design, c.X, c.Y, c.Margin, c.Monitor, c.Duration, c.Size, c.Tempo, c.Opacity, c.Color);

    /// <summary>Der Text der Einblendung (leer = Standard).</summary>
    public string DisplayText => string.IsNullOrWhiteSpace(Text) ? DefaultText : Text.Trim();

    /// <summary>Zweite Zeile: „Valorant · 18:52“.</summary>
    public string SubLine(string? game, DateTime now)
    {
        var parts = new List<string>(2);
        if (ShowGame && !string.IsNullOrWhiteSpace(game))
        {
            parts.Add(game.Trim());
        }

        if (ShowTime)
        {
            parts.Add(now.ToString("HH:mm", CultureInfo.InvariantCulture));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Unsinnige Werte (von Hand geändert, kaputte Datei) auf erlaubte Grenzen bringen.</summary>
    public ToastConfig Clamped()
    {
        var c = (ToastConfig)MemberwiseClone();
        c.X = Limit(X, 0, 1, 1);
        c.Y = Limit(Y, 0, 1, 0);
        c.Duration = Limit(Duration, 1, 8, 2.8);
        c.Size = Limit(Size, 50, 250, 100);
        c.Tempo = Limit(Tempo, 0.5, 2, 1);
        c.Opacity = Limit(Opacity, 20, 100, 100);
        c.Margin = Limit(Margin, 0, 200, 32);
        c.Design = ToastGifs.IsGifId(Design) ? Design : (ToastDesigns.All.FirstOrDefault(d => d.Id == Design) ?? ToastDesigns.All[0]).Id;
        c.Color = TryHex(Color, out _) ? Color.ToUpperInvariant() : AutoColor;
        c.MicDesign = (ToastDesigns.Mic.FirstOrDefault(d => d.Id == MicDesign) ?? ToastDesigns.Mic[0]).Id;
        c.MicMinutes = Math.Round(Limit(MicMinutes, 1, 30, 5));
        c.MicX = Limit(MicX, 0, 1, 1);
        c.MicY = Limit(MicY, 0, 1, 0);
        c.MicDuration = Limit(MicDuration, ToastDesigns.MicShortest, 8, 3.6);
        c.MicSize = Limit(MicSize, 50, 250, 100);
        c.MicTempo = Limit(MicTempo, 0.5, 2, 1);
        c.MicOpacity = Limit(MicOpacity, 20, 100, 100);
        c.MicMargin = Limit(MicMargin, 0, 200, 32);
        c.MicColor = TryHex(MicColor, out _) ? MicColor.ToUpperInvariant() : AutoColor;
        c.MicMonitor = string.IsNullOrWhiteSpace(MicMonitor) ? MonitorGame : OneLine(MicMonitor);
        c.ClipSoundVolume = Limit(ClipSoundVolume, 0, 100, 100);
        c.StartText = OneLine(StartText);
        c.StartBoxColor = TryHex(StartBoxColor, out _) ? StartBoxColor.ToUpperInvariant() : AutoColor;
        c.StartBoxOpacity = StartBoxOpacity < 0 ? -1 : Limit(StartBoxOpacity, 0, 100, -1);
        c.StartTextColor = TryHex(StartTextColor, out _) ? StartTextColor.ToUpperInvariant() : AutoColor;
        c.StartLook = new ToastLook(
            (ToastDesigns.Start.FirstOrDefault(d => d.Id == StartLook.Design) ?? ToastDesigns.Start[0]).Id,
            Limit(StartLook.X, 0, 1, 1), Limit(StartLook.Y, 0, 1, 0), Limit(StartLook.Margin, 0, 200, 32),
            string.IsNullOrWhiteSpace(StartLook.Monitor) ? MonitorGame : OneLine(StartLook.Monitor),
            Limit(StartLook.Duration, ToastDesigns.StartShortest, 8, 3.4), Limit(StartLook.Size, 50, 250, 100),
            Limit(StartLook.Tempo, 0.5, 2, 1), Limit(StartLook.Opacity, 20, 100, 100),
            TryHex(StartLook.Color, out _) ? StartLook.Color.ToUpperInvariant() : AutoColor);
        c.Text = OneLine(Text);
        c.Monitor = string.IsNullOrWhiteSpace(Monitor) ? MonitorGame : OneLine(Monitor);
        return c;
    }

    public string Serialize()
    {
        var sb = new StringBuilder();
        void Add(string key, string value) => sb.Append(key).Append('=').Append(OneLine(value)).Append('\n');
        void Num(string key, double value) => Add(key, value.ToString("0.####", CultureInfo.InvariantCulture));
        void Flag(string key, bool value) => Add(key, value ? "1" : "0");

        Flag("an", Enabled);
        Flag("pause", Paused);
        Flag("autostart", Autostart);
        Add("design", Design);
        Num("x", X);
        Num("y", Y);
        Num("dauer", Duration);
        Num("groesse", Size);
        Num("tempo", Tempo);
        Num("deckkraft", Opacity);
        Num("rand", Margin);
        Add("farbe", Color);
        Add("akzent", Accent);
        Add("akzent2", Accent2);
        Add("text", Text);
        Add("sprache", Language);
        Flag("spiel", ShowGame);
        Flag("uhrzeit", ShowTime);
        Add("monitor", Monitor);
        Flag("versteckt", HideFromCapture);
        Add("ffmpeg", Ffmpeg);
        Flag("mikro", MicEnabled);
        Add("mikrodesign", MicDesign);
        Num("mikrominuten", MicMinutes);
        Flag("mikrosymbol", MicSymbol);
        Num("mikrox", MicX);
        Num("mikroy", MicY);
        Num("mikrodauer", MicDuration);
        Num("mikrogroesse", MicSize);
        Num("mikrotempo", MicTempo);
        Num("mikrodeckkraft", MicOpacity);
        Num("mikrorand", MicMargin);
        Add("mikrofarbe", MicColor);
        Add("mikromonitor", MicMonitor);
        Flag("start", StartEnabled);
        Add("starttext", StartText);
        Add("startdesign", StartLook.Design);
        Num("startx", StartLook.X);
        Num("starty", StartLook.Y);
        Num("startrand", StartLook.Margin);
        Add("startmonitor", StartLook.Monitor);
        Num("startdauer", StartLook.Duration);
        Num("startgroesse", StartLook.Size);
        Num("starttempo", StartLook.Tempo);
        Num("startdeckkraft", StartLook.Opacity);
        Add("startfarbe", StartLook.Color);
        Add("startkasten", StartBoxColor);
        Num("startkastendeckkraft", StartBoxOpacity);
        Add("startschrift", StartTextColor);
        Flag("startpunkt", StartDot);
        Flag("startlogo", StartLogo);
        foreach (var d in ToastDesigns.Start)
        {
            Add(StartStyleKey + d.Id, StartStyle(d.Id).Write());
        }

        Flag("aufnahme", Recording);
        Flag("aufnahmeadmin", RecordingAdmin);
        Add("clipton", ClipSound);
        Num("cliptonlaut", ClipSoundVolume);
        return sb.ToString();
    }

    public static ToastConfig Parse(string? content)
    {
        var values = ToastSignal.ReadPairs(content);
        var c = new ToastConfig();
        string Str(string key, string fallback) => values.TryGetValue(key, out var v) ? v.Trim() : fallback;
        bool Flag(string key, bool fallback) => values.TryGetValue(key, out var v) ? v.Trim() == "1" : fallback;
        double Num(string key, double fallback) =>
            values.TryGetValue(key, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

        c.Enabled = Flag("an", c.Enabled);
        c.Paused = Flag("pause", c.Paused);
        c.Autostart = Flag("autostart", c.Autostart);
        c.Design = Str("design", c.Design);
        c.X = Num("x", c.X);
        c.Y = Num("y", c.Y);
        c.Duration = Num("dauer", c.Duration);
        c.Size = Num("groesse", c.Size);
        c.Tempo = Num("tempo", c.Tempo);
        c.Opacity = Num("deckkraft", c.Opacity);
        c.Margin = Num("rand", c.Margin);
        c.Color = Str("farbe", c.Color);
        c.Accent = Str("akzent", c.Accent);
        c.Accent2 = Str("akzent2", c.Accent2);
        c.Text = Str("text", c.Text);
        if (c.Text is GermanText or EnglishText)
        {
            c.Text = DefaultText; // nie geändert, nur in der anderen Sprache gespeichert
        }

        c.Language = Str("sprache", c.Language);
        c.ShowGame = Flag("spiel", c.ShowGame);
        c.ShowTime = Flag("uhrzeit", c.ShowTime);
        c.Monitor = Str("monitor", c.Monitor);
        c.HideFromCapture = Flag("versteckt", c.HideFromCapture);
        c.Ffmpeg = Str("ffmpeg", c.Ffmpeg);
        c.MicEnabled = Flag("mikro", c.MicEnabled);
        c.MicDesign = Str("mikrodesign", c.MicDesign);
        c.MicMinutes = Num("mikrominuten", c.MicMinutes);
        c.MicSymbol = Flag("mikrosymbol", c.MicSymbol);
        // Noch nie eingestellt: erst mal da, wo auch die Clip-Einblendung sitzt
        c.MicX = Num("mikrox", c.X);
        c.MicY = Num("mikroy", c.Y);
        c.MicDuration = Num("mikrodauer", c.MicDuration);
        c.MicSize = Num("mikrogroesse", c.Size);
        c.MicTempo = Num("mikrotempo", c.MicTempo);
        c.MicOpacity = Num("mikrodeckkraft", c.Opacity);
        c.MicMargin = Num("mikrorand", c.Margin);
        c.MicColor = Str("mikrofarbe", c.MicColor);
        c.MicMonitor = Str("mikromonitor", c.Monitor);
        c.StartEnabled = Flag("start", c.StartEnabled);
        c.StartText = Str("starttext", c.StartText);
        c.StartBoxColor = Str("startkasten", c.StartBoxColor);
        c.StartBoxOpacity = Num("startkastendeckkraft", c.StartBoxOpacity);
        c.StartTextColor = Str("startschrift", c.StartTextColor);
        c.StartDot = Flag("startpunkt", c.StartDot);
        c.StartLogo = Flag("startlogo", c.StartLogo);
        c.KnowsRecording = values.ContainsKey("aufnahme");
        c.Recording = Flag("aufnahme", c.Recording);
        c.RecordingAdmin = Flag("aufnahmeadmin", c.RecordingAdmin);
        c.ClipSound = Str("clipton", c.ClipSound);
        c.ClipSoundVolume = Num("cliptonlaut", c.ClipSoundVolume);
        var s = c.StartLook;
        c.StartLook = new ToastLook(Str("startdesign", s.Design), Num("startx", c.X), Num("starty", c.Y), Num("startrand", c.Margin),
            Str("startmonitor", c.Monitor), Num("startdauer", s.Duration), Num("startgroesse", c.Size), Num("starttempo", s.Tempo),
            Num("startdeckkraft", c.Opacity), Str("startfarbe", s.Color));
        c = c.Clamped(); // erst jetzt sind es Werte, die auch für andere Designs taugen
        c.ReadStartStyles(values);
        return c.Clamped();
    }

    private const string StartStyleKey = "startstil.";

    private void ReadStartStyles(IReadOnlyDictionary<string, string> values)
    {
        // Früher galten die Werte für alle Designs. Die behalten sie, nur die in Spielfarben fangen mit voller Deckkraft an
        var shared = values.Keys.Any(k => k.StartsWith(StartStyleKey, StringComparison.Ordinal)) ? null : StartStyle(StartLook.Design);
        foreach (var d in ToastDesigns.Start)
        {
            var style = values.TryGetValue(StartStyleKey + d.Id, out var text) ? ToastStartStyle.Read(text.Trim()) : shared;
            if (shared is not null && ToastDesigns.UsesGameColors(d.Id))
            {
                style = shared with { Opacity = 100, BoxOpacity = -1 };
                if (d.Id == StartLook.Design)
                {
                    (StartLook, StartBoxOpacity) = (StartLook with { Opacity = 100 }, -1);
                }
            }

            _startStyles[d.Id] = style ?? new ToastStartStyle();
        }
    }

    /// <summary>Datei lesen. Fehlt sie oder bleibt sie gesperrt, gelten die Standardwerte.</summary>
    public static ToastConfig Load(string path)
    {
        try
        {
            return Read(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ToastConfig();
        }
    }

    /// <summary>
    /// Einzelne Werte ändern: liest frisch, ändert, speichert. Lässt sich die Datei nicht lesen, kommt ein Fehler,
    /// statt alles mit Standardwerten zu überschreiben.
    /// </summary>
    public static ToastConfig Update(string path, Action<ToastConfig> change)
    {
        var config = Read(path);
        change(config);
        config.Save(path);
        return config;
    }

    private static ToastConfig Read(string path)
    {
        if (!File.Exists(path))
        {
            return new ToastConfig();
        }

        return Parse(Retry(() =>
        {
            // Teilen erlauben, damit das andere Programm währenddessen speichern kann
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }));
    }

    /// <summary>Clippy und das Mini-Programm benutzen dieselbe Datei: ist sie gerade belegt, kurz warten und nochmal.</summary>
    private static T Retry<T>(Func<T> action)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (i < 5 && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(20);
            }
        }
    }

    /// <summary>Speichern über eine Zwischendatei, damit das andere Programm nie eine halbe Datei liest.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + ".tmp";
        File.WriteAllText(temp, Clamped().Serialize());
        try
        {
            Retry(() =>
            {
                File.Move(temp, path, overwrite: true);
                return true;
            });
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    internal static bool TryHex(string? hex, out uint argb)
    {
        argb = 0;
        if (hex is not { Length: 7 } || hex[0] != '#' ||
            !uint.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
        {
            return false;
        }

        argb = 0xFF000000 | rgb;
        return true;
    }

    private static uint Lighter(uint argb, double k)
    {
        uint Mix(int shift)
        {
            var v = (argb >> shift) & 255;
            return (uint)Math.Round(v * (1 - k) + 255 * k) << shift;
        }

        return 0xFF000000 | Mix(16) | Mix(8) | Mix(0);
    }

    private static double Limit(double v, double min, double max, double fallback) =>
        double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

    private static string OneLine(string? s) => (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
}
