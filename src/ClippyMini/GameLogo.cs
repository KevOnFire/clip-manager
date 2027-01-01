using ClipManager.Core.Library;
using ClipManager.Core.Toast;
using static ClippyMini.Win32;

namespace ClippyMini;

/// <summary>
/// Logo des Spiels für „Recording: Spiel“: das Icon, das Clippy für die Bibliothek gemerkt hat (auch ein selbst gewähltes),
/// sonst das aus der exe des Spiels, sonst das von seinem Fenster (Minecraft läuft in Java). Gesucht wird hier nichts, und ins Internet geht auch nichts.
/// </summary>
internal static unsafe class GameLogo
{
    private const int Big = 256, Small = 48;

    /// <summary>In diesen Programmen laufen viele verschiedene Spiele, ihr Icon sagt nichts über das Spiel.</summary>
    private static readonly string[] Hosts = ["ApplicationFrameHost", "java", "javaw", "dwm"]; // dwm zeigt ein Ersatz-Fenster, solange ein Spiel nicht antwortet

    private static bool IsJava(string? exe) => Path.GetFileNameWithoutExtension(exe) is { } name
        && (name.Equals("javaw", StringComparison.OrdinalIgnoreCase) || name.Equals("java", StringComparison.OrdinalIgnoreCase));

    /// <summary>Ob es für das Spiel schon ein Bild gibt oder bewusst keins geben soll.</summary>
    public static bool IsKnown(string game)
    {
        var (store, key) = (new GameIconStore(GameIconStore.DefaultFolder), GameIconStore.KeyOf(game));
        return store.IsLetterOnly(key) || store.Find(key) is not null;
    }

    /// <summary>
    /// Fenster eines Spiels in Java (Minecraft), sonst null. Nur das Fenster hat dort das Logo, und mit Mods kommt es oft erst,
    /// wenn das Spiel schon eine Weile lädt.
    /// </summary>
    public static IntPtr JavaWindow(string game, string title)
    {
        var window = WindowOf(game, title);
        return IsJava(ProgramOf(window)) ? window : IntPtr.Zero;
    }

    /// <summary>Icon des Fensters für das nächste Mal merken. Falsch, solange das Fenster keins hat oder nicht antwortet.</summary>
    public static bool Remember(string game, IntPtr window)
    {
        if (FromWindow(window) is not { } icon)
        {
            return false;
        }

        new GameIconStore(GameIconStore.DefaultFolder).SaveWindow(GameIconStore.KeyOf(game), PngFile.Encode(icon.Pixels, icon.Size, icon.Size));
        return true;
    }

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
            var window = WindowOf(game, title);
            return (ProgramOf(window) is { } exe && !Hosts.Contains(Path.GetFileNameWithoutExtension(exe), StringComparer.OrdinalIgnoreCase)
                ? FromProgram(exe)
                : null) ?? ToImage(FromWindow(window));
        }
        catch (Exception ex)
        {
            Log.Write("Spiel-Logo aus der exe: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Fenster des Spiels. Minecraft ändert seinen Titel beim Laden und beim Betreten einer Welt, dann zählt das vorderste Fenster,
    /// wenn es mit dem Namen des Spiels anfängt. Mod-Pakete geben dem Fenster auch ganz eigene Titel, dann reicht bei Minecraft, dass es Java ist.
    /// </summary>
    private static IntPtr WindowOf(string game, string title)
    {
        var window = Monitors.FindGame(title);
        if (window != IntPtr.Zero || game.Length == 0)
        {
            return window;
        }

        var front = GetForegroundWindow();
        var text = stackalloc char[256];
        var length = front == IntPtr.Zero ? 0 : GetWindowTextW(front, text, 256);
        return new string(text, 0, length).StartsWith(game, StringComparison.OrdinalIgnoreCase)
            || (game.Equals("Minecraft", StringComparison.OrdinalIgnoreCase) && IsJava(ProgramOf(front)))
            ? front
            : IntPtr.Zero;
    }

    /// <summary>
    /// Icon, das das Spiel seinem Fenster gegeben hat (wie in der Taskleiste). Bewusst nicht das der Fensterklasse: Das ist bei Java nur
    /// das allgemeine von Windows. Das Icon gehört dem Spiel, also nicht wegräumen.
    /// </summary>
    private static (byte[] Pixels, int Size)? FromWindow(IntPtr window)
    {
        IntPtr icon = IntPtr.Zero;
        // WM_GETICON, groß. Höchstens 0,2 s warten, falls das Spiel gerade lädt und nicht antwortet
        if (window == IntPtr.Zero || SendMessageTimeoutW(window, 0x7F, 1, IntPtr.Zero, 2, 200, &icon) == IntPtr.Zero || icon == IntPtr.Zero)
        {
            return null;
        }

        IconInfo info;
        if (GetIconInfo(icon, &info) == 0)
        {
            return null;
        }

        var bitmap = new Bitmap();
        var known = info.Color != IntPtr.Zero && GetObjectW(info.Color, sizeof(Bitmap), &bitmap) != 0;
        DeleteObject(info.Color);
        DeleteObject(info.Mask);
        return Draw(icon, known ? Math.Clamp(bitmap.Width, 16, Big) : 32);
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
            return small != IntPtr.Zero && bigId == smallId ? ToImage(Draw(small, Small)) : ToImage(Draw(big, Big));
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

    private static ToastImage? ToImage((byte[] Pixels, int Size)? icon) =>
        icon is var (pixels, size) ? new ToastImage(pixels, size, size) : null;

    /// <summary>
    /// Icon auf Schwarz und auf Weiß zeichnen: Aus dem Unterschied ergibt sich, wie durchsichtig jeder Punkt ist. Das geht mit
    /// neuen Icons genauso wie mit alten, die nur eine Maske haben.
    /// </summary>
    private static (byte[] Pixels, int Size)? Draw(IntPtr icon, int size)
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

        return (black, size);
    }
}
