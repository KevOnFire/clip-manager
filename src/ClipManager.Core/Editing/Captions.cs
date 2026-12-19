namespace ClipManager.Core.Editing;

/// <summary>Ein erkanntes Wort mit Zeit (Sekunden im Original).</summary>
public sealed class CaptionWord
{
    public string Text { get; set; } = "";

    public double Start { get; set; }

    public double End { get; set; }

    /// <summary>
    /// Wie sicher die Erkennung bei diesem Wort war (0..1), null = unbekannt oder von Hand geschrieben/geprüft.
    /// Unsichere Wörter werden im Text-Reiter markiert.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public float? Confidence { get; set; }

    /// <summary>
    /// Darunter gilt ein Wort als unsicher (orange markiert). Gemessen am harten Test (Lärm, leise, Nuscheln):
    /// drei von vier markierten Wörtern sind wirklich falsch, und zwei Drittel aller Fehler werden markiert.
    /// </summary>
    public const float UnsureBelow = 0.6f;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsUnsure => Confidence is { } c && c < UnsureBelow;

    public CaptionWord Clone() => (CaptionWord)MemberwiseClone();
}

/// <summary>Eine Untertitel-Zeile: was eine Person am Stück sagt, mit Wort-Zeiten.</summary>
public sealed class CaptionLine
{
    public double Start { get; set; }

    public double End { get; set; }

    /// <summary>Id des Sprechers (<see cref="CaptionSpeaker.Id"/>).</summary>
    public string Speaker { get; set; } = "";

    public List<CaptionWord> Words { get; set; } = new();

    public string Text => string.Join(' ', Words.Select(w => w.Text));

    /// <summary>Enthält Wörter, bei denen die Erkennung unsicher war.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasUnsure => Words.Any(w => w.IsUnsure);

    /// <summary>Zeile als geprüft markieren („passt so“): kein Wort gilt mehr als unsicher.</summary>
    public void MarkChecked()
    {
        foreach (var w in Words)
        {
            w.Confidence = null;
        }
    }

    public CaptionLine Clone()
    {
        var copy = (CaptionLine)MemberwiseClone();
        copy.Words = Words.Select(w => w.Clone()).ToList();
        return copy;
    }

    /// <summary>
    /// Text von Hand geändert: neue Wörter, Zeiten gleichmäßig nach Länge verteilt (wie beim Tippen erwartet).
    /// Bleiben die Wörter gleich viele, behalten sie ihre erkannten Zeiten.
    /// </summary>
    public void SetText(string text)
    {
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == Words.Count)
        {
            // Selbst geschrieben = geprüft, nichts mehr unsicher
            for (var i = 0; i < parts.Length; i++)
            {
                Words[i].Text = parts[i];
                Words[i].Confidence = null;
            }

            return;
        }

        Words = Spread(parts, Start, End);
    }

    /// <summary>Wörter gleichmäßig nach Buchstaben auf die Zeit verteilen.</summary>
    public static List<CaptionWord> Spread(IReadOnlyList<string> parts, double start, double end)
    {
        var total = parts.Sum(p => p.Length + 2.0);
        var at = start;
        var words = new List<CaptionWord>();
        foreach (var p in parts)
        {
            var length = total > 0 ? (end - start) * (p.Length + 2) / total : 0;
            words.Add(new CaptionWord { Text = p, Start = at, End = at + length });
            at += length;
        }

        return words;
    }
}

/// <summary>Eine Person in den Untertiteln (Name und Farbe einstellbar).</summary>
public sealed class CaptionSpeaker
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>Farbe als "#RRGGBB".</summary>
    public string Color { get; set; } = "#FFD54A";

    /// <summary>Tonspur, aus der die Person kommt (0-basiert).</summary>
    public int Track { get; set; }

    /// <summary>Ausgeblendet: ihre Zeilen bleiben gespeichert, erscheinen aber nicht im Video.</summary>
    public bool Hidden { get; set; }

    public CaptionSpeaker Clone() => (CaptionSpeaker)MemberwiseClone();
}

