using ClippyRekorder.Native;

namespace ClippyRekorder;

/// <summary>
/// Ein winziger Blick auf den echten Bildschirm mit den alten Mitteln von Windows (GDI). Das zeichnet nie einen gelben Rahmen und sagt, ob
/// dort gerade wirklich alles schwarz ist oder nur die Aufnahme klemmt. Für ganze Aufnahmen ist es zu langsam, einmal pro Sekunde ist es egal.
/// </summary>
internal static unsafe class ScreenLook
{
    private const int Width = 160, Height = 90;

    /// <summary>Wie bei <see cref="Peek"/>: fast schwarz und ein paar helle Punkte zählen noch als schwarz.</summary>
    private const int Dark = 3, Few = 40;

    /// <summary>Auf diesem Monitor ist etwas zu sehen.</summary>
    public static bool ShowsMonitor(string id) => Shows(Screen.AreaOf(id));

    /// <summary>Dort, wo dieses Fenster ist, ist etwas zu sehen. Titelleiste und Rand zählen nicht, die sind auch beim Starten schon hell.</summary>
    public static bool ShowsWindow(nint window) => Shows(Screen.ContentOf(window));

    private static bool Shows(Win32.Rect area)
    {
        if (!OperatingSystem.IsWindows() || area.Width <= 0 || area.Height <= 0)
        {
            return false;
        }

        var screen = Win32.GetDC(0);
        if (screen == 0)
        {
            return false;
        }

        var small = Win32.CreateCompatibleDC(screen);
        var info = new Win32.BitmapInfo { Size = 40, Width = Width, Height = -Height, Planes = 1, Bits = 32 };
        var bitmap = Win32.CreateDIBSection(screen, &info, 0, out var bits, 0, 0);
        try
        {
            if (small == 0 || bitmap == 0)
            {
                return false;
            }

            var before = Win32.SelectObject(small, bitmap);
            _ = Win32.SetStretchBltMode(small, 3); // Punkte weglassen statt mischen, das geht am schnellsten
            var ok = Win32.StretchBlt(small, 0, 0, Width, Height, screen, area.Left, area.Top, area.Width, area.Height, 0x00CC0020);
            Win32.GdiFlush();
            var bright = 0;
            for (var i = 0; ok && i < Width * Height * 4 && bright <= Few; i += 4)
            {
                bright += bits[i] > Dark || bits[i + 1] > Dark || bits[i + 2] > Dark ? 1 : 0;
            }

            Win32.SelectObject(small, before);
            return bright > Few;
        }
        finally
        {
            Win32.DeleteObject(bitmap);
            Win32.DeleteDC(small);
            _ = Win32.ReleaseDC(0, screen);
        }
    }
}
