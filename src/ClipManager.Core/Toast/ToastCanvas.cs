using System.Numerics;
using System.Runtime.InteropServices;
using static ClipManager.Core.Toast.GdiPlus;

namespace ClipManager.Core.Toast;

/// <summary>Farbe(n) zum Füllen und Ziehen: einfarbig, Verlauf (2 oder 3 Farben) oder von der Mitte nach außen.</summary>
public readonly record struct Paint(uint C0, uint C1 = 0, uint C2 = 0, int Stops = 1, double X0 = 0, double Y0 = 0, double X1 = 0, double Y1 = 0)
{
    public static implicit operator Paint(uint argb) => new(argb);

    public static Paint Line(double x0, double y0, double x1, double y1, uint a, uint b) => new(a, b, 0, 2, x0, y0, x1, y1);

    public static Paint Line3(double x0, double y0, double x1, double y1, uint a, uint b, uint c) => new(a, b, c, 3, x0, y0, x1, y1);

    internal uint MaxAlpha => Math.Max(C0 >> 24, Stops > 1 ? Math.Max(C1 >> 24, Stops > 2 ? C2 >> 24 : 0) : 0);
}

/// <summary>Kleines Quadrat, Mitte auf X/Y (für viele Punkte auf einmal, <see cref="ToastCanvas.Dots"/>).</summary>
public readonly record struct ToastDot(double X, double Y, double Size, uint Color);

/// <summary>GDI+ an- und abmelden. Solange eins lebt, darf gezeichnet werden (muss vor allen Bildern/Flächen da sein).</summary>
public sealed unsafe class ToastGraphics : IDisposable
{
    private IntPtr _token;

    public ToastGraphics()
    {
        var input = new StartupInput { Version = 1 };
        IntPtr token;
        ToastCanvas.Check(GdiplusStartup(&token, &input, null));
        _token = token;
    }

    public void Dispose()
    {
        if (_token != IntPtr.Zero)
        {
            GdiplusShutdown(_token);
            _token = IntPtr.Zero;
        }
    }
}

/// <summary>Ein Bild (PNG aus dem Programm oder rohe BGRA-Pixel aus FFmpeg).</summary>
public sealed unsafe class ToastImage : IDisposable
{
    private byte* _pixels;

    internal IntPtr Handle { get; private set; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>PNG/JPG aus dem Speicher.</summary>
    public ToastImage(byte[] file)
    {
        fixed (byte* p = file)
        {
            // Kopiert die Daten; GDI+ hält sich am Stream fest, bis das Bild weg ist
            var stream = SHCreateMemStream(p, (uint)file.Length);
            if (stream == IntPtr.Zero)
            {
                throw new OutOfMemoryException();
            }

            IntPtr image;
            var status = GdipCreateBitmapFromStream(stream, &image);
            Marshal.Release(stream);
            ToastCanvas.Check(status);
            Handle = image;
        }

        uint w, h;
        GdipGetImageWidth(Handle, &w);
        GdipGetImageHeight(Handle, &h);
        Width = (int)w;
        Height = (int)h;
    }

    /// <summary>Rohe Pixel (B, G, R, A), ohne Lücken zwischen den Zeilen.</summary>
    public ToastImage(byte[] bgra, int width, int height)
    {
        if (bgra.Length < width * height * 4)
        {
            throw new ArgumentException("Zu wenig Bilddaten", nameof(bgra));
        }

        Width = width;
        Height = height;
        _pixels = (byte*)NativeMemory.Alloc((nuint)(width * height * 4));
        Marshal.Copy(bgra, 0, (IntPtr)_pixels, width * height * 4);
        IntPtr image;
        ToastCanvas.Check(GdipCreateBitmapFromScan0(width, height, width * 4, PixelFormat32bppArgb, _pixels, &image));
        Handle = image;
    }

    /// <summary>
    /// Sauber verkleinerte Kopie. Das große Bild bei jedem Animationsbild neu zu verkleinern kostet unnötig Rechenzeit.
    /// </summary>
    public ToastImage Resized(int width)
    {
        var height = Math.Max(1, (int)Math.Round(width * (double)Height / Width));
        using var canvas = new ToastCanvas(width, height);
        canvas.Image(this, width / 2.0, height / 2.0, width);
        canvas.Flush();
        return new ToastImage(canvas.Pixels, width, height);
    }

    /// <summary>Quadratische Kopie in genau dieser Größe mit runden Ecken (Spiel-Logo). Was nicht quadratisch ist, wird mittig beschnitten.</summary>
    public ToastImage Tile(int side)
    {
        using var small = Resized(Width <= Height ? side : (int)Math.Ceiling(side * (double)Width / Height));
        using var canvas = new ToastCanvas(side, side);
        using var shape = new ToastPath().Round(0, 0, side, side, side * 0.2);
        canvas.FillImage(shape, small, 0, 0, side, side);
        canvas.Flush();
        return new ToastImage(canvas.Pixels, side, side);
    }

    /// <summary>Kopie von fertig gezeichneten Pixeln (vormultipliziert).</summary>
    private ToastImage(IntPtr premultiplied, int width, int height)
    {
        Width = width;
        Height = height;
        var size = (nuint)(width * height * 4);
        _pixels = (byte*)NativeMemory.Alloc(size);
        NativeMemory.Copy((void*)premultiplied, _pixels, size);
        IntPtr image;
        ToastCanvas.Check(GdipCreateBitmapFromScan0(width, height, width * 4, PixelFormat32bppPArgb, _pixels, &image));
        Handle = image;
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            GdipDisposeImage(Handle);
            Handle = IntPtr.Zero;
        }

        if (_pixels != null)
        {
            NativeMemory.Free(_pixels);
            _pixels = null;
        }
    }
}