/// <summary>Wie die Wörter erscheinen.</summary>
public enum CaptionMode
{
    /// <summary>Wort für Wort: Wörter erscheinen, wenn sie gesagt werden, das aktuelle leuchtet in der Farbe der Person.</summary>
    Word,

    /// <summary>Ganze Zeile auf einmal, nichts hervorgehoben.</summary>
    Line,

    /// <summary>Ganze Zeile sichtbar, das gerade gesprochene Wort leuchtet in der Farbe der Person.</summary>
    Color,
}

/// <summary>Wie Wörter und Zeilen erscheinen.</summary>
public enum CaptionAnim
{
    /// <summary>Wort ploppt weich rein (wächst mit kleinem Überschwingen).</summary>
    Pop,

    /// <summary>Wort gleitet von unten rein und blendet ein.</summary>
    Slide,

    /// <summary>Sofort, ohne Bewegung.</summary>
    None,
}

/// <summary>Einstellungen und Ergebnis eines Untertitel-Objekts.</summary>
public sealed class CaptionData
{
    public const double MinSize = 16;
    public const double MaxSize = 120;
    public const double MaxOutline = 10;

    /// <summary>Tonspuren, die abgehört werden (0-basiert).</summary>
    public List<int> Tracks { get; set; } = new();

    /// <summary>Spuren, auf denen immer nur eine Person spricht (Mikro): keine Stimmen-Trennung nötig.</summary>
    public List<int> SingleSpeakerTracks { get; set; } = new();

    /// <summary>"auto", "de", "en" …</summary>
    public string Language { get; set; } = "auto";

    /// <summary>Welches Sprachmodell (<see cref="Media.Speech.SpeechModels"/>): "fast" oder "accurate".</summary>
    public string Quality { get; set; } = "accurate";

    /// <summary>Alt (bis Runde 1): Stimmen unterscheiden an/aus. Jetzt pro Spur über <see cref="SingleSpeakerTracks"/> („1 Person“ / „Mehrere“).</summary>
    public bool Diarize { get; set; } = true;

    public List<CaptionLine> Lines { get; set; } = new();

    public List<CaptionSpeaker> Speakers { get; set; } = new();

    /// <summary>Bereich, für den zuletzt erkannt wurde (null = noch nie).</summary>
    public double? RecognizedStart { get; set; }

    public double? RecognizedEnd { get; set; }

    // ---------- Aussehen ----------

    /// <summary>Schrift (<see cref="CaptionFonts"/>).</summary>
    public string Font { get; set; } = CaptionFonts.Default;

    /// <summary>Schriftgröße in Pixeln bei 1080p (wird mit der Bildhöhe skaliert).</summary>
    public double Size { get; set; } = 64;

    /// <summary>Umrandung in Pixeln bei 1080p.</summary>
    public double Outline { get; set; } = 4;

    /// <summary>Grundfarbe des Texts "#RRGGBB".</summary>
    public string Color { get; set; } = "#FFFFFF";

    /// <summary>Dunkler Kasten hinter dem Text.</summary>
    public bool Box { get; set; }

    public CaptionMode Mode { get; set; } = CaptionMode.Word;

    public CaptionAnim Anim { get; set; } = CaptionAnim.Pop;

    /// <summary>Gewählte Vorlage (<see cref="CaptionPresets"/>), null = eigene Einstellung.</summary>
    public string? Preset { get; set; }

    /// <summary>Namen vor den Text schreiben ("Kev: …").</summary>
    public bool Names { get; set; }

    /// <summary>Alles in Großbuchstaben.</summary>
    public bool Caps { get; set; }

    /// <summary>Höhe der Mitte des Texts als Anteil des Bildes (0 = oben, 1 = unten).</summary>
    public double PosY { get; set; } = 0.84;

    public bool IsRecognized => RecognizedStart != null;

