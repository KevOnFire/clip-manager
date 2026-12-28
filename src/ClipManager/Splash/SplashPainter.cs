using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using ClipManager.Core.Splash;

namespace ClipManager.Splash;

/// <summary>
/// Zeichen-Helfer für Startbildschirme und den Wolf-Ladebalken: Verschieben, Verblassen, Logo-Teile, Text und
/// einmal gezeichnete Bilder (Leuchten und Schatten sind teuer, die werden pro Farbe und Größe nur einmal gerechnet).
/// Gehört immer zu einem Thread.
/// </summary>
internal sealed class SplashPainter
{
    public static readonly FontFamily Ui = new("Segoe UI Variable Display, Segoe UI");
    public static readonly FontFamily Script = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Pacifico, Segoe Script");
    public static readonly FontFamily Heavy = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Anton, Impact");

    public static readonly Geometry[] Wolf = ClippyLogo.Wolf.Select(p => Parse(p.Data)).ToArray();
    public static readonly Geometry[] Film = ClippyLogo.Film.Select(p => Parse(p.Data)).ToArray();
    public static readonly Geometry AllWolf = Group(Wolf);
    public static readonly Geometry AllFilm = Group(Film);
    public static readonly Geometry Eye = Parse(ClippyLogo.Eye);
    public static readonly Geometry Paperclip = Parse(ClippyLogo.Paperclip);
    public static readonly IReadOnlyList<Point> OutlinePoints = ClippyLogo.Outline.Append(ClippyLogo.Outline[0]).Select(p => new Point(p.X, p.Y)).ToList();
    public static readonly IReadOnlyList<Point> PaperclipPoints = Flatten(Paperclip);
    public static readonly double OutlineLength = Length(OutlinePoints);
    public static readonly double PaperclipLength = Length(PaperclipPoints);
    public static readonly Geometry Outline = PartOf(OutlinePoints, 0, double.MaxValue, close: true);

    private readonly Dictionary<string, ImageSource> _sprites = new();
    private readonly Popper _popper;
    private DrawingContext _dc = null!;

    public SplashPainter() => _popper = new Popper(this);

    /// <summary>Echte Pixel pro Einheit, für scharfe zwischengespeicherte Bilder.</summary>
    public double PixelScale { get; private set; } = 1;

    public DrawingContext Dc => _dc;

    public void Begin(DrawingContext dc, double pixelScale)
    {
        _dc = dc;
        pixelScale = Math.Clamp(Math.Round(pixelScale * 20) / 20, 0.2, 4);
        if (Math.Abs(pixelScale - PixelScale) > 0.001)
        {
            _sprites.Clear();
            PixelScale = pixelScale;
        }
    }

    /// <summary>Zwischengespeicherte Bilder wegwerfen (andere Farben).</summary>
    public void Forget() => _sprites.Clear();

    // ---------- Rechnen ----------
    public static double Clamp01(double x) => Math.Clamp(x, 0, 1);

    public static double Lerp(double a, double b, double k) => a + ((b - a) * k);

    /// <summary>0 vor <paramref name="from"/>, 1 nach <paramref name="to"/>, dazwischen gleichmäßig.</summary>
    public static double Seg(double x, double from, double to) => Clamp01((x - from) / (to - from));

    public static double EaseOut(double k) => 1 - Math.Pow(1 - k, 3);

    public static double EaseIn(double k) => k * k * k;

    public static double Smooth(double k) => k * k * (3 - (2 * k));

    /// <summary>Schießt leicht über das Ziel hinaus und kommt zurück.</summary>
    public static double Spring(double k) => k <= 0 ? 0 : k >= 1 ? 1 : 1 + (2.4 * Math.Pow(k - 1, 3)) + (1.4 * Math.Pow(k - 1, 2));

    /// <summary>Fester „Zufall“ 0–1 zu einer Nummer (sieht bei jedem Bild gleich aus).</summary>
    public static double Rnd(double i)
    {
        var s = Math.Sin((i * 127.1) + 11.7) * 43758.5453;
        return s - Math.Floor(s);
    }

