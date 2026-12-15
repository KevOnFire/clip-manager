using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipManager.Core;
using ClipManager.Core.Editing;

namespace ClipManager.Editor;

/// <summary>
/// Zeichnet Untertitel (Vorschau und Export gleich): Wörter mit Umriss, aktuelles Wort in der Farbe der Person,
/// optional Kasten und Namen. Größen sind auf 1080 Pixel Bildhöhe bezogen und werden mit dem Bild skaliert.
/// </summary>
public static class CaptionVisuals
{
    private static readonly Dictionary<string, FontFamily?> CustomFamilies = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, FontFamily> BuiltIn = new();

    /// <summary>Schrift zu einer Id: mitgeliefert (Fonts/ im Programm) oder eigene Datei.</summary>
    public static FontFamily FamilyOf(string id)
    {
        if (CaptionFonts.IsCustom(id) && CustomFamily(CaptionFonts.CustomFile(id)) is { } custom)
        {
            return custom;
        }

        var font = CaptionFonts.Find(id);
        if (!BuiltIn.TryGetValue(font.Id, out var family))
        {
            family = new FontFamily(new Uri("pack://application:,,,/"), "./Fonts/#" + font.Family);
            BuiltIn[font.Id] = family;
        }

        return family;
    }

    /// <summary>Größen-Ausgleich der Schrift (manche Schriften wirken bei gleicher Größe viel kleiner).</summary>
    public static double ScaleOf(string id) => CaptionFonts.IsCustom(id) ? 1 : CaptionFonts.Find(id).Scale;

    /// <summary>Anzeigename der Schrift (eigene Dateien: Name aus der Datei).</summary>
    public static string NameOf(string id) =>
        CaptionFonts.IsCustom(id) ? CustomName(CaptionFonts.CustomFile(id)) ?? Path.GetFileNameWithoutExtension(CaptionFonts.CustomFile(id)) : CaptionFonts.Find(id).Name;

    /// <summary>Eigene Schrift aus dem Schriften-Ordner laden (gemerkt). Null, wenn die Datei fehlt oder kaputt ist.</summary>
    public static FontFamily? CustomFamily(string fileName)
    {
        if (CustomFamilies.TryGetValue(fileName, out var cached))
        {
            return cached;
        }

        FontFamily? family = null;
        try
        {
            var path = Path.Combine(App.CaptionFontFolder, fileName);
            if (File.Exists(path) && CustomName(fileName) is { } name)
            {
                var folder = new Uri(App.CaptionFontFolder.TrimEnd('\\', '/') + "/");
                family = new FontFamily(folder, "./" + Uri.EscapeDataString(fileName) + "#" + name);
            }
        }
        catch (Exception ex) when (ex is IOException or UriFormatException or ArgumentException or NotSupportedException)
        {
            Log.Error($"Schrift \"{fileName}\" konnte nicht geladen werden", ex);
        }

        CustomFamilies[fileName] = family;
        return family;
    }