    public CaptionData Clone()
    {
        var copy = (CaptionData)MemberwiseClone();
        copy.Tracks = Tracks.ToList();
        copy.SingleSpeakerTracks = SingleSpeakerTracks.ToList();
        copy.Lines = Lines.Select(l => l.Clone()).ToList();
        copy.Speakers = Speakers.Select(s => s.Clone()).ToList();
        return copy;
    }

    public CaptionSpeaker? FindSpeaker(string id) => Speakers.FirstOrDefault(s => s.Id == id);

    public void Normalize()
    {
        static double Finite(double v, double fallback) => double.IsFinite(v) ? v : fallback;
        Tracks = (Tracks ?? new()).Where(t => t >= 0).Distinct().OrderBy(t => t).ToList();
        SingleSpeakerTracks = (SingleSpeakerTracks ?? new()).Where(t => t >= 0).Distinct().ToList();
        Language = string.IsNullOrWhiteSpace(Language) ? "auto" : Language.Trim().ToLowerInvariant();
        Quality = Quality == "fast" ? "fast" : "accurate";
        Lines = (Lines ?? new()).Where(l => l != null).ToList();
        foreach (var line in Lines)
        {
            line.Words = (line.Words ?? new()).Where(w => w != null && !string.IsNullOrWhiteSpace(w.Text)).ToList();
            line.Speaker ??= "";
            if (!double.IsFinite(line.Start) || !double.IsFinite(line.End) || line.End < line.Start)
            {
                line.End = line.Start;
            }
        }

        Lines.RemoveAll(l => l.Words.Count == 0);
        Lines.Sort((a, b) => a.Start.CompareTo(b.Start));
        Speakers = (Speakers ?? new()).Where(s => s != null && !string.IsNullOrEmpty(s.Id)).GroupBy(s => s.Id).Select(g => g.First()).ToList();
        foreach (var s in Speakers)
        {
            s.Color = OverlayItem.NormalizeColor(s.Color);
            s.Name ??= "";
        }

        Font = CaptionFonts.IsCustom(Font) ? Font : CaptionFonts.Find(Font).Id;
        Size = Math.Clamp(Finite(Size, 64), MinSize, MaxSize);
        Outline = Math.Clamp(Finite(Outline, 4), 0, MaxOutline);
        Color = OverlayItem.NormalizeColor(Color);
        PosY = Math.Clamp(Finite(PosY, 0.84), 0.05, 0.95);
        if (!Enum.IsDefined(Mode))
        {
            Mode = CaptionMode.Word;
        }

        if (!Enum.IsDefined(Anim))
        {
            Anim = CaptionAnim.Pop;
        }

        if (Preset != null && CaptionPresets.Find(Preset) == null)
        {
            Preset = null;
        }
    }

    public bool IsHidden(string speakerId) => FindSpeaker(speakerId)?.Hidden == true;

    /// <summary>Zeilen, die im Bereich des Objekts liegen (die anderen sind erkannt, aber gerade abgeschnitten).</summary>
    public IEnumerable<CaptionLine> LinesIn(double start, double end) =>
        Lines.Where(l => l.Start < end - 0.01 && l.End > start + 0.01);
}

/// <summary>Eine Schrift für Untertitel. Family = Name in der Schriftdatei (die Dateien liegen im Programm unter Fonts/).</summary>
public sealed record CaptionFont(string Id, string Name, string Family, string Category, double Scale = 1);

/// <summary>Die mitgelieferten Schriften (alle frei: SIL OFL bzw. Apache 2.0, Lizenzen in Fonts/Lizenzen).</summary>
public static class CaptionFonts
{
    public const string Default = "bangers";

    public static readonly IReadOnlyList<string> Categories = new[] { "Alle", "Clean", "Fett", "Comic", "Gaming", "Pixel", "Handschrift", "Horror" };

