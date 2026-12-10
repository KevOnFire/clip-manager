namespace ClipManager.Core.Editing;

/// <summary>
/// Zoom der Zeitleiste im Editor (Strg + Mausrad, wie in Audio-Programmen).
/// Merkt, wie stark reingezoomt ist und welche Sekunde am linken Rand steht, und rechnet
/// zwischen Sekunden und Pixeln um. Pixel zählen ab dem linken Rand des sichtbaren Bereichs,
/// <c>width</c> ist dessen Breite. Ohne Zoom passt der ganze Clip genau hinein.
/// </summary>
public sealed class TimelineZoom
{
    /// <summary>Faktor pro Mausrad-Raste.</summary>
    public const double WheelStep = 1.25;

    /// <summary>So wenig Zeit ist bei stärkstem Zoom noch sichtbar (Sekunden).</summary>
    public const double MinVisibleSeconds = 0.5;

    /// <summary>Wie weit der Abspielkopf beim Weiterblättern vom linken Rand steht (Anteil der Breite).</summary>
    public const double FollowMargin = 0.1;

    private double _duration;

    /// <summary>1 = ganzer Clip sichtbar, 2 = halber Clip usw.</summary>
    public double Zoom { get; private set; } = 1;

    /// <summary>Sekunde am linken Rand.</summary>
    public double Offset { get; private set; }

    /// <summary>Länge des Clips in Sekunden.</summary>
    public double Duration
    {
        get => _duration;
        set
        {
            _duration = Math.Max(0, value);
            Zoom = Math.Clamp(Zoom, 1, MaxZoom);
            ClampOffset();
        }
    }

    public bool IsZoomed => Zoom > 1.0001;

    public double MaxZoom => _duration > MinVisibleSeconds ? Math.Min(1000, _duration / MinVisibleSeconds) : 1;

    /// <summary>Wie viele Sekunden gerade sichtbar sind.</summary>
    public double VisibleSeconds => _duration / Zoom;

    /// <summary>Sekunde am rechten Rand.</summary>
    public double End => Offset + VisibleSeconds;

    /// <summary>Zurück auf „ganzer Clip“, z. B. wenn ein anderer Clip geöffnet wird.</summary>
    public void Reset(double duration)
    {
        Zoom = 1;
        Offset = 0;
        Duration = duration;
    }

    /// <summary>Sekunde → Pixel (kann außerhalb von 0..width liegen, wenn die Stelle nicht sichtbar ist).</summary>
    public double ToX(double seconds, double width) =>
        VisibleSeconds > 0 && width > 0 ? (seconds - Offset) / VisibleSeconds * width : 0;

    /// <summary>Pixel → Sekunde, begrenzt auf den Clip.</summary>
    public double ToSeconds(double x, double width) =>
        width > 0 ? Math.Clamp(Offset + x / width * VisibleSeconds, 0, _duration) : 0;

    /// <summary>
    /// Zoomt so, dass die Stelle unter der Maus (x) stehen bleibt. factor &gt; 1 = rein, &lt; 1 = raus.
    /// Gibt zurück, ob sich etwas geändert hat.
    /// </summary>
    public bool ZoomAt(double x, double width, double factor)
    {
        if (width <= 0 || _duration <= 0 || factor <= 0)
        {
            return false;
        }

        var anchor = Offset + Math.Clamp(x / width, 0, 1) * VisibleSeconds;
        var oldZoom = Zoom;
        var oldOffset = Offset;
        Zoom = Math.Clamp(Zoom * factor, 1, MaxZoom);
        if (Zoom < 1.0001)
        {
            Zoom = 1;
        }

        Offset = anchor - Math.Clamp(x / width, 0, 1) * VisibleSeconds;
        ClampOffset();
        return Math.Abs(Zoom - oldZoom) > 1e-9 || Math.Abs(Offset - oldOffset) > 1e-9;
    }

    /// <summary>Mausrad-Rasten (Delta wie bei Windows, 120 = eine Raste) in Zoom umrechnen.</summary>
    public bool ZoomWheel(double x, double width, int delta) =>
        ZoomAt(x, width, Math.Pow(WheelStep, delta / 120.0));

    /// <summary>Sichtbaren Ausschnitt verschieben (Sekunden, positiv = nach rechts/später).</summary>
    public bool ScrollBy(double seconds) => ScrollTo(Offset + seconds);

    /// <summary>Linken Rand auf diese Sekunde setzen (wird auf den Clip begrenzt).</summary>
    public bool ScrollTo(double offset)
    {
        var old = Offset;
        Offset = offset;
        ClampOffset();
        return Math.Abs(Offset - old) > 1e-9;
    }

    /// <summary>Ausschnitt so verschieben, dass diese Sekunde in der Mitte steht.</summary>
    public bool CenterOn(double seconds) => ScrollTo(seconds - VisibleSeconds / 2);

    /// <summary>
    /// Beim Abspielen mitblättern: War der Abspielkopf sichtbar und läuft er rechts (oder nach einem Sprung
    /// links) raus, wird umgeblättert, sodass er wieder kurz hinter dem linken Rand steht.
    /// Hat der Nutzer woanders hingescrollt (Abspielkopf vorher nicht sichtbar), bleibt alles, wo es ist.
    /// </summary>
    public bool Follow(double previous, double current)
    {
        if (!IsZoomed || !IsVisible(previous) || IsVisible(current))
        {
            return false;
        }

        return ScrollTo(current - VisibleSeconds * FollowMargin);
    }

    public bool IsVisible(double seconds) => seconds >= Offset - 1e-6 && seconds <= End + 1e-6;

    /// <summary>
    /// Beim Ziehen über den Rand hinaus mitscrollen. overshoot = Pixel jenseits des Randes
    /// (negativ = links raus, positiv = rechts raus). Je weiter draußen, desto schneller.
    /// </summary>
    public bool AutoScroll(double overshoot, double width)
    {
        if (!IsZoomed || width <= 0 || Math.Abs(overshoot) < 0.5)
        {
            return false;
        }

        var pixels = Math.Clamp(overshoot, -60, 60) / 3;
        return ScrollBy(pixels / width * VisibleSeconds);
    }

    /// <summary>Lage des Rollbalkens (Anteil 0..1 vom Anfang, Anteil der Breite).</summary>
    public (double Start, double Length) Thumb =>
        _duration > 0 ? (Offset / _duration, 1 / Zoom) : (0, 1);

    private void ClampOffset()
    {
        Offset = Math.Clamp(Offset, 0, Math.Max(0, _duration - VisibleSeconds));
    }
}
