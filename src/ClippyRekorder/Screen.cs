using System.Runtime.InteropServices;
using ClippyRekorder.Native;

namespace ClippyRekorder;

/// <summary>Größe und Kennung der Monitore in echten Pixeln (dafür sorgt PerMonitorV2 in app.manifest).</summary>
internal static unsafe class Screen
{
    private static readonly List<nint> Found = [];

    /// <summary>Größe des Monitors mit dieser Kennung, sonst des Hauptmonitors. (0, 0) = unbekannt.</summary>
    public static (int Width, int Height) SizeOf(string id)
    {
        var area = AreaOf(id);
        return (area.Width, area.Height);
    }

    /// <summary>Dasselbe mit Lage, leer = unbekannt.</summary>
    public static Win32.Rect AreaOf(string id)
    {
        if (!OperatingSystem.IsWindows())
        {
            return default;
        }

        Found.Clear();
        Win32.EnumDisplayMonitors(0, 0, &OnMonitor, 0);
        foreach (var monitor in Found)
        {
            if (id.Length > 0 && IdOf(monitor) == id)
            {
                return AreaOf(monitor);
            }
        }

        return AreaOf(Primary);
    }

    /// <summary>Kennung, unter der OBS den Hauptmonitor kennt.</summary>
    public static string PrimaryId() => OperatingSystem.IsWindows() ? IdOf(Primary) : "";

    /// <summary>Kennung des Monitors, auf dem dieses Fenster ist.</summary>
    public static string IdOfWindow(nint window) => IdOf(Win32.MonitorFromWindow(window, 2));

    /// <summary>Der Inhalt eines Fensters ohne Titelleiste und Rand, in Pixeln auf dem Desktop. Leer = gibt es nicht (mehr).</summary>
    public static Win32.Rect ContentOf(nint window)
    {
        long corner = 0;
        if (!Win32.GetClientRect(window, out var area) || !Win32.ClientToScreen(window, ref corner))
        {
            return default;
        }

        var (x, y) = ((int)corner, (int)(corner >> 32));
        return new Win32.Rect { Left = x, Top = y, Right = x + area.Width, Bottom = y + area.Height };
    }

    private static nint Primary => Win32.MonitorFromPoint(0, 1);

    private static Win32.Rect AreaOf(nint monitor)
    {
        var info = new Win32.MonitorInfo { Size = sizeof(Win32.MonitorInfo) };
        return Win32.GetMonitorInfo(monitor, ref info) ? info.Area : default;
    }

    private static string IdOf(nint monitor)
    {
        var info = new Win32.MonitorInfo { Size = sizeof(Win32.MonitorInfo) };
        var device = new Win32.DisplayDevice { Size = sizeof(Win32.DisplayDevice) };
        return Win32.GetMonitorInfo(monitor, ref info) && Win32.EnumDisplayDevices(info.Device, 0, ref device, 1) ? new string(device.Id) : "";
    }

    [UnmanagedCallersOnly]
    private static int OnMonitor(nint monitor, nint dc, nint area, nint param)
    {
        Found.Add(monitor);
        return 1;
    }
}
