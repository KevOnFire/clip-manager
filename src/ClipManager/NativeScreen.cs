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

    private const uint AbmGetAutoHideBarEx = 0x0000000b;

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
        }
        catch (Exception ex)
        {
            Log.Error("Taskleiste konnte nicht abgefragt werden", ex);
        }

        return edges;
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