    /// <summary>Familienname, der in der Schriftdatei steht.</summary>
    public static string? CustomName(string fileName)
    {
        try
        {
            var path = Path.Combine(App.CaptionFontFolder, fileName);
            if (!File.Exists(path))
            {
                return null;
            }

            var glyphs = new GlyphTypeface(new Uri(path));
            return glyphs.FamilyNames.TryGetValue(CultureInfo.GetCultureInfo("en-US"), out var en) ? en : glyphs.FamilyNames.Values.FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or FileFormatException or UriFormatException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Eigene Schrift übernehmen: Kopie in den Schriften-Ordner. Gibt die Id zurück oder null.</summary>
    public static string? ImportFont(string file)
    {
        Directory.CreateDirectory(App.CaptionFontFolder);
        var name = Path.GetFileName(file);
        var target = Path.Combine(App.CaptionFontFolder, name);
        if (!string.Equals(Path.GetFullPath(file), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(file, target, overwrite: true);
        }

        CustomFamilies.Remove(name);
        return CustomName(name) != null ? CaptionFonts.CustomId(name) : null;
    }

    public static Color ColorOf(string? hex) => OverlayVisuals.ParseColor(hex ?? "#FFFFFF");

    private sealed record Token(string Text, Color Fill, CaptionLook Look, int Line);

    /// <summary>Ergebnis: Zeichnung im Bild-Koordinatensystem und der Bereich, den sie bedeckt.</summary>
    public sealed record Layout(DrawingGroup Drawing, Rect Bounds);

    /// <summary>
    /// Untertitel für die angezeigten Zeilen zur Zeit t in einem Bild der Größe w×h zeichnen. Jedes Wort bekommt sein
    /// Aussehen aus <see cref="CaptionTiming.Looks"/> (einblenden, ploppen, gleiten, leuchten), die Plätze bleiben fest,
    /// damit nichts springt, wenn Wörter dazukommen.
    /// </summary>
    public static Layout? Build(CaptionData data, IReadOnlyList<CaptionShown> shown, double t, double w, double h, double pixelsPerDip = 1)
    {
        if (shown.Count == 0 || w < 2 || h < 2)
        {
            return null;
        }

        var scale = h / 1080.0;
        var family = FamilyOf(data.Font);
        var typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var size = Math.Max(4, data.Size * ScaleOf(data.Font) * scale);
        var baseColor = ColorOf(data.Color);

        // Wörter aller Zeilen in Bausteine zerlegen
        var tokens = new List<Token>();
        for (var li = 0; li < shown.Count; li++)
        {
            var s = shown[li];
            if (s.Line < 0 || s.Line >= data.Lines.Count)
            {
                continue;
            }

            var line = data.Lines[s.Line];
            var looks = CaptionTiming.Looks(data, s.Line, t);
            var speakerColor = ColorOf(data.FindSpeaker(line.Speaker)?.Color ?? "#FFD54A");
            if (data.Names && data.FindSpeaker(line.Speaker) is { Name: { Length: > 0 } name } && looks.Length > 0)
            {
                var first = looks[0];
                var nameLook = data.Mode == CaptionMode.Word ? first with { Scale = 1, Glow = 0 } : first with { Glow = 0 };
                tokens.Add(new Token(Shape(name, data) + ":", speakerColor, nameLook, li));
            }

            for (var wi = 0; wi < line.Words.Count; wi++)
            {
                var look = looks[wi];
                tokens.Add(new Token(Shape(line.Words[wi].Text, data), Mix(baseColor, speakerColor, look.Glow), look, li));
            }
        }

        if (tokens.Count == 0)
        {
            return null;
        }

        // Umbrechen: jede angezeigte Zeile für sich, höchstens 90 % der Bildbreite
        var maxWidth = w * 0.9;
        var space = Measure(" ", typeface, size, pixelsPerDip).WidthIncludingTrailingWhitespace;
        var rows = new List<List<(Token Token, FormattedText Text)>>();
        var rowLine = new List<int>();
        List<(Token, FormattedText)>? row = null;
        double rowWidth = 0;
        foreach (var token in tokens)
        {
            var text = Measure(token.Text, typeface, size, pixelsPerDip);
            var width = text.WidthIncludingTrailingWhitespace;
            if (row == null || rowLine[^1] != token.Line || (row.Count > 0 && rowWidth + space + width > maxWidth))
            {
                row = new List<(Token, FormattedText)>();
                rows.Add(row);
                rowLine.Add(token.Line);
                rowWidth = 0;
            }

            rowWidth += (row.Count > 0 ? space : 0) + width;
            row.Add((token, text));
        }

        var rowHeight = size * 1.18;
        var lineGap = size * 0.22;
        var totalHeight = rows.Count * rowHeight + (shown.Count - 1) * lineGap;
        var top = Math.Clamp(data.PosY * h - totalHeight / 2, 4, Math.Max(4, h - totalHeight - 4));
        var stroke = data.Outline * scale * 2;
        var pen = stroke > 0.1 ? new Pen(Brushes.Black, stroke) { LineJoin = PenLineJoin.Round } : null;
        pen?.Freeze();

        var boxes = new DrawingGroup();
        var outlines = new DrawingGroup();
        var fills = new DrawingGroup();
        var bounds = Rect.Empty;
        var y = top;
        for (var r = 0; r < rows.Count; r++)
        {
            if (r > 0 && rowLine[r] != rowLine[r - 1])
            {
                y += lineGap;
            }

            var widths = rows[r].Select(t => t.Text.WidthIncludingTrailingWhitespace).ToList();
            var total = widths.Sum() + space * (rows[r].Count - 1);
            var x = (w - total) / 2;
            var rowRect = new Rect(x, y, total, rowHeight);
            var rowOpacity = rows[r].Max(t => t.Token.Look.Opacity);
            if (data.Box && rowOpacity > 0.005)
            {
                var pad = size * 0.22;
                var box = new Rect(rowRect.X - pad, rowRect.Y - pad * 0.3, rowRect.Width + pad * 2, rowRect.Height + pad * 0.6);
                var boxGroup = new DrawingGroup { Opacity = rowOpacity };
                using (var ctx = boxGroup.Open())
                {
                    ctx.DrawRoundedRectangle(Frozen(Color.FromArgb(0xB4, 0, 0, 0)), null, box, size * 0.18, size * 0.18);
                }

                boxes.Children.Add(boxGroup);
                bounds.Union(box);
            }

            for (var i = 0; i < rows[r].Count; i++)
            {
                var (token, text) = rows[r][i];
                var look = token.Look;
                if (look.Opacity > 0.005)
                {
                    var origin = new Point(x, y + (rowHeight - text.Height) / 2);
                    var geometry = text.BuildGeometry(origin);
                    var center = new Point(x + widths[i] / 2, y + rowHeight / 2);
                    var transform = new TransformGroup();
                    if (Math.Abs(look.Scale - 1) > 0.0005)
                    {
                        transform.Children.Add(new ScaleTransform(look.Scale, look.Scale, center.X, center.Y));
                    }

                    if (Math.Abs(look.Offset) > 0.0005)
                    {
                        transform.Children.Add(new TranslateTransform(0, look.Offset * size));
                    }

                    if (transform.Children.Count > 0)
                    {
                        geometry.Transform = transform;
                    }

                    geometry.Freeze();
                    var opacity = Math.Clamp(look.Opacity, 0, 1);
                    if (pen != null)
                    {
                        outlines.Children.Add(Faded(new GeometryDrawing(null, pen, geometry), opacity));
                    }

                    fills.Children.Add(Faded(new GeometryDrawing(Frozen(token.Fill), null, geometry), opacity));
                    var b = geometry.Bounds;
                    if (!b.IsEmpty)
                    {
                        b.Inflate(stroke, stroke);
                        bounds.Union(b);
                    }
                }

                x += widths[i] + space;
            }

            y += rowHeight;
        }

        var group = new DrawingGroup();
        group.Children.Add(boxes);
        group.Children.Add(outlines);
        group.Children.Add(fills);
        group.Freeze();
        if (bounds.IsEmpty)
        {
            bounds = new Rect(w * 0.05, top, w * 0.9, totalHeight);
        }

        return new Layout(group, bounds);
    }

    private static Drawing Faded(Drawing drawing, double opacity)
    {
        if (opacity >= 0.999)
        {
            return drawing;
        }

        var group = new DrawingGroup { Opacity = opacity };
        group.Children.Add(drawing);
        return group;
    }

    private static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        if (t <= 0)
        {
            return a;
        }

        if (t >= 1)
        {
            return b;
        }

        byte L(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return Color.FromArgb(L(a.A, b.A), L(a.R, b.R), L(a.G, b.G), L(a.B, b.B));
    }

    /// <summary>Bereich, in dem die Untertitel liegen (zum Anfassen in der Vorschau), auch wenn gerade nichts gesagt wird.</summary>
    public static Rect GrabArea(CaptionData data, double w, double h)
    {
        var size = data.Size * ScaleOf(data.Font) * h / 1080.0;
        var height = Math.Max(24, size * 1.4);
        return new Rect(w * 0.1, Math.Clamp(data.PosY * h - height / 2, 0, Math.Max(0, h - height)), w * 0.8, height);
    }

    private static string Shape(string text, CaptionData data) =>
        data.Caps ? text.ToUpper(CultureInfo.CurrentCulture) : text;

    private static FormattedText Measure(string text, Typeface typeface, double size, double pixelsPerDip) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, Brushes.White, pixelsPerDip);

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>
    /// Export: alle Abschnitte mit gleichem Bild als PNGs (Größe = Bereich, den alle zusammen bedecken), dazu die
    /// Bildfolge-Liste für FFmpeg. Gleiche Bilder werden nur einmal gezeichnet.
    /// </summary>
    public static (string ListPath, int X, int Y)? RenderSequence(OverlayItem item, int width, int height, string folder)
    {
        if (item.Caption is not { } data)
        {
            return null;
        }

        var states = CaptionTiming.States(item);
        if (states.Count == 0 || states.All(s => s.IsEmpty))
        {
            return null;
        }

        var layouts = new Dictionary<string, Layout?>();
        var area = Rect.Empty;
        foreach (var state in states.Where(s => !s.IsEmpty))
        {
            if (!layouts.ContainsKey(state.Key))
            {
                var layout = Build(data, state.Lines, state.Time, width, height);
                layouts[state.Key] = layout;
                if (layout != null)
                {
                    area.Union(layout.Bounds);
                }
            }
        }

        if (area.IsEmpty)
        {
            return null;
        }

        var x = (int)Math.Clamp(Math.Floor(area.X) - 2, 0, width - 2);
        var y = (int)Math.Clamp(Math.Floor(area.Y) - 2, 0, height - 2);
        var w = (int)Math.Clamp(Math.Ceiling(area.Right) + 2 - x, 2, width - x);
        var h = (int)Math.Clamp(Math.Ceiling(area.Bottom) + 2 - y, 2, height - y);
        w -= w % 2;
        h -= h % 2;

        Directory.CreateDirectory(folder);
        var files = new Dictionary<string, string>();
        string FileFor(string key, Layout? layout)
        {
            if (files.TryGetValue(key, out var existing))
            {
                return existing;
            }

            var path = Path.Combine(folder, $"untertitel-{item.Id}-{files.Count:D4}.png");
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
                if (layout != null)
                {
                    dc.PushTransform(new TranslateTransform(-x, -y));
                    dc.DrawDrawing(layout.Drawing);
                    dc.Pop();
                }
            }

            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path))
            {
                encoder.Save(stream);
            }

            files[key] = path;
            return path;
        }

