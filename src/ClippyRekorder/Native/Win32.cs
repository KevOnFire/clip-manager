using System.Runtime.InteropServices;

namespace ClippyRekorder.Native;

/// <summary>Was wir von Windows direkt brauchen.</summary>
internal static unsafe partial class Win32
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Right, Bottom;

        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo
    {
        public int Size;
        public Rect Area, WorkArea;
        public uint Flags;
        public fixed char Device[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DisplayDevice
    {
        public int Size;
        public fixed char Name[32];
        public fixed char Text[128];
        public uint Flags;
        public fixed char Id[128];
        public fixed char Key[128];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BitmapInfo
    {
        public int Size, Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int DotsX, DotsY;
        public uint Colors, Important, Table;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CopyData
    {
        public nint Id;
        public int Bytes;
        public byte* Data;
    }

    [LibraryImport("user32.dll")]
    public static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    public static partial nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseDesktop(nint desktop);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowRect(nint window, out Rect area);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetClientRect(nint window, out Rect area);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ClientToScreen(nint window, ref long point);

    [LibraryImport("user32.dll")]
    public static partial nint WindowFromPoint(long point);

    [LibraryImport("user32.dll")]
    public static partial nint GetDC(nint window);

    [LibraryImport("user32.dll")]
    public static partial int ReleaseDC(nint window, nint dc);

    [LibraryImport("gdi32.dll")]
    public static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeleteDC(nint dc);

    [LibraryImport("gdi32.dll")]
    public static partial nint CreateDIBSection(nint dc, BitmapInfo* info, uint usage, out byte* bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    public static partial nint SelectObject(nint dc, nint thing);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeleteObject(nint thing);

    [LibraryImport("gdi32.dll")]
    public static partial int SetStretchBltMode(nint dc, int mode);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool StretchBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, int fromWidth, int fromHeight, uint how);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GdiFlush();

    [LibraryImport("user32.dll")]
    public static partial uint GetWindowThreadProcessId(nint window, out uint process);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static partial nint GetWindowLongPtr(nint window, int index);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
    public static partial int GetWindowText(nint window, char* text, int length);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    public static partial int GetClassName(nint window, char* text, int length);

    [LibraryImport("user32.dll")]
    public static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll")]
    public static partial nint MonitorFromPoint(long point, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumDisplayDevices(char* device, uint index, ref DisplayDevice info, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumDisplayMonitors(nint dc, nint clip, delegate* unmanaged<nint, nint, nint, nint, int> callback, nint param);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint FindWindow(string className, string? title);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    public static partial nint SendMessageTimeout(nint window, uint message, nint wParam, ref CopyData data, uint flags, uint timeout, out nint result);

    [LibraryImport("kernel32.dll")]
    public static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool QueryFullProcessImageName(nint process, uint flags, char* path, ref int length);

    [LibraryImport("kernel32.dll")]
    public static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(nint process, int kind, uint* data, int size);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(nint token, int kind, int* value, int size, out int needed);

    /// <summary>
    /// Läuft als Administrator, während andere Programme desselben Benutzers weniger dürfen. Ist die Benutzerkontensteuerung ganz aus,
    /// gibt es diesen Unterschied nicht.
    /// </summary>
    public static bool HasExtraRights { get; } = ReadExtraRights();

    private static bool ReadExtraRights()
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x8, out var token))
        {
            return false;
        }

        var type = 0;
        var ok = GetTokenInformation(token, 18, &type, sizeof(int), out _); // TokenElevationType, 2 = volle Rechte
        CloseHandle(token);
        return ok && type == 2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public int Size, PageFaults;
        public nuint PeakWorkingSet, WorkingSet, QuotaPeakPaged, QuotaPaged, QuotaPeakNonPaged, QuotaNonPaged, Pagefile, PeakPagefile, Private;

        /// <summary>Genau die Zahl aus dem Taskmanager, gibt es erst seit Windows 10 22H2.</summary>
        public nuint PrivateWorkingSet;
        public ulong SharedCommit;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessMemoryInfo(nint process, MemoryCounters* counters, int size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessWorkingSetSize(nint process, nint min, nint max);

    /// <summary>Speicher wie im Taskmanager, null = dieses Windows verrät ihn nicht.</summary>
    public static long? PrivateMemory()
    {
        var counters = new MemoryCounters { Size = sizeof(MemoryCounters) };
        return GetProcessMemoryInfo(GetCurrentProcess(), &counters, counters.Size) && counters.PrivateWorkingSet > 0 ? (long)counters.PrivateWorkingSet : null;
    }

    /// <summary>Gibt zurück, was gerade nicht gebraucht wird.</summary>
    public static void TrimMemory() => SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);

    [LibraryImport("rtworkq.dll")]
    private static partial int RtwqStartup();

    /// <summary>
    /// Wie OBS beim Start: Ein Programm ohne Fenster drosselt Windows 11 sonst, dann kommen Bilder zu spät.
    /// Und die Tonquellen teilen sich einen Ton-Thread, statt jede einen eigenen zu haben.
    /// </summary>
    public static void PrepareForRecording()
    {
        try
        {
            // ProcessPowerThrottling: Version 1, Tempo-Drosselung und „grober Takt“ beide aus
            var state = stackalloc uint[] { 1, 1 | 4, 0 };
            SetProcessInformation(GetCurrentProcess(), 4, state, 12);
            _ = RtwqStartup();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Älteres Windows, geht auch so
        }
    }
}
