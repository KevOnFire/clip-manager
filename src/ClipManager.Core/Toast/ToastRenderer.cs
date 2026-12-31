namespace ClipManager.Core.Toast;

/// <summary>Zeichnet eine Einblendung Bild für Bild, für das Mini-Programm und für die Vorschau in den Einstellungen gleich.</summary>
public sealed class ToastRenderer : IDisposable
{
    private readonly ToastConfig _config;
    private readonly ToastImage? _wolf;
    private readonly ToastImage? _logo;
    private readonly ToastGameColors? _colors;
    private double _lastDrawn = double.NaN;
    private ToastImage? _frame;
    private int _frameIndex = -1;

    public ToastRenderer(ToastConfig config, ToastLayout layout, ToastScene scene, IntPtr pixels = default)
    {
        _config = config;
        Layout = layout;
        Design = ToastDesigns.Find(config.Design);
        Seconds = Design.Seconds(config);
        // Clippy-Kopf passend verkleinern (größter ist der Mini-Wolf mit 96, kurz etwas größer beim Aufploppen)
        var need = (int)Math.Ceiling(96 * 1.3 * layout.Scale);
        _wolf = scene.Wolf is { } wolf && wolf.Width > need * 1.2 ? wolf.Resized(need) : null;
        var side = ToastDesigns.StartLogoSide(Design.Id);
        _logo = config.StartLogo && side > 0 ? scene.Logo?.Tile(Math.Max(1, (int)Math.Round(side * layout.Scale))) : null;
        _colors = ToastDesigns.UsesGameColors(Design.Id) && scene.Logo is { } icon ? ToastGameColors.From(icon) : null;
        Scene = scene with { Wolf = _wolf ?? scene.Wolf, Logo = _logo, Colors = _colors, SideX = layout.SideX, SideY = layout.SideY, AlignX = config.X, Box = config.StartBox() };
        Canvas = new ToastCanvas((int)layout.Window.W, (int)layout.Window.H, pixels);
    }

    public ToastCanvas Canvas { get; }

    public ToastDesign Design { get; }

    /// <summary>So lange ist sie zu sehen.</summary>
    public double Seconds { get; }

    public ToastLayout Layout { get; }

    public ToastScene Scene { get; private set; }

    /// <summary>Bild aus dem Clip nachreichen (kommt etwas später von FFmpeg).</summary>
    public void SetShot(ToastImage? shot, string length)
    {
        Scene = Scene with { Shot = shot, ClipLength = length };
        _lastDrawn = double.NaN;
    }

    /// <summary>Zeit, zu der wirklich gezeichnet wird: im stehenden Teil immer dieselbe.</summary>
    internal static double DrawTime(ToastDesign design, double t, double duration)
    {
        var end = duration - design.StillTail;
        if (t > design.StillFrom && t < end)
        {
            // Ein GIF läuft weiter, neu gezeichnet wird aber nur, wenn sein nächstes Bild dran ist
            return design.Gif is { } gif ? Math.Max(design.StillFrom, gif.FrameStart(t)) : design.StillFrom;
        }

        return design.FrameRate >= 60 ? t : Math.Floor(t * design.FrameRate) / design.FrameRate;
    }

    /// <summary>Bild zur Sekunde <paramref name="seconds"/>. false = es hat sich nichts geändert.</summary>
    public bool Draw(double seconds)
    {
        var duration = Seconds * _config.Tempo;
        var t = DrawTime(Design, seconds * _config.Tempo, duration);
        if (t == _lastDrawn)
        {
            return false;
        }

        _lastDrawn = t;
        LoadFrame(t);
        Canvas.Clear();
        Canvas.Unit = Layout.Scale;
        Canvas.Alpha = _config.Opacity / 100;
        Canvas.Translate(Layout.Box.X - Layout.Window.X, Layout.Box.Y - Layout.Window.Y);
        Canvas.Scale(Layout.Scale, Layout.Scale);
        Design.Draw(Canvas, t, duration, Scene);
        Canvas.Flush();
        return true;
    }

    /// <summary>Das passende Bild eines GIFs laden, das vorige wegwerfen.</summary>
    private void LoadFrame(double t)
    {
        if (Design.Gif is not { } gif || gif.FrameAt(t) is var index && index == _frameIndex)
        {
            return;
        }

        try
        {
            var next = new ToastImage(File.ReadAllBytes(gif.FramePath(index)));
            _frame?.Dispose();
            _frame = next;
            Scene = Scene with { Frame = next };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Gerade gelöscht oder kaputt: das vorige Bild bleibt stehen
        }

        _frameIndex = index;
    }

    public void Dispose()
    {
        _frame?.Dispose();
        Canvas.Dispose();
        _wolf?.Dispose();
        _logo?.Dispose();
        _colors?.Dispose();
    }
}