    public static readonly IReadOnlyList<CaptionFont> All = new[]
    {
        new CaptionFont("inter", "Clean", "Clippy Inter", "Clean"),
        new CaptionFont("montserrat", "Montserrat", "Clippy Montserrat", "Clean", 0.95),
        new CaptionFont("oswald", "Oswald", "Clippy Oswald", "Clean", 1.1),
        new CaptionFont("teko", "Teko", "Clippy Teko", "Clean", 1.35),
        new CaptionFont("archivo", "Archivo Black", "Archivo Black", "Clean", 0.95),
        new CaptionFont("anton", "Anton", "Anton", "Fett", 1.1),
        new CaptionFont("bebas", "Bebas Neue", "Bebas Neue", "Fett", 1.3),
        new CaptionFont("bowlby", "Bowlby", "Bowlby One SC", "Fett", 0.85),
        new CaptionFont("rubikmono", "Rubik Mono", "Rubik Mono One", "Fett", 0.75),
        new CaptionFont("bungee", "Bungee", "Bungee", "Fett", 0.8),
        new CaptionFont("bangers", "Bangers", "Bangers", "Comic", 1.2),
        new CaptionFont("luckiest", "Luckiest Guy", "Luckiest Guy", "Comic", 0.95),
        new CaptionFont("lilita", "Lilita One", "Lilita One", "Comic", 1.05),
        new CaptionFont("titan", "Titan One", "Titan One", "Comic", 0.9),
        new CaptionFont("fredoka", "Fredoka", "Clippy Fredoka", "Comic"),
        new CaptionFont("michroma", "Michroma", "Michroma", "Gaming", 0.75),
        new CaptionFont("audiowide", "Audiowide", "Audiowide", "Gaming", 0.85),
        new CaptionFont("russo", "Russo One", "Russo One", "Gaming", 0.95),
        new CaptionFont("blackops", "Black Ops", "Black Ops One", "Gaming", 0.95),
        new CaptionFont("righteous", "Righteous", "Righteous", "Gaming"),
        new CaptionFont("pressstart", "Pixel", "Press Start 2P", "Pixel", 0.55),
        new CaptionFont("silkscreen", "Silkscreen", "Silkscreen", "Pixel", 0.8),
        new CaptionFont("vt323", "Terminal", "VT323", "Pixel", 1.4),
        new CaptionFont("marker", "Marker", "Permanent Marker", "Handschrift", 0.95),
        new CaptionFont("caveat", "Pinsel", "Caveat Brush", "Handschrift", 1.25),
        new CaptionFont("pacifico", "Pacifico", "Pacifico", "Handschrift", 0.9),
        new CaptionFont("creepster", "Creepster", "Creepster", "Horror", 1.15),
        new CaptionFont("nosifer", "Nosifer", "Nosifer", "Horror", 0.65),
    };

    /// <summary>Eigene Schrift-Datei: Id = „datei:“ + Dateiname im Schriften-Ordner.</summary>
    public const string CustomPrefix = "datei:";

    public static bool IsCustom(string? id) => id != null && id.StartsWith(CustomPrefix, StringComparison.Ordinal) && id.Length > CustomPrefix.Length;

    public static string CustomId(string fileName) => CustomPrefix + fileName;

    public static string CustomFile(string id) => id[CustomPrefix.Length..];

    public static CaptionFont Find(string? id) => All.FirstOrDefault(f => f.Id == id) ?? All.First(f => f.Id == Default);

    public static IEnumerable<CaptionFont> InCategory(string category) =>
        category == "Alle" ? All : All.Where(f => f.Category == category);
}

/// <summary>Fertige Stil-Vorlage (setzt Schrift, Anzeige, Animation, Größe, Umriss, Kasten, Farbe, Großbuchstaben).</summary>
public sealed record CaptionPreset(string Id, string Name, string Font, CaptionMode Mode, CaptionAnim Anim, double Size, double Outline, bool Box, bool Caps, string Color = "#FFFFFF")
{
    public void ApplyTo(CaptionData data)
    {
        data.Font = Font;
        data.Mode = Mode;
        data.Anim = Anim;
        data.Size = Size;
        data.Outline = Outline;
        data.Box = Box;
        data.Caps = Caps;
        data.Color = Color;
        data.Preset = Id;
    }