/// <summary>Umriss aus Linien und Bögen.</summary>
public sealed unsafe class ToastPath : IDisposable
{
    private double _x, _y;
    private bool _open;

    internal IntPtr Handle { get; private set; }

    public ToastPath()
    {
        IntPtr p;
        ToastCanvas.Check(GdipCreatePath(1, &p));
        Handle = p;
    }

    public ToastPath Move(double x, double y)
    {
        GdipStartPathFigure(Handle);
        (_x, _y, _open) = (x, y, true);
        return this;
    }

    public ToastPath Line(double x, double y)
    {
        if (_open)
        {
            GdipAddPathLine(Handle, (float)_x, (float)_y, (float)x, (float)y);
            (_x, _y) = (x, y);
            return this;
        }

        return Move(x, y);
    }

    public ToastPath Close()
    {
        GdipClosePathFigure(Handle);
        _open = false;
        return this;
    }

    public ToastPath Circle(double x, double y, double r)
    {
        GdipStartPathFigure(Handle);
        GdipAddPathArc(Handle, (float)(x - r), (float)(y - r), (float)(2 * r), (float)(2 * r), 0, 360);
        return Close();
    }

    /// <summary>Rechteck mit eigenen Radien pro Ecke (oben links, oben rechts, unten rechts, unten links).</summary>
    public ToastPath Round(double x, double y, double w, double h, double tl, double tr, double br, double bl)
    {
        w = Math.Max(0.01, w);
        h = Math.Max(0.01, h);
        var max = Math.Min(w, h) / 2;
        GdipStartPathFigure(Handle);
        void Corner(double cx, double cy, double r, float start, double px, double py)
        {
            r = Math.Min(r, max);
            if (r <= 0.01)
            {
                GdipAddPathLine(Handle, (float)px, (float)py, (float)px, (float)py);
                return;
            }

            GdipAddPathArc(Handle, (float)(cx - (cx > x + w / 2 ? 2 * r : 0)), (float)(cy - (cy > y + h / 2 ? 2 * r : 0)), (float)(2 * r), (float)(2 * r), start, 90);
        }

        Corner(x, y, tl, 180, x, y);
        Corner(x + w, y, tr, 270, x + w, y);
        Corner(x + w, y + h, br, 0, x + w, y + h);
        Corner(x, y + h, bl, 90, x, y + h);
        return Close();
    }

    public ToastPath Round(double x, double y, double w, double h, double r) => Round(x, y, w, h, r, r, r, r);

    public ToastPath Box(double x, double y, double w, double h) => Move(x, y).Line(x + w, y).Line(x + w, y + h).Line(x, y + h).Close();

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            GdipDeletePath(Handle);
            Handle = IntPtr.Zero;
        }
    }
}

/// <summary>
/// Zeichenfläche für die Einblendung, nach dem Vorbild der Canvas im Browser (die Vorschau der Designs war eine
/// HTML-Seite, die Zeichen-Funktionen sind 1:1 übertragen): Verschieben/Drehen/Größe, Deckkraft, weicher Schatten,
/// Verläufe, Bilder, Schrift. Ergebnis sind Pixel mit vormultiplizierter Deckkraft (B, G, R, A), genau das, was
/// ein durchsichtiges Windows-Fenster und WPF (Pbgra32) haben wollen. Läuft nur unter Windows.
/// </summary>
public sealed unsafe class ToastCanvas : IDisposable
{
    private readonly record struct State(Matrix3x2 Matrix, double Alpha, double ShadowBlur, uint ShadowColor, double ShadowY, ToastRect Clip, uint Gdi);

