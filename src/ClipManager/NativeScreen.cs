using System.Runtime.InteropServices;
using ClipManager.Core;
using ClipManager.Core.Screen;

namespace ClipManager;

/// <summary>Windows-Funktionen für echtes Vollbild (Größe des Monitors in Pixeln) und die Taskleiste.</summary>
internal static class NativeScreen
{
    public const uint MonitorDefaultToNearest = 2;
    public const uint SwpNoSize = 0x0001;
    public const uint SwpNoMove = 0x0002;
    public const uint SwpNoZOrder = 0x0004;
    public const uint SwpNoOwnerZOrder = 0x0200;
    public const uint SwpFrameChanged = 0x0020;
    public const int WmWindowPosChanging = 0x0046;
    public const int WmGetMinMaxInfo = 0x0024;

    private const uint AbmGetState = 0x00000004;
    private const uint AbmGetTaskbarPos = 0x00000005;
    private const uint AbmGetAutoHideBarEx = 0x0000000b;
    private const int AbsAutoHide = 0x1;
    private const uint MonitorDefaultToPrimary = 1;
    private const int SmCxFrame = 32;
    private const int SmCyFrame = 33;
    private const int SmCxPaddedBorder = 92;

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowPos
    {
        public IntPtr Hwnd;
        public IntPtr InsertAfter;
        public int X;
        public int Y;
        public int Cx;
        public int Cy;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int Size;
        public IntPtr Hwnd;
        public uint CallbackMessage;
        public uint Edge;
        public NativeRect Rect;
        public IntPtr Param;
    }

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref NativeRect rect, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProp(IntPtr hwnd, string name, IntPtr data);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint message, ref AppBarData data);

    public static PixelRect ToPixel(NativeRect r) => new(r.Left, r.Top, r.Right, r.Bottom);

    /// <summary>An welchen Kanten dieses Monitors sich eine Taskleiste automatisch ausblendet.</summary>
    public static ScreenEdges AutoHideEdges(NativeRect monitor)
    {
        var edges = ScreenEdges.None;
        try
        {
            // ABE_LEFT = 0, ABE_TOP = 1, ABE_RIGHT = 2, ABE_BOTTOM = 3
            var map = new[] { ScreenEdges.Left, ScreenEdges.Top, ScreenEdges.Right, ScreenEdges.Bottom };
            for (uint edge = 0; edge < 4; edge++)
            {
                var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>(), Edge = edge, Rect = monitor };
                if (SHAppBarMessage(AbmGetAutoHideBarEx, ref data) != UIntPtr.Zero)
                {
                    edges |= map[edge];
                }
            }

            // Ausweg: allgemeiner Schalter „Taskleiste automatisch ausblenden“ + Lage der Haupt-Taskleiste
            if (edges == ScreenEdges.None)
            {
                var state = new AppBarData { Size = Marshal.SizeOf<AppBarData>() };
                if (((ulong)SHAppBarMessage(AbmGetState, ref state) & AbsAutoHide) != 0)
                {
                    var bar = new AppBarData { Size = Marshal.SizeOf<AppBarData>() };
                    if (SHAppBarMessage(AbmGetTaskbarPos, ref bar) != UIntPtr.Zero && bar.Edge < 4)
                    {
                        var rect = bar.Rect;
                        var barMonitor = MonitorFromRect(ref rect, MonitorDefaultToNearest);
                        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                        if (barMonitor != IntPtr.Zero && GetMonitorInfo(barMonitor, ref info) && SameRect(info.Monitor, monitor))
                        {
                            edges |= map[bar.Edge];
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Taskleiste konnte nicht abgefragt werden", ex);
        }

        return edges;
    }

    private static bool SameRect(NativeRect a, NativeRect b) =>
        a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

    private static ScreenEdges _loggedEdges = (ScreenEdges)(-1);

    private static void LogEdges(ScreenEdges edges)
    {
        if (edges != _loggedEdges)
        {
            _loggedEdges = edges;
            Log.Info($"Taskleiste automatisch ausgeblendet an: {edges}");
        }
    }

    /// <summary>
    /// Sagt Windows, dass dieses Fenster nie ein Vollbild-Spiel ist. Sonst versteckt sich eine automatisch
    /// ausgeblendete Taskleiste hinter dem maximierten Fenster (Windows schaut nur, ob der Inhalt den ganzen
    /// Bildschirm bedeckt). Muss vor dem ersten Anzeigen gesetzt werden. Firefox macht es genauso.
    /// </summary>
    public static void MarkNeverFullscreen(IntPtr hwnd)
    {
        if (!SetProp(hwnd, "NonRudeHWND", new IntPtr(1)))
        {
            Log.Info("NonRudeHWND konnte nicht gesetzt werden");
        }
    }

    /// <summary>Rahmenbreite, um die ein maximiertes Fenster über den Monitor hinausragt (in Pixeln).</summary>
    private static (int X, int Y) FrameOf(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            if (dpi > 0)
            {
                var padded = GetSystemMetricsForDpi(SmCxPaddedBorder, dpi);
                return (GetSystemMetricsForDpi(SmCxFrame, dpi) + padded, GetSystemMetricsForDpi(SmCyFrame, dpi) + padded);
            }
        }
        catch (EntryPointNotFoundException)
        {
            // altes Windows
        }

        var pad = GetSystemMetrics(SmCxPaddedBorder);
        return (GetSystemMetrics(SmCxFrame) + pad, GetSystemMetrics(SmCyFrame) + pad);
    }

    /// <summary>
    /// WM_GETMINMAXINFO: Größe des maximierten Fensters festlegen. An Kanten mit automatisch ausgeblendeter
    /// Taskleiste bleiben 2 Pixel frei, damit sie beim Drüberfahren hochkommt. Sonst bleibt alles wie bei Windows.
    /// </summary>
    public static void FitMaximized(IntPtr hwnd, IntPtr minMaxInfo)
    {
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
        {
            return;
        }

        var edges = AutoHideEdges(info.Monitor);
        LogEdges(edges);
        if (edges == ScreenEdges.None)
        {
            return;
        }

        var primary = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var primaryMonitor = MonitorFromPoint(new NativePoint(), MonitorDefaultToPrimary);
        if (primaryMonitor == IntPtr.Zero || !GetMonitorInfo(primaryMonitor, ref primary))
        {
            return;
        }

        var (frameX, frameY) = FrameOf(hwnd);
        var mon = ToPixel(info.Monitor);
        var fit = TaskbarGap.Maximized(ToPixel(info.Work), mon, frameX, frameY, edges);
        var prim = ToPixel(primary.Monitor);

        var mmi = Marshal.PtrToStructure<MinMaxInfo>(minMaxInfo);
        // Position zählt ab der linken oberen Ecke des Monitors, Größe wird von Windows auf den Monitor umgerechnet
        mmi.MaxPosition = new NativePoint { X = fit.Left - mon.Left, Y = fit.Top - mon.Top };
        mmi.MaxSize = new NativePoint
        {
            X = TaskbarGap.MaxSizeFor(fit.Width, mon.Width, prim.Width),
            Y = TaskbarGap.MaxSizeFor(fit.Height, mon.Height, prim.Height),
        };
        Marshal.StructureToPtr(mmi, minMaxInfo, false);
    }

    /// <summary>
    /// Wie weit das Fenster gerade an jeder Kante über den Arbeitsbereich seines Monitors hinausragt (in Pixeln).
    /// Arbeitsbereich, nicht Monitor: Eine sichtbare Taskleiste verdeckt sonst den unteren Rand.
    /// </summary>
    public static PixelRect? OverhangOf(IntPtr hwnd)
    {
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info) || !GetWindowRect(hwnd, out var rect))
        {
            return null;
        }

        return TaskbarGap.Overhang(ToPixel(rect), ToPixel(info.Work));
    }

    /// <summary>
    /// Maximiertes Fenster: an Kanten mit automatisch ausgeblendeter Taskleiste einen schmalen Streifen freilassen,
    /// sonst kommt die Taskleiste beim Drüberfahren nicht (Windows hält das Fenster für ein Vollbild-Spiel).
    /// <paramref name="windowPos"/> zeigt auf die WINDOWPOS-Daten von WM_WINDOWPOSCHANGING.
    /// </summary>
    public static void KeepTaskbarReachable(IntPtr windowPos)
    {
        var pos = Marshal.PtrToStructure<WindowPos>(windowPos);
        if ((pos.Flags & (SwpNoSize | SwpNoMove)) != 0 || pos.Cx <= 0 || pos.Cy <= 0)
        {
            return;
        }

        var rect = new NativeRect { Left = pos.X, Top = pos.Y, Right = pos.X + pos.Cx, Bottom = pos.Y + pos.Cy };
        var monitor = MonitorFromRect(ref rect, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
        {
            return;
        }

        var edges = AutoHideEdges(info.Monitor);
        if (edges == ScreenEdges.None)
        {
            return;
        }

        var fit = TaskbarGap.Fit(ToPixel(rect), ToPixel(info.Monitor), edges);
        pos.X = fit.Left;
        pos.Y = fit.Top;
        pos.Cx = fit.Width;
        pos.Cy = fit.Height;
        Marshal.StructureToPtr(pos, windowPos, false);
    }
}