    /// <summary>Passt die Einstellung (noch) genau zur Vorlage?</summary>
    public bool Matches(CaptionData data) =>
        data.Font == Font && data.Mode == Mode && data.Anim == Anim && Math.Abs(data.Size - Size) < 0.5
        && Math.Abs(data.Outline - Outline) < 0.05 && data.Box == Box && data.Caps == Caps
        && string.Equals(data.Color, Color, StringComparison.OrdinalIgnoreCase);
}

public static class CaptionPresets
{
    public static readonly IReadOnlyList<CaptionPreset> All = new[]
    {
        new CaptionPreset("tiktok", "TikTok", "montserrat", CaptionMode.Word, CaptionAnim.Pop, 56, 5, false, true),
        new CaptionPreset("klassisch", "Klassisch", "inter", CaptionMode.Line, CaptionAnim.Slide, 40, 0, true, false),
        new CaptionPreset("gaming", "Gaming", "russo", CaptionMode.Color, CaptionAnim.Pop, 50, 4, false, true),
        new CaptionPreset("comic", "Comic", "bangers", CaptionMode.Word, CaptionAnim.Pop, 62, 5, false, false),
        new CaptionPreset("meme", "Meme", "anton", CaptionMode.Line, CaptionAnim.None, 60, 6, false, true),
        new CaptionPreset("minimal", "Minimal", "inter", CaptionMode.Color, CaptionAnim.Slide, 36, 2, false, false),
    };

    public static CaptionPreset? Find(string? id) => All.FirstOrDefault(p => p.Id == id);
}

/// <summary>Aussehen eines Worts zu einer Zeit: Deckkraft, Größe, Versatz nach unten (in Schriftgrößen), wie stark es leuchtet (0..1).</summary>
public readonly record struct CaptionLook(double Opacity, double Scale, double Offset, double Glow)
{
    public static readonly CaptionLook Rest = new(1, 1, 0, 0);

    /// <summary>Gerundet, um gleiche Bilder zu erkennen (Vorschau zeichnet nur bei Änderung neu, Export macht nur ein PNG).</summary>
    public string Key => $"{Opacity:0.00};{Scale:0.000};{Offset:0.000};{Glow:0.00}";
}

/// <summary>Was zu einer Zeit zu sehen ist: eine Zeile, wie viele Wörter schon gesagt sind und welches gerade.</summary>
public readonly record struct CaptionShown(int Line, int Spoken, int Current);

/// <summary>Ein Abschnitt, in dem sich das Bild der Untertitel nicht ändert (für den Export als ein Bild, gezeichnet zur Zeit <see cref="Time"/>).</summary>
public sealed record CaptionState(double Start, double End, IReadOnlyList<CaptionShown> Lines, string Key, double Time)
{
    public bool IsEmpty => Lines.Count == 0;
}

/// <summary>Zeitliche Logik der Untertitel: welche Zeilen wann zu sehen sind und wie sie gerade aussehen. Vorschau und Export rechnen gleich.</summary>
public static class CaptionTiming
{
    /// <summary>So lange bleibt eine Zeile nach dem letzten Wort stehen (wenn nichts Neues kommt).</summary>
    public const double Hold = 0.6;

    /// <summary>Höchstens so viele Zeilen gleichzeitig (reden zwei durcheinander).</summary>
    public const int MaxLines = 2;

    /// <summary>Dauer der Bewegungen (Sekunden): Pop, Gleiten, Farbe wechseln, Zeile ein-/ausblenden.</summary>
    public const double PopTime = 0.26;
    public const double SlideTime = 0.22;
    public const double GlowTime = 0.16;
    public const double LineIn = 0.2;
    public const double LineOut = 0.15;

    /// <summary>Bilder pro Sekunde, mit denen der Export Bewegungen zeichnet.</summary>
    public const double ExportSteps = 30;

    /// <summary>So stark wächst das leuchtende Wort.</summary>
    public static double GlowScale(CaptionData data) => data.Anim == CaptionAnim.None ? 1 : data.Mode == CaptionMode.Word ? 1.1 : 1.06;