    private readonly Stack<State> _states = new();
    private readonly Dictionary<(int Weight, int Size, bool Italic), (IntPtr Font, IntPtr Family, int Style, double Ascent, double Middle)> _fonts = new();
    private readonly Dictionary<(string Text, int Size, int Weight, double Step), (float X, float Y)[]> _textDots = new();
    private readonly bool _ownsPixels;
    private readonly byte* _pixels;
    private readonly byte* _shadowPixels;
    private readonly byte[] _blurA;
    private readonly byte[] _blurB;
    private IntPtr _bitmap, _graphics, _shadowBitmap, _shadowGraphics, _matrixHandle, _format;
    private Matrix3x2 _matrix = Matrix3x2.Identity;
    private double _shadowBlur, _shadowY;
    private ToastRect _clip;
    private uint _shadowColor;

    public int Width { get; }

    public int Height { get; }

    public int Stride => Width * 4;

    /// <summary>Deckkraft für alles, was danach gezeichnet wird.</summary>
    public double Alpha { get; set; } = 1;

    /// <summary>Wie viele Pixel eine Einheit des Designs groß ist (für Schatten).</summary>
    public double Unit { get; set; } = 1;

    /// <param name="pixels">Speicher für Breite × Höhe × 4 Bytes, oder 0 = eigener.</param>
    public ToastCanvas(int width, int height, IntPtr pixels = default)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        var size = (nuint)Stride * (nuint)Height;
        _ownsPixels = pixels == IntPtr.Zero;
        _pixels = _ownsPixels ? (byte*)NativeMemory.AllocZeroed(size) : (byte*)pixels;
        _shadowPixels = (byte*)NativeMemory.AllocZeroed(size);
        _blurA = new byte[Width * Height];
        _blurB = new byte[Width * Height];
        _clip = new ToastRect(0, 0, Width, Height);