    // ---------- Farben ----------
    public static Color Rgb(string hex, double alpha = 1)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        c.A = (byte)Math.Round(255 * Clamp01(alpha));
        return c;
    }

    public static Color White(double alpha) => Color.FromArgb((byte)Math.Round(255 * Clamp01(alpha)), 255, 255, 255);

    public static Color Black(double alpha) => Color.FromArgb((byte)Math.Round(255 * Clamp01(alpha)), 0, 0, 0);

    public static string Mix(string a, string b, double k) => SplashDesigns.Mix(a, b, k);

    public static SolidColorBrush Solid(Color color) => Frozen(new SolidColorBrush(color));

    public static SolidColorBrush Solid(string hex, double alpha = 1) => Solid(Rgb(hex, alpha));

    /// <summary>Verlauf aus allen Farben zwischen zwei Punkten (in den Koordinaten der Zeichnung).</summary>
    public static Brush Gradient(Point from, Point to, params Color[] colors)
    {
        if (colors.Length == 1)
        {
            return Solid(colors[0]);
        }

        var brush = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = from, EndPoint = to };
        for (var i = 0; i < colors.Length; i++)
        {
            brush.GradientStops.Add(new GradientStop(colors[i], (double)i / (colors.Length - 1)));
        }

        return Frozen(brush);
    }

    public static Brush Vertical(double top, double bottom, params Color[] colors) => Gradient(new Point(0, top), new Point(0, bottom), colors);

    public static Brush Horizontal(double left, double right, params Color[] colors) => Gradient(new Point(left, 0), new Point(right, 0), colors);

    public static Brush Radial(double x, double y, double radius, params Color[] colors)
    {
        var brush = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Center = new Point(x, y), GradientOrigin = new Point(x, y), RadiusX = radius, RadiusY = radius };
        for (var i = 0; i < colors.Length; i++)
        {
            brush.GradientStops.Add(new GradientStop(colors[i], (double)i / (colors.Length - 1)));
        }

        return Frozen(brush);
    }

    public static Pen Stroke(Brush brush, double width)
    {
        var pen = new Pen(brush, width) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        return Frozen(pen);
    }

    /// <summary>Farbverlauf des Wolfs von den Ohren bis zum Kinn (in Logo-Koordinaten).</summary>
    public static Brush WolfBrush(IReadOnlyList<string> colors, double lighter = 0, double alpha = 1) =>
        Vertical(0, 640, colors.Select(c => Rgb(Mix(c, "#FFFFFF", lighter), alpha)).ToArray());

    // ---------- Zustand ----------

    /// <summary>Alles bis zum Ende des using-Blocks blasser zeichnen.</summary>
    public IDisposable? Opacity(double alpha)
    {
        if (alpha >= 0.999)
        {
            // Durchsichtig zeichnen kostet eine Zwischenfläche, also nur, wenn es nötig ist
            return null;
        }

        _dc.PushOpacity(Clamp01(alpha));
        return _popper;
    }

    public IDisposable Clip(Geometry geometry)
    {
        _dc.PushClip(geometry);
        return _popper;
    }

    public IDisposable Transform(Matrix matrix)
    {
        _dc.PushTransform(Frozen(new MatrixTransform(matrix)));
        return _popper;
    }

    /// <summary>Ursprung verschieben, dort drehen (Grad) und vergrößern.</summary>
    public IDisposable At(double x, double y, double scaleX = 1, double? scaleY = null, double degrees = 0)
    {
        var m = Matrix.Identity;
        m.Scale(scaleX, scaleY ?? scaleX);
        m.Rotate(degrees);
        m.Translate(x, y);
        return Transform(m);
    }

    /// <summary>In Logo-Koordinaten (800 breit) zeichnen: Mitte bei x/y, Breite <paramref name="size"/>.</summary>
    public IDisposable Logo(double x, double y, double size, double degrees = 0)
    {
        var m = Matrix.Identity;
        m.Translate(-ClippyLogo.CenterX, -ClippyLogo.CenterY);
        m.Scale(size / ClippyLogo.Size, size / ClippyLogo.Size);
        m.Rotate(degrees);
        m.Translate(x, y);
        return Transform(m);
    }

    // ---------- Zeichnen ----------
    public void Fill(Geometry geometry, Brush brush) => _dc.DrawGeometry(brush, null, geometry);

    public void Line(Geometry geometry, Brush brush, double width) => _dc.DrawGeometry(null, Stroke(brush, width), geometry);

    public void Rect(double x, double y, double width, double height, double radius, Brush? brush, Pen? pen = null)
    {
        if (width > 0 && height > 0)
        {
            _dc.DrawRoundedRectangle(brush, pen, new Rect(x, y, width, height), radius, radius);
        }
    }

    public void Circle(double x, double y, double radius, Brush? brush, Pen? pen = null)
    {
        if (radius > 0)
        {
            _dc.DrawEllipse(brush, pen, new Point(x, y), radius, radius);
        }
    }

    public FormattedText Text(string text, double size, Brush brush, FontWeight? weight = null, FontFamily? font = null) =>
        new(text, Translation.Culture, FlowDirection.LeftToRight, new Typeface(font ?? Ui, FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal), size, brush, PixelScale);

    /// <summary>Text mit der Grundlinie auf <paramref name="y"/>. Gibt die Breite zurück.</summary>
    public double Write(string text, double x, double y, double size, Brush brush, FontWeight? weight = null, FontFamily? font = null, TextAlignment align = TextAlignment.Left)
    {
        var formatted = Text(text, size, brush, weight, font);
        var width = formatted.WidthIncludingTrailingWhitespace;
        _dc.DrawText(formatted, new Point(align switch { TextAlignment.Right => x - width, TextAlignment.Center => x - (width / 2), _ => x }, y - formatted.Baseline));
        return width;
    }

    /// <summary>Text mit weichem Schatten, damit er auf jedem Hintergrund lesbar ist.</summary>
    public void WriteOnDesktop(string text, double x, double y, double size, FontWeight weight, TextAlignment align = TextAlignment.Left, FontFamily? font = null)
    {
        var width = Text(text, size, Brushes.White, weight, font).WidthIncludingTrailingWhitespace;
        var w = width + 60;
        var h = (size * 1.6) + 60;
        var left = align switch { TextAlignment.Right => x - width, TextAlignment.Center => x - (width / 2), _ => x };
        Sprite(
            $"text{text}{size}{weight}{font}",
            left + (width / 2),
            y - (size * 0.35),
            w,
            h,
            new Layer(p => p.Write(text, 0, size * 0.35, size, Brushes.White, weight, font, TextAlignment.Center), Shadow(14, 0.8, 2)));
    }

    /// <summary>
    /// Zeichnet etwas nur einmal in ein Bild (Mitte = 0/0) und danach immer nur dieses Bild. Jede Ebene kann einen Effekt haben.
    /// </summary>
    public void Sprite(string key, double x, double y, double width, double height, params Layer[] layers)
    {
        if (!_sprites.TryGetValue(key, out var image))
        {
            var bitmap = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Ceiling(width * PixelScale)), Math.Max(1, (int)Math.Ceiling(height * PixelScale)), 96 * PixelScale, 96 * PixelScale, PixelFormats.Pbgra32);
            var outer = _dc;
            foreach (var layer in layers)
            {
                var visual = new DrawingVisual { Effect = layer.Effect };
                using (_dc = visual.RenderOpen())
                {
                    using (At(width / 2, height / 2))
                    {
                        layer.Draw(this);
                    }
                }

                bitmap.Render(visual);
            }

            _dc = outer;
            bitmap.Freeze();
            _sprites[key] = image = bitmap;
        }

        _dc.DrawImage(image, new Rect(x - (width / 2), y - (height / 2), width, height));
    }

    public static Effect Shadow(double blur, double opacity, double depth) =>
        Glow(Colors.Black, blur, opacity, depth);

    public static Effect Glow(Color color, double blur, double opacity = 1, double depth = 0) =>
        Frozen(new DropShadowEffect { BlurRadius = blur, Color = color, Opacity = opacity, ShadowDepth = depth, Direction = 270 });

    // ---------- Linien ----------

    /// <summary>Stück einer Linie zwischen zwei Entfernungen vom Anfang.</summary>
    public static Geometry PartOf(IReadOnlyList<Point> points, double from, double to, bool close = false)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            var walked = 0.0;
            var started = false;
            for (var i = 1; i < points.Count; i++)
            {
                var length = (points[i] - points[i - 1]).Length;
                var a = Math.Max(from, walked);
                var b = Math.Min(to, walked + length);
                if (length > 0 && b > a)
                {
                    Point On(double at) => points[i - 1] + ((points[i] - points[i - 1]) * ((at - walked) / length));
                    if (!started)
                    {
                        g.BeginFigure(On(a), close, close);
                        started = true;
                    }

                    g.LineTo(On(b), true, true);
                }

                walked += length;
            }
        }

        return Frozen(geometry);
    }

    /// <summary>Punkt auf einer Linie in dieser Entfernung vom Anfang.</summary>
    public static Point PointAt(IReadOnlyList<Point> points, double distance)
    {
        for (var i = 1; i < points.Count; i++)
        {
            var length = (points[i] - points[i - 1]).Length;
            if (distance <= length && length > 0)
            {
                return points[i - 1] + ((points[i] - points[i - 1]) * (distance / length));
            }

            distance -= length;
        }

        return points[^1];
    }

    public static T Frozen<T>(T freezable)
        where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    private static double Length(IReadOnlyList<Point> points) => points.Skip(1).Select((p, i) => (p - points[i]).Length).Sum();

    private static Geometry Parse(string data) => Frozen(Geometry.Parse(data).Clone());

    private static Geometry Group(IEnumerable<Geometry> parts)
    {
        var group = new GeometryGroup();
        foreach (var part in parts)
        {
            group.Children.Add(part);
        }

        return Frozen(group);
    }

    private static List<Point> Flatten(Geometry geometry)
    {
        var points = new List<Point>();
        foreach (var figure in geometry.GetFlattenedPathGeometry(0.05, ToleranceType.Absolute).Figures)
        {
            points.Add(figure.StartPoint);
            foreach (var segment in figure.Segments)
            {
                switch (segment)
                {
                    case PolyLineSegment poly:
                        points.AddRange(poly.Points);
                        break;
                    case LineSegment line:
                        points.Add(line.Point);
                        break;
                }
            }
        }

        return points;
    }

    /// <summary>Eine Ebene eines zwischengespeicherten Bildes.</summary>
    public sealed record Layer(Action<SplashPainter> Draw, Effect? Effect = null);

    private sealed class Popper(SplashPainter owner) : IDisposable
    {
        public void Dispose() => owner._dc.Pop();
    }
}