    /// <summary>Zeilen, die zur Zeit t zu sehen sind (älteste zuerst), mit Stand der Wörter. Ausgeblendete Personen fehlen.</summary>
    public static IReadOnlyList<CaptionShown> At(OverlayItem item, double t)
    {
        if (item.Caption is not { } data || t < item.Start || t >= item.End)
        {
            return Array.Empty<CaptionShown>();
        }

        var lines = data.Lines;
        var shown = new List<CaptionShown>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Start >= item.End || line.End <= item.Start || t < line.Start || t >= VisibleUntil(lines, i) || data.IsHidden(line.Speaker))
            {
                continue;
            }

            var spoken = 0;
            while (spoken < line.Words.Count && line.Words[spoken].Start <= t)
            {
                spoken++;
            }

            // Aktuelles Wort: das zuletzt angefangene, solange die Zeile noch läuft
            var current = spoken > 0 && t < line.End + 0.05 ? spoken - 1 : -1;
            shown.Add(new CaptionShown(i, Math.Max(1, spoken), current));
        }

        return shown.Count > MaxLines ? shown.Skip(shown.Count - MaxLines).ToList() : shown;
    }

    /// <summary>Bis wann Zeile i stehen bleibt: Ende + Nachlauf, aber nur bis die nächste Zeile derselben Person anfängt.</summary>
    public static double VisibleUntil(IReadOnlyList<CaptionLine> lines, int i)
    {
        var line = lines[i];
        var until = line.End + Hold;
        for (var k = i + 1; k < lines.Count; k++)
        {
            if (lines[k].Speaker == line.Speaker && lines[k].Start >= line.Start)
            {
                until = Math.Min(until, Math.Max(line.End, lines[k].Start));
                break;
            }
        }

        return until;
    }

    /// <summary>Bis wann Wort wi „gerade gesprochen“ ist (dann kommt das nächste, beim letzten: Zeilenende).</summary>
    public static double CurrentUntil(CaptionLine line, int wi) =>
        wi + 1 < line.Words.Count ? line.Words[wi + 1].Start : line.End + 0.05;

    /// <summary>Aussehen jedes Worts einer angezeigten Zeile zur Zeit t (Deckkraft 0 = noch nicht da).</summary>
    public static CaptionLook[] Looks(CaptionData data, int lineIndex, double t)
    {
        var line = data.Lines[lineIndex];
        var looks = new CaptionLook[line.Words.Count];
        var anim = data.Anim;
        var moving = anim != CaptionAnim.None;
        var peak = GlowScale(data);
        var lineIn = moving ? Clamp01((t - line.Start) / LineIn) : 1;
        var lineOut = moving ? Clamp01((VisibleUntil(data.Lines, lineIndex) - t) / LineOut) : 1;
        for (var wi = 0; wi < looks.Length; wi++)
        {
            var word = line.Words[wi];
            double opacity = 1, scale = 1, offset = 0, glow = 0;
            if (data.Mode != CaptionMode.Line)
            {
                var from = word.Start;
                var until = CurrentUntil(line, wi);
                if (!moving)
                {
                    glow = t >= from && t < until ? 1 : 0;
                }
                else if (t >= from)
                {
                    glow = Math.Min(Clamp01((t - from) / GlowTime), 1 - Clamp01((t - until) / GlowTime));
                }
            }

            if (data.Mode == CaptionMode.Word)
            {
                var age = t - word.Start;
                if (age < 0)
                {
                    looks[wi] = new CaptionLook(0, 1, 0, 0);
                    continue;
                }

                switch (anim)
                {
                    case CaptionAnim.Pop:
                        scale = 0.4 + 0.6 * EaseOutBack(Clamp01(age / PopTime));
                        opacity = Clamp01(age / 0.12);
                        break;
                    case CaptionAnim.Slide:
                        var e = EaseOutCubic(Clamp01(age / SlideTime));
                        offset = 0.35 * (1 - e);
                        opacity = e;
                        break;
                }
            }
            else if (moving)
            {
                // Ganze Zeile kommt zusammen rein
                switch (anim)
                {
                    case CaptionAnim.Pop:
                        scale = 0.85 + 0.15 * EaseOutBack(lineIn);
                        break;
                    case CaptionAnim.Slide:
                        offset = 0.35 * (1 - EaseOutCubic(lineIn));
                        break;
                }

                opacity = EaseOutCubic(lineIn);
            }

            scale *= 1 + (peak - 1) * Smooth(glow);
            opacity *= EaseOutCubic(lineOut);
            looks[wi] = new CaptionLook(Math.Round(opacity, 3), Math.Round(scale, 4), Math.Round(offset, 4), Math.Round(glow, 3));
        }

        return looks;
    }

    /// <summary>Schlüssel für das Bild zur Zeit t (gleich = gleiches Bild).</summary>
    public static string KeyOf(CaptionData data, IReadOnlyList<CaptionShown> shown, double t) =>
        string.Join('|', shown.Select(s => s.Line + ":" + string.Join(',', Looks(data, s.Line, t).Select(l => l.Key))));

    /// <summary>
    /// Zerlegt das Objekt in Abschnitte mit gleichem Bild (leere Abschnitte inklusive), lückenlos von Start bis End.
    /// Während einer Bewegung wird in <see cref="ExportSteps"/> Schritten pro Sekunde zerlegt. Daraus macht der Export eine Bildfolge.
    /// </summary>
    public static List<CaptionState> States(OverlayItem item)
    {
        var result = new List<CaptionState>();
        if (item.Caption is not { } data || item.End <= item.Start)
        {
            return result;
        }

        var times = new SortedSet<double> { item.Start, item.End };
        var lines = data.Lines;
        var moving = data.Anim != CaptionAnim.None;
        var step = 1 / ExportSteps;
        void Add(double t)
        {
            if (t > item.Start && t < item.End)
            {
                times.Add(Math.Round(t, 4));
            }
        }

        void Steps(double from, double length)
        {
            Add(from);
            if (!moving)
            {
                return;
            }

            for (var k = 1; k * step < length + step * 0.5; k++)
            {
                Add(from + k * step);
            }
        }

        var wordTime = data.Anim == CaptionAnim.Pop ? PopTime : SlideTime;
        for (var i = 0; i < lines.Count; i++)
        {
            if (data.IsHidden(lines[i].Speaker))
            {
                continue;
            }

            var until = VisibleUntil(lines, i);
            Steps(lines[i].Start, LineIn);
            Add(lines[i].End + 0.05);
            Steps(until - LineOut, LineOut);
            Add(until);
            for (var wi = 0; wi < lines[i].Words.Count; wi++)
            {
                Steps(lines[i].Words[wi].Start, Math.Max(wordTime, GlowTime));
                Steps(CurrentUntil(lines[i], wi), GlowTime);
            }
        }

        var list = times.ToList();
        for (var k = 0; k + 1 < list.Count; k++)
        {
            var (a, b) = (list[k], list[k + 1]);
            if (b - a < 0.0005)
            {
                continue;
            }

            var mid = a + (b - a) / 2;
            var shown = At(item, mid);
            var key = KeyOf(data, shown, mid);
            if (result.Count > 0 && result[^1].Key == key)
            {
                result[^1] = result[^1] with { End = b };
            }
            else
            {
                result.Add(new CaptionState(a, b, shown, key, mid));
            }
        }

        return result;
    }

    private static double Clamp01(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v, 0, 1);

    private static double EaseOutCubic(double p) => 1 - Math.Pow(1 - p, 3);

    private static double Smooth(double p) => p * p * (3 - 2 * p);

    /// <summary>Weiches Ankommen mit kleinem Überschwingen (wie CSS cubic-bezier(.34,1.56,.64,1)).</summary>
    private static double EaseOutBack(double p)
    {
        const double c1 = 1.70158;
        const double c3 = c1 + 1;
        return 1 + c3 * Math.Pow(p - 1, 3) + c1 * Math.Pow(p - 1, 2);
    }
}
