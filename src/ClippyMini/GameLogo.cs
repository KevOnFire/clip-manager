using ClipManager.Core.Library;
using ClipManager.Core.Toast;
using static ClippyMini.Win32;

namespace ClippyMini;

/// <summary>
/// Logo des Spiels für „Recording: Spiel“: das Icon, das Clippy für die Bibliothek gemerkt hat (auch ein selbst gewähltes),
/// sonst das aus der exe des Spiels. Gesucht wird hier nichts, und ins Internet geht auch nichts.
/// </summary>
internal static unsafe class GameLogo
{
    private const int Big = 256, Small = 48;

    /// <summary>In diesen Programmen laufen viele verschiedene Spiele, ihr Icon sagt nichts über das Spiel.</summary>
    private static readonly string[] Hosts = ["ApplicationFrameHost", "java", "javaw"];

    /// <param name="title">Titel vom Fenster des Spiels, leer = unbekannt.</param>
    public static ToastImage? Load(string game, string title)
    {
        var store = new GameIconStore(GameIconStore.DefaultFolder);
        var key = GameIconStore.KeyOf(game);
        try
        {
            if (store.IsLetterOnly(key))
            {
                return null; // in der Bibliothek bewusst ohne Bild
            }

            if (store.Find(key) is { } file)
            {
                return new ToastImage(File.ReadAllBytes(file));
            }
        }
        catch (Exception ex)
        {
            Log.Write("Spiel-Logo lesen: " + ex.Message);
        }

        try
        {
            return ProgramOf(Monitors.FindGame(title)) is { } exe && !Hosts.Contains(Path.GetFileNameWithoutExtension(exe), StringComparer.OrdinalIgnoreCase)
                ? FromProgram(exe)
                : null;
        }
        catch (Exception ex)
        {
            Log.Write("Spiel-Logo aus der exe: " + ex.Message);
            return null;
        }
    }

    /// <summary>Programm, zu dem das Fenster gehört. Fragt nur Windows und fasst das Spiel nicht an.</summary>
    private static string? ProgramOf(IntPtr window)
    {
        uint pid = 0;
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, &pid) == 0)
        {
            return null;
        }

        var process = OpenProcess(0x1000, 0, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == IntPtr.Zero)
        {
            return null;
        }

        var name = stackalloc char[1024];
        uint length = 1024;
        var ok = QueryFullProcessImageNameW(process, 0, name, &length) != 0;
        CloseHandle(process);
        return ok ? new string(name, 0, (int)length) : null;
    }

    private static ToastImage? FromProgram(string exe)
    {
        var (big, bigId) = Extract(exe, Big);
        if (big == IntPtr.Zero)
        {
            return null;
        }

        var (small, smallId) = Extract(exe, Small);
        try
        {
            // Dasselbe Bild für beide Größen: Ein großes gibt es nicht, Windows hätte es nur grob vergrößert
            return small != IntPtr.Zero && bigId == smallId ? ToImage(small, Small) : ToImage(big, Big);
        }
        finally
        {
            DestroyIcon(big);
            if (small != IntPtr.Zero)
            {
                DestroyIcon(small);
            }
        }
    }

    private static (IntPtr Icon, uint Id) Extract(string exe, int size)
    {
        IntPtr icon = IntPtr.Zero;
        uint id = 0;
        var count = PrivateExtractIconsW(exe, 0, size, size, &icon, &id, 1, 0);
        return count == 1 ? (icon, id) : (IntPtr.Zero, 0);
    }

    /// <summary>
    /// Icon auf Schwarz und auf Weiß zeichnen: Aus dem Unterschied ergibt sich, wie durchsichtig jeder Punkt ist. Das geht mit
    /// neuen Icons genauso wie mit alten, die nur eine Maske haben.
    /// </summary>
    private static ToastImage? ToImage(IntPtr icon, int size)
    {
        var info = new BitmapInfoHeader { Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32 };
        void* bits;
        var dc = CreateCompatibleDC(IntPtr.Zero);
        var bitmap = CreateDIBSection(dc, &info, 0, &bits, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero)
        {
            DeleteDC(dc);
            return null;
        }

        var old = SelectObject(dc, bitmap);
        var target = (IntPtr)bits;
        byte[] On(byte back)
        {
            var pixels = new Span<byte>((void*)target, size * size * 4);
            pixels.Fill(back);
            DrawIconEx(dc, 0, 0, icon, size, size, 0, IntPtr.Zero, 3);
            GdiFlush();
            return pixels.ToArray();
        }

        var (black, white) = (On(0), On(255));
        SelectObject(dc, old);
        DeleteObject(bitmap);
        DeleteDC(dc);
        for (var i = 0; i < black.Length; i += 4)
        {
            var alpha = 255 - Math.Clamp(white[i + 1] - black[i + 1], 0, 255);
            for (var k = 0; k < 3; k++)
            {
                black[i + k] = alpha == 0 ? (byte)0 : (byte)Math.Min(255, black[i + k] * 255 / alpha);
            }

            black[i + 3] = (byte)alpha;
        }

        return new ToastImage(black, size, size);
    }
}