        IntPtr h;
        Check(GdipCreateBitmapFromScan0(Width, Height, Stride, PixelFormat32bppPArgb, _pixels, &h));
        _bitmap = h;
        Check(GdipCreateBitmapFromScan0(Width, Height, Stride, PixelFormat32bppPArgb, _shadowPixels, &h));
        _shadowBitmap = h;
        _graphics = Graphics(_bitmap);
        _shadowGraphics = Graphics(_shadowBitmap);
        Check(GdipCreateMatrix2(1, 0, 0, 1, 0, 0, &h));
        _matrixHandle = h;
        IntPtr generic;
        GdipStringFormatGetGenericTypographic(&generic);
        Check(GdipCloneStringFormat(generic, &h));
        _format = h;
        // Leerzeichen am Ende mitzählen, nicht umbrechen, nicht abschneiden
        GdipSetStringFormatFlags(_format, 0x800 | 0x1000 | 0x4000);
    }

    public IntPtr Pixels => (IntPtr)_pixels;

    private static IntPtr Graphics(IntPtr bitmap)
    {
        IntPtr g;
        Check(GdipGetImageGraphicsContext(bitmap, &g));
        GdipSetSmoothingMode(g, 4);
        GdipSetPixelOffsetMode(g, 4);
        GdipSetInterpolationMode(g, 7);
        GdipSetTextRenderingHint(g, 4);
        return g;
    }

    internal static void Check(int status)
    {
        if (status != 0)
        {
            throw new InvalidOperationException($"GDI+ meldet Fehler {status}");
        }
    }

    /// <summary>Alles löschen und Einstellungen zurücksetzen (neues Bild der Animation).</summary>
    public void Clear()
    {
        new Span<byte>(_pixels, Stride * Height).Clear();
        while (_states.Count > 0)
        {
            Restore();
        }

        _matrix = Matrix3x2.Identity;
        ApplyMatrix();
        Alpha = 1;
        NoShadow();
    }

    public void Save()
    {
        uint state;
        GdipSaveGraphics(_graphics, &state);
        _states.Push(new State(_matrix, Alpha, _shadowBlur, _shadowColor, _shadowY, _clip, state));
    }

    public void Restore()
    {
        var s = _states.Pop();
        GdipRestoreGraphics(_graphics, s.Gdi);
        (_matrix, Alpha, _shadowBlur, _shadowColor, _shadowY, _clip) = (s.Matrix, s.Alpha, s.ShadowBlur, s.ShadowColor, s.ShadowY, s.Clip);
        ApplyMatrix();
    }

    public void Translate(double x, double y) => Transform(Matrix3x2.CreateTranslation((float)x, (float)y));

    public void Rotate(double radians) => Transform(Matrix3x2.CreateRotation((float)radians));

    public void Scale(double x, double y) => Transform(Matrix3x2.CreateScale((float)x, (float)y));

    private void Transform(Matrix3x2 m)
    {
        _matrix = m * _matrix;
        ApplyMatrix();
    }

    private void ApplyMatrix()
    {
        GdipSetMatrixElements(_matrixHandle, _matrix.M11, _matrix.M12, _matrix.M21, _matrix.M22, _matrix.M31, _matrix.M32);
        GdipSetWorldTransform(_graphics, _matrixHandle);
        GdipSetWorldTransform(_shadowGraphics, _matrixHandle);
    }

    /// <summary>Gedreht/vergrößert um einen Punkt zeichnen.</summary>
    public void At(double x, double y, double scale, double rotation, Action draw)
    {
        if (scale <= 0.001)
        {
            return;
        }

        Save();
        Translate(x, y);
        if (rotation != 0)
        {
            Rotate(rotation);
        }

        Scale(scale, scale);
        draw();
        Restore();
    }

    public void Shadow(double blur, uint color, double offsetY)
    {
        (_shadowBlur, _shadowColor, _shadowY) = (blur, color, offsetY);
    }

    public void NoShadow() => _shadowColor = 0;

    /// <summary>Nur noch innerhalb der Form zeichnen (bis <see cref="Restore"/>).</summary>
    public void Clip(ToastPath path)
    {
        GdipSetClipPath(_graphics, path.Handle, 1);
        RectF r;
        GdipGetPathWorldBounds(path.Handle, &r, _matrixHandle, IntPtr.Zero);
        _clip = _clip.Intersect(new ToastRect(r.X, r.Y, r.W, r.H));
    }

    /// <summary>Alles außer der Form (bis <see cref="Restore"/>).</summary>
    public void ClipOut(ToastPath path) => GdipSetClipPath(_graphics, path.Handle, 4);

    public void Fill(ToastPath path, Paint paint)
    {
        CastShadow(paint.MaxAlpha, Bounds(path, IntPtr.Zero), (g, brush) => GdipFillPath(g, brush, path.Handle));
        WithBrush(paint, brush => GdipFillPath(_graphics, brush, path.Handle));
    }

    /// <param name="drawn">Von jedem Teil-Umriss nur den Anfang ziehen, so lang wie angegeben (unter 0 = ganz).</param>
    public void Stroke(ToastPath path, Paint paint, double width, bool round = false, double drawn = -1)
    {
        if (width <= 0)
        {
            return;
        }

        void Draw(IntPtr g, IntPtr brush)
        {
            var pen = Pen(brush, width, round);
            if (drawn >= 0)
            {
                // Gemessen in Strichbreiten; danach eine Lücke, die länger ist als jeder Umriss
                var dash = stackalloc float[2] { (float)Math.Max(0.01, drawn / width), 100000 };
                GdipSetPenDashArray(pen, dash, 2);
            }

            GdipDrawPath(g, pen, path.Handle);
            GdipDeletePen(pen);
        }

        if (HasShadow)
        {
            var b = Bounds(path, IntPtr.Zero);
            var grow = width * MatrixScale + 2;
            CastShadow(paint.MaxAlpha, new ToastRect(b.X - grow, b.Y - grow, b.W + 2 * grow, b.H + 2 * grow), Draw);
        }

        WithBrush(paint, brush => Draw(_graphics, brush));
    }

    private static IntPtr Pen(IntPtr brush, double width, bool round)
    {
        IntPtr pen;
        Check(GdipCreatePen2(brush, (float)width, 0, &pen));
        if (round)
        {
            GdipSetPenLineCap197819(pen, 2, 2, 0);
            GdipSetPenLineJoin(pen, 2);
        }

        return pen;
    }

    /// <summary>Form mit einem Verlauf von der Mitte (x/y) nach außen füllen, weiter weg als r bleibt sie leer.</summary>
    public void Glow(ToastPath shape, double x, double y, double r, uint inner, uint outer)
    {
        using var circle = new ToastPath().Circle(x, y, r);
        IntPtr brush;
        Check(GdipCreatePathGradientFromPath(circle.Handle, &brush));
        GdipSetPathGradientCenterColor(brush, WithAlpha(inner));
        var c = WithAlpha(outer);
        var count = 1;
        GdipSetPathGradientSurroundColorsWithCount(brush, &c, &count);
        GdipFillPath(_graphics, brush, shape.Handle);
        GdipDeleteBrush(brush);
    }

    /// <summary>Bild mit der Mitte auf x/y, w breit.</summary>
    public void Image(ToastImage image, double x, double y, double w)
    {
        var h = w * image.Height / image.Width;
        var box = TransformBounds(x - w / 2, y - h / 2, w, h);
        CastShadow(255, box, (g, _) => DrawImage(g, image, x - w / 2, y - h / 2, w, h, 1));
        DrawImage(_graphics, image, x - w / 2, y - h / 2, w, h, Alpha);
    }

    private static void DrawImage(IntPtr g, ToastImage image, double x, double y, double w, double h, double alpha)
    {
        var points = stackalloc PointF[3] { new(x, y), new(x + w, y), new(x, y + h) };
        var attributes = alpha < 0.999 ? Attributes(alpha) : IntPtr.Zero;
        GdipDrawImagePointsRect(g, image.Handle, points, 3, 0, 0, image.Width, image.Height, 2, attributes, IntPtr.Zero, IntPtr.Zero);
        if (attributes != IntPtr.Zero)
        {
            GdipDisposeImageAttributes(attributes);
        }
    }

    /// <summary>Bild mit dieser Deckkraft zeichnen.</summary>
    private static IntPtr Attributes(double alpha)
    {
        IntPtr attributes;
        Check(GdipCreateImageAttributes(&attributes));
        var m = stackalloc float[25];
        new Span<float>(m, 25).Clear();
        m[0] = m[6] = m[12] = m[24] = 1;
        m[18] = (float)Math.Clamp(alpha, 0, 1);
        GdipSetImageAttributesColorMatrix(attributes, 0, 1, m, null, 0);
        return attributes;
    }

    /// <summary>Form mit einem Bild füllen, das x/y/w/h ganz ausfüllt (Rand glatt, anders als beim Ausschneiden).</summary>
    /// <param name="stretch">Verzerren statt überstehen lassen.</param>
    public void FillImage(ToastPath path, ToastImage image, double x, double y, double w, double h, bool stretch = false)
    {
        var (kx, ky) = (w / image.Width, h / image.Height);
        if (!stretch)
        {
            kx = ky = Math.Max(kx, ky);
        }

        IntPtr texture, m;
        CastShadow(255, Bounds(path, IntPtr.Zero), (g, brush) => GdipFillPath(g, brush, path.Handle));
        var attributes = Attributes(Alpha);
        // Kachelt gespiegelt, sonst scheint am Rand die gegenüberliegende Seite durch
        GdipSetImageAttributesWrapMode(attributes, 3, 0, 0);
        var status = GdipCreateTextureIA(image.Handle, attributes, 0, 0, image.Width, image.Height, &texture);
        GdipDisposeImageAttributes(attributes);
        Check(status);
        GdipCreateMatrix2((float)kx, 0, 0, (float)ky, (float)(x + (w - image.Width * kx) / 2), (float)(y + (h - image.Height * ky) / 2), &m);
        GdipSetTextureTransform(texture, m);
        GdipFillPath(_graphics, texture, path.Handle);
        GdipDeleteMatrix(m);
        GdipDeleteBrush(texture);
    }

    // ---------- Schrift ----------

    /// <summary>
    /// Text, senkrecht mittig auf y. weight 400–500 normal, 600–650 halbfett, 700 fett, ab 800 sehr fett. Zu langer Text endet mit „…“.
    /// </summary>
    /// <param name="shadowOnly">Nur den Schatten zeichnen, die Schrift kommt extra danach (Buchstaben einzeln: erst alle Schatten).</param>
    public void Text(string text, double x, double y, double size, int weight, Paint paint, bool centered = false, double maxWidth = 0, bool italic = false,
        bool shadowOnly = false)
    {
        if (text.Length == 0)
        {
            return;
        }

        var (font, _, _, ascent, middle) = Font(weight, size, italic);
        var width = Measure(text, font);
        if (maxWidth > 0 && width > maxWidth)
        {
            var cut = text.Length;
            do
            {
                cut--;
                if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
                {
                    cut--;
                }

                width = Measure(text[..Math.Max(0, cut)].TrimEnd() + "…", font);
            }
            while (cut > 1 && width > maxWidth);
            text = text[..Math.Max(0, cut)].TrimEnd() + "…";
        }

        if (centered)
        {
            x -= width / 2;
        }

        var top = y + middle - ascent;
        void Draw(IntPtr g, IntPtr brush)
        {
            var box = new RectF { X = (float)x, Y = (float)top };
            fixed (char* p = text)
            {
                GdipDrawString(g, p, text.Length, font, &box, _format, brush);
            }
        }

        CastShadow(paint.MaxAlpha, TransformBounds(x - 2, top - 2, width + 4, size * 1.6 + 4), Draw);
        if (!shadowOnly)
        {
            WithBrush(paint, brush => Draw(_graphics, brush));
        }
    }

    /// <summary>So breit wird der Text.</summary>
    public double TextWidth(string text, double size, int weight, bool italic = false) =>
        text.Length == 0 ? 0 : Measure(text, Font(weight, size, italic).Font);

    /// <summary>Umriss der Schrift, genau an der Stelle von <see cref="Text"/>.</summary>
    public ToastPath TextPath(string text, double x, double y, double size, int weight, bool italic = false)
    {
        var path = new ToastPath();
        var (_, family, style, ascent, middle) = Font(weight, size, italic);
        var box = new RectF { X = (float)x, Y = (float)(y + middle - ascent) };
        fixed (char* p = text)
        {
            GdipAddPathString(path.Handle, p, text.Length, family, style, (float)size, &box, _format);
        }

        return path;
    }

    /// <summary>
    /// Punkte im Abstand <paramref name="step"/>, die zusammen den Text ergeben: X ab Textanfang, Y ab Zeilenmitte. Wird nur einmal gerechnet.
    /// </summary>
    public IReadOnlyList<(float X, float Y)> TextDots(string text, double size, int weight, double step)
    {
        var key = (text, (int)Math.Round(size * 100), weight, step);
        if (_textDots.TryGetValue(key, out var known))
        {
            return known;
        }

        const int fine = 2;
        using var small = new ToastCanvas((int)Math.Ceiling(TextWidth(text, size, weight) + 4) * fine, (int)Math.Ceiling(size * 1.6) * fine);
        small.Scale(fine, fine);
        var middle = small.Height / 2.0 / fine;
        small.Text(text, 2, middle, size, weight, 0xFFFFFFFF);
        small.Flush();
        var dots = new List<(float X, float Y)>();
        for (var y = step / 2; y * fine < small.Height; y += step)
        {
            for (var x = step / 2; x * fine < small.Width; x += step)
            {
                if (small._pixels[(int)(y * fine) * small.Stride + (int)(x * fine) * 4 + 3] > 130)
                {
                    dots.Add(((float)(x - 2), (float)(y - middle)));
                }
            }
        }

        return _textDots[key] = [.. dots];
    }

    /// <summary>
    /// Viele kleine Punkte direkt in den Speicher malen. Über GDI+ wäre jeder ein eigener Aufruf, das kostet bei tausend Stück zu viel.
    /// Beachtet Lage, Größe und Deckkraft, aber keinen Ausschnitt und keine Drehung.
    /// </summary>
    public void Dots(IEnumerable<ToastDot> dots)
    {
        GdipFlush(_graphics, 1);
        var scale = MatrixScale;
        foreach (var d in dots)
        {
            var half = d.Size * scale / 2;
            var at = Vector2.Transform(new Vector2((float)d.X, (float)d.Y), _matrix);
            var alpha = (d.Color >> 24) / 255.0 * Math.Clamp(Alpha, 0, 1);
            if (alpha <= 0.004 || half <= 0)
            {
                continue;
            }

            var (left, right, top, bottom) = (at.X - half, at.X + half, at.Y - half, at.Y + half);
            var (x1, y1) = (Math.Min(Width, (int)Math.Ceiling(right)), Math.Min(Height, (int)Math.Ceiling(bottom)));
            for (var y = Math.Max(0, (int)Math.Floor(top)); y < y1; y++)
            {
                var high = Math.Min(bottom, y + 1) - Math.Max(top, y);
                for (var x = Math.Max(0, (int)Math.Floor(left)); x < x1; x++)
                {
                    // Angeschnittene Pixel nur anteilig, sonst zittern langsame Punkte
                    var a = (int)Math.Round(alpha * high * (Math.Min(right, x + 1) - Math.Max(left, x)) * 255);
                    var p = _pixels + y * Stride + x * 4;
                    var rest = 255 - a;
                    p[0] = (byte)(((d.Color & 255) * a + p[0] * rest + 127) / 255);
                    p[1] = (byte)(((d.Color >> 8 & 255) * a + p[1] * rest + 127) / 255);
                    p[2] = (byte)(((d.Color >> 16 & 255) * a + p[2] * rest + 127) / 255);
                    p[3] = (byte)(a + (p[3] * rest + 127) / 255);
                }
            }
        }
    }

    private double Measure(string text, IntPtr font)
    {
        var layout = new RectF { W = 100000, H = 1000 };
        RectF bounds;
        int fitted, lines;
        fixed (char* p = text)
        {
            GdipMeasureString(_graphics, p, text.Length, font, &layout, _format, &bounds, &fitted, &lines);
        }

        return bounds.W;
    }

    private (IntPtr Font, IntPtr Family, int Style, double Ascent, double Middle) Font(int weight, double size, bool italic = false)
    {
        var key = (weight, (int)Math.Round(size * 100), italic);
        if (_fonts.TryGetValue(key, out var known))
        {
            return known;
        }

        var name = weight >= 800 ? "Segoe UI Black" : weight >= 600 && weight < 700 ? "Segoe UI Semibold" : "Segoe UI";
        var slant = italic ? 2 : 0;
        var style = (weight is >= 700 and < 800 ? 1 : 0) | slant;
        IntPtr family;
        fixed (char* p = name)
        {
            if (GdipCreateFontFamilyFromName(p, IntPtr.Zero, &family) != 0)
            {
                Check(GdipGetGenericFontFamilySansSerif(&family));
                style = (weight >= 600 ? 1 : 0) | slant;
            }
        }

        int available;
        if (GdipIsStyleAvailable(family, style, &available) != 0 || available == 0)
        {
            // Dann wenigstens so fett wie gewünscht
            style &= 1;
            if (GdipIsStyleAvailable(family, style, &available) != 0 || available == 0)
            {
                style = 0;
            }
        }

        ushort em, up, down;
        GdipGetEmHeight(family, style, &em);
        GdipGetCellAscent(family, style, &up);
        GdipGetCellDescent(family, style, &down);
        IntPtr font;
        var status = GdipCreateFont(family, (float)size, style, 2, &font);
        if (status != 0)
        {
            GdipDeleteFontFamily(family);
        }

        Check(status);
        var ascent = size * up / Math.Max(1, (int)em);
        var middle = size * 0.5 * (up - down) / Math.Max(1, up + down);
        return _fonts[key] = (font, family, style, ascent, middle);
    }

    // ---------- Pinsel ----------

    private uint WithAlpha(uint argb) => (uint)Math.Round((argb >> 24) * Math.Clamp(Alpha, 0, 1)) << 24 | (argb & 0xFFFFFF);

    private void WithBrush(Paint p, Action<IntPtr> use)
    {
        IntPtr brush;
        if (p.Stops <= 1 || (Math.Abs(p.X1 - p.X0) < 0.01 && Math.Abs(p.Y1 - p.Y0) < 0.01))
        {
            var c = WithAlpha(p.C0);
            if (c >> 24 == 0)
            {
                return;
            }

            Check(GdipCreateSolidFill(c, &brush));
        }
        else
        {
            var a = new PointF(p.X0, p.Y0);
            var b = new PointF(p.X1, p.Y1);
            // Gespiegelt wiederholen: außerhalb der beiden Punkte bleibt es bei der Randfarbe (kein harter Sprung)
            Check(GdipCreateLineBrush(&a, &b, WithAlpha(p.C0), WithAlpha(p.C1), 3, &brush));
            if (p.Stops > 2)
            {
                var colors = stackalloc uint[3] { WithAlpha(p.C0), WithAlpha(p.C1), WithAlpha(p.C2) };
                var positions = stackalloc float[3] { 0, 0.5f, 1 };
                GdipSetLinePresetBlend(brush, colors, positions, 3);
            }
        }

        use(brush);
        GdipDeleteBrush(brush);
    }

    // ---------- Schatten ----------

    private bool HasShadow => _shadowColor >> 24 != 0 && Alpha > 0.002;

    private double MatrixScale => Math.Sqrt(Math.Abs(_matrix.M11 * _matrix.M22 - _matrix.M12 * _matrix.M21));

    private ToastRect Bounds(ToastPath path, IntPtr pen)
    {
        if (!HasShadow)
        {
            return default;
        }

        RectF r;
        GdipGetPathWorldBounds(path.Handle, &r, _matrixHandle, pen);
        return new ToastRect(r.X, r.Y, r.W, r.H);
    }

    private ToastRect TransformBounds(double x, double y, double w, double h)
    {
        var p = stackalloc Vector2[4];
        p[0] = Vector2.Transform(new Vector2((float)x, (float)y), _matrix);
        p[1] = Vector2.Transform(new Vector2((float)(x + w), (float)y), _matrix);
        p[2] = Vector2.Transform(new Vector2((float)x, (float)(y + h)), _matrix);
        p[3] = Vector2.Transform(new Vector2((float)(x + w), (float)(y + h)), _matrix);
        var (min, max) = (p[0], p[0]);
        for (var i = 1; i < 4; i++)
        {
            min = Vector2.Min(min, p[i]);
            max = Vector2.Max(max, p[i]);
        }

        return new ToastRect(min.X, min.Y, max.X - min.X, max.Y - min.Y);
    }

    /// <summary>
    /// Zeichnet die Form deckend auf eine zweite Fläche, macht sie weich und legt sie in der Schattenfarbe unter das,
    /// was gleich kommt. Rechnet nur in dem Ausschnitt, in dem der Schatten liegt.
    /// </summary>
    private void CastShadow(uint sourceAlpha, ToastRect shape, Action<IntPtr, IntPtr> draw)
    {
        if (!HasShadow)
        {
            return;
        }

        // Ziel = wo der Schatten hinfällt (nur im sichtbaren Ausschnitt), Quelle = Ziel plus Reichweite der Unschärfe
        var sigma = _shadowBlur * Unit / 2;
        var reach = (int)Math.Ceiling(sigma * 3) + 2;
        var dy = (int)Math.Round(_shadowY * Unit);
        var target = new ToastRect(shape.X - reach, shape.Y - reach + dy, shape.W + 2 * reach, shape.H + 2 * reach).Intersect(_clip);
        if (target.W <= 0 || target.H <= 0)
        {
            return;
        }

        var tx0 = Math.Max(0, (int)Math.Floor(target.X));
        var tx1 = Math.Min(Width, (int)Math.Ceiling(target.Right));
        var ty0 = Math.Max(0, (int)Math.Floor(target.Y));
        var ty1 = Math.Min(Height, (int)Math.Ceiling(target.Bottom));
        var x0 = Math.Max(0, tx0 - reach);
        var x1 = Math.Min(Width, tx1 + reach);
        var y0 = Math.Max(0, ty0 - reach - dy);
        var y1 = Math.Min(Height, ty1 + reach - dy);
        var w = x1 - x0;
        var h = y1 - y0;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        for (var y = y0; y < y1; y++)
        {
            new Span<byte>(_shadowPixels + y * Stride + x0 * 4, w * 4).Clear();
        }

        IntPtr brush;
        Check(GdipCreateSolidFill(0xFF000000, &brush));
        draw(_shadowGraphics, brush);
        GdipDeleteBrush(brush);
        GdipFlush(_shadowGraphics, 1);

        for (var y = 0; y < h; y++)
        {
            var src = _shadowPixels + (y0 + y) * Stride + x0 * 4 + 3;
            for (var x = 0; x < w; x++)
            {
                _blurA[y * w + x] = src[x * 4];
            }
        }

        Blur(_blurA, _blurB, w, h, sigma);

        GdipFlush(_graphics, 1);
        var alpha = (_shadowColor >> 24) / 255.0 * sourceAlpha / 255.0 * Math.Clamp(Alpha, 0, 1);
        var (r, g, b) = ((int)(_shadowColor >> 16 & 255), (int)(_shadowColor >> 8 & 255), (int)(_shadowColor & 255));
        var k = (int)Math.Round(alpha * 256);
        for (var y = ty0; y < ty1; y++)
        {
            var from = y - dy - y0;
            if (from < 0 || from >= h)
            {
                continue;
            }

            var dst = _pixels + y * Stride + tx0 * 4;
            fixed (byte* row = &_blurA[from * w])
            {
                for (var x = tx0 - x0; x < tx1 - x0; x++, dst += 4)
                {
                    var a = row[x] * k >> 8;
                    if (a == 0)
                    {
                        continue;
                    }

                    var rest = 255 - a;
                    dst[0] = (byte)((b * a + dst[0] * rest + 127) / 255);
                    dst[1] = (byte)((g * a + dst[1] * rest + 127) / 255);
                    dst[2] = (byte)((r * a + dst[2] * rest + 127) / 255);
                    dst[3] = (byte)(a + (dst[3] * rest + 127) / 255);
                }
            }
        }
    }

    /// <summary>Weichzeichnen: dreimal gleitender Mittelwert ist praktisch eine Gauß-Kurve und kostet kaum etwas.</summary>
    internal static void Blur(byte[] data, byte[] temp, int w, int h, double sigma)
    {
        var box = (int)Math.Floor(sigma * 3 * Math.Sqrt(2 * Math.PI) / 4 + 0.5);
        var r = Math.Max(0, box / 2);
        if (r == 0)
        {
            return;
        }

        for (var pass = 0; pass < 3; pass++)
        {
            // waagerecht data → temp (gekippt), dann nochmal temp → data: so läuft jeder Durchgang zeilenweise durch den Speicher
            Slide(data, temp, w, h, r);
            Slide(temp, data, h, w, r);
        }
    }

    private static void Slide(byte[] src, byte[] dst, int w, int h, int r)
    {
        var size = 2 * r + 1;
        var scale = (1 << 20) / size;
        for (var y = 0; y < h; y++)
        {
            var line = y * w;
            var sum = 0;
            for (var x = 0; x < Math.Min(r, w); x++)
            {
                sum += src[line + x];
            }

            for (var x = 0; x < w; x++)
            {
                if (x + r < w)
                {
                    sum += src[line + x + r];
                }

                if (x - r - 1 >= 0)
                {
                    sum -= src[line + x - r - 1];
                }

                dst[x * h + y] = (byte)Math.Min(255, (sum * (long)scale + (1 << 19)) >> 20);
            }
        }
    }

    /// <summary>Alles fertig in den Speicher schreiben (vor dem Lesen der Pixel).</summary>
    public void Flush() => GdipFlush(_graphics, 1);

    public void Dispose()
    {
        if (_graphics == IntPtr.Zero)
        {
            return;
        }

        foreach (var f in _fonts.Values)
        {
            GdipDeleteFont(f.Font);
            GdipDeleteFontFamily(f.Family);
        }

        _fonts.Clear();
        GdipDeleteStringFormat(_format);
        GdipDeleteMatrix(_matrixHandle);
        GdipDeleteGraphics(_graphics);
        GdipDeleteGraphics(_shadowGraphics);
        GdipDisposeImage(_bitmap);
        GdipDisposeImage(_shadowBitmap);
        _graphics = IntPtr.Zero;
        NativeMemory.Free(_shadowPixels);
        if (_ownsPixels)
        {
            NativeMemory.Free(_pixels);
        }
    }
}