        var entries = new List<(string Path, double Duration)>();
        foreach (var state in states)
        {
            var layout = state.IsEmpty ? null : layouts[state.Key];
            entries.Add((FileFor(state.IsEmpty ? "" : state.Key, layout), state.End - state.Start));
        }

        var list = Path.Combine(folder, $"untertitel-{item.Id}.ffconcat");
        File.WriteAllText(list, Core.Export.ExportCommand.ConcatList(entries));
        return (list, x, y);
    }
}

/// <summary>
/// Untertitel in der Vorschau: liegt über dem Video (nicht gezoomt), zeichnet die Zeilen zur aktuellen Zeit.
/// Mit der Maus nach oben/unten ziehen = Position ändern.
/// </summary>
public sealed class CaptionView : FrameworkElement
{
    private OverlayItem? _item;
    private string _key = "";
    private CaptionVisuals.Layout? _layout;
    private Point? _dragStart;
    private double _dragPosY;

    /// <summary>Das Objekt wurde angeklickt (zum Auswählen / Karte öffnen).</summary>
    public event EventHandler<string>? Pressed;

    /// <summary>Beginn eines Zieh-Vorgangs (für Rückgängig).</summary>
    public event EventHandler<string>? DragStarted;

    /// <summary>Neue Höhe (0..1) beim Ziehen.</summary>
    public event EventHandler<(string Id, double PosY)>? Dragged;

