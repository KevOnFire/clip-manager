namespace ClipManager.Core.Screen;

/// <summary>Bildschirmkanten (für eine automatisch ausgeblendete Taskleiste).</summary>
[Flags]
public enum ScreenEdges
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
}

/// <summary>Rechteck in Bildschirm-Pixeln (rechts/unten ausschließlich).</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;
}

/// <summary>
/// Windows zeigt eine automatisch ausgeblendete Taskleiste beim Drüberfahren nicht mehr an, wenn ein Fenster den
/// ganzen Monitor bedeckt (es hält es dann für ein Vollbild-Spiel). Deshalb lassen maximiertes Fenster und
/// Vollbild an dieser Kante einen ganz schmalen Streifen frei.
/// </summary>
public static class TaskbarGap
{
    /// <summary>So viele Pixel bleiben an der Kante frei.</summary>
    public const int Gap = 2;

    public static PixelRect Fit(PixelRect window, PixelRect monitor, ScreenEdges autoHide, int gap = Gap)
    {
        if (autoHide == ScreenEdges.None)
        {
            return window;
        }

        var left = autoHide.HasFlag(ScreenEdges.Left) ? Math.Max(window.Left, monitor.Left + gap) : window.Left;
        var top = autoHide.HasFlag(ScreenEdges.Top) ? Math.Max(window.Top, monitor.Top + gap) : window.Top;
        var right = autoHide.HasFlag(ScreenEdges.Right) ? Math.Min(window.Right, monitor.Right - gap) : window.Right;
        var bottom = autoHide.HasFlag(ScreenEdges.Bottom) ? Math.Min(window.Bottom, monitor.Bottom - gap) : window.Bottom;
        return new PixelRect(left, top, Math.Max(left + 1, right), Math.Max(top + 1, bottom));
    }

    /// <summary>
    /// Maximiertes Fenster auf diesem Monitor: Arbeitsbereich plus Rahmen (so macht es Windows selbst), an Kanten mit
    /// automatisch ausgeblendeter Taskleiste aber nur bis <paramref name="gap"/> Pixel vor den Rand.
    /// </summary>
    public static PixelRect Maximized(PixelRect work, PixelRect monitor, int frameX, int frameY, ScreenEdges autoHide, int gap = Gap)
    {
        var full = new PixelRect(work.Left - frameX, work.Top - frameY, work.Right + frameX, work.Bottom + frameY);
        return Fit(full, monitor, autoHide, gap);
    }

    /// <summary>
    /// Wert für MINMAXINFO.ptMaxSize. Windows rechnet ihn auf andere Monitore um: Ist er mindestens so groß wie der
    /// Hauptmonitor, kommt der Größenunterschied zwischen Hauptmonitor und echtem Monitor dazu, sonst bleibt er.
    /// Hier umgekehrt, damit am Ende genau <paramref name="wanted"/> herauskommt.
    /// </summary>
    public static int MaxSizeFor(int wanted, int actualMonitor, int primaryMonitor)
    {
        if (wanted >= actualMonitor)
        {
            // Windows rechnet: angegeben + (echt − Haupt) → angegeben = gewünscht − echt + Haupt (immer ≥ Haupt)
            return wanted - actualMonitor + primaryMonitor;
        }

        // Kleiner als der echte Monitor: nur dann unverändert, wenn er auch kleiner als der Hauptmonitor ist
        return Math.Min(wanted, primaryMonitor - 1);
    }

    /// <summary>
    /// Wie weit das Fenster an jeder Kante über den Arbeitsbereich hinausragt (maximiert normalerweise der Rahmen).
    /// So viel Innenabstand braucht der Inhalt, damit nichts außerhalb des Bildschirms oder unter der Taskleiste landet.
    /// </summary>
    public static PixelRect Overhang(PixelRect window, PixelRect area) => new(
        Math.Max(0, area.Left - window.Left),
        Math.Max(0, area.Top - window.Top),
        Math.Max(0, window.Right - area.Right),
        Math.Max(0, window.Bottom - area.Bottom));
}
