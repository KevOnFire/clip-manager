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
}