    public OverlayItem? Item => _item;

    /// <summary>Gewählt = gestrichelter Rahmen, damit man sieht, was man zieht.</summary>
    public bool Selected { get; set; }

    public CaptionView()
    {
        Cursor = Cursors.SizeNS;
        ToolTip = "Nach oben oder unten ziehen. Klick = Untertitel bearbeiten";
    }

    /// <summary>Stand setzen; neu gezeichnet wird nur, wenn sich das Bild ändert.</summary>
    public void Show(OverlayItem? item, double t, bool force = false)
    {
        var shown = item != null ? CaptionTiming.At(item, t) : Array.Empty<CaptionShown>();
        var key = item?.Caption is { } d ? $"{item.Id}:{CaptionTiming.KeyOf(d, shown, t)}:{ActualWidth:0}x{ActualHeight:0}:{Selected}" : "";
        if (!force && key == _key && ReferenceEquals(item, _item))
        {
            return;
        }

        _item = item;
        _key = key;
        _layout = item?.Caption is { } data
            ? CaptionVisuals.Build(data, shown, t, ActualWidth, ActualHeight, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            : null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_item?.Caption is not { } data)
        {
            return;
        }

        if (_layout != null)
        {
            dc.DrawDrawing(_layout.Drawing);
        }

        if (Selected || IsMouseOver)
        {
            var area = _layout?.Bounds ?? CaptionVisuals.GrabArea(data, ActualWidth, ActualHeight);
            area.Inflate(6, 4);
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(0xCC, 0x9B, 0x7B, 0xFF)), 1.5) { DashStyle = DashStyles.Dash };
            dc.DrawRoundedRectangle(null, pen, area, 6, 6);
        }
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters p)
    {
        if (_item?.Caption is not { } data)
        {
            return null;
        }

        var area = _layout?.Bounds ?? (Selected ? CaptionVisuals.GrabArea(data, ActualWidth, ActualHeight) : Rect.Empty);
        if (area.IsEmpty)
        {
            return null;
        }

        area.Inflate(6, 4);
        return area.Contains(p.HitPoint) ? new PointHitTestResult(this, p.HitPoint) : null;
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_item?.Caption is not { } data)
        {
            return;
        }

        e.Handled = true;
        _dragStart = e.GetPosition(this);
        _dragPosY = data.PosY;
        Pressed?.Invoke(this, _item.Id);
        DragStarted?.Invoke(this, _item.Id);
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragStart is not { } start || _item == null || ActualHeight < 2)
        {
            return;
        }

        var dy = e.GetPosition(this).Y - start.Y;
        var posY = Math.Round(Math.Clamp(_dragPosY + dy / ActualHeight, 0.05, 0.95), 4);
        Dragged?.Invoke(this, (_item.Id, posY));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragStart != null)
        {
            _dragStart = null;
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragStart = null;
    }
}
