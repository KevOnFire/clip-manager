using System.Runtime.InteropServices;

namespace ClippyMini;

internal static unsafe class Win32
{
    public const uint WmDestroy = 0x2, WmClose = 0x10, WmCopyData = 0x4A, WmTimer = 0x113, WmDisplayChange = 0x7E, WmApp = 0x8000;
    public const uint WmLButtonDblClk = 0x203, WmRButtonUp = 0x205, WmContextMenu = 0x7B;
    public const uint WmActivate = 0x6, WmKeyDown = 0x100, WmMouseMove = 0x200, WmLButtonUp = 0x202, WmMouseLeave = 0x2A3;

    [StructLayout(LayoutKind.Sequential)]
    public struct WndClassEx
    {
        public uint Size, Style;
        public delegate* unmanaged<IntPtr, uint, IntPtr, IntPtr, IntPtr> WndProc;
        public int ClsExtra, WndExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public char* MenuName;
        public char* ClassName;
        public IntPtr IconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam, LParam;
        public uint Time;
        public Point Pt;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Size
    {
        public int W, H;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfoEx
    {
        public uint Size;
        public Rect Monitor, Work;
        public uint Flags;
        public fixed char Device[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TrackMouse
    {
        public uint Size, Flags;
        public IntPtr Hwnd;
        public uint HoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CopyData
    {
        public nint Id;
        public uint Bytes;
        public byte* Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NotifyIconData
    {
        public uint Size;
        public IntPtr Hwnd;
        public uint Id, Flags, CallbackMessage;
        public IntPtr Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IconInfo
    {
        public int IsIcon;
        public uint X, Y;
        public IntPtr Mask, Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Bitmap
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPels, YPels;
        public uint ClrUsed, ClrImportant, Unused;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BlendFunction
    {
        public byte Op, Flags, Alpha, Format;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfo
    {
        public uint Size;
        public IntPtr Reserved, Desktop, Title;
        public uint X, Y, Width, Height, CharsX, CharsY, Fill, Flags;
        public ushort Show, Reserved2;
        public IntPtr Reserved3, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll")] public static extern IntPtr GetModuleHandleW(char* name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr CreateMutexW(IntPtr attributes, int owner, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr OpenMutexW(uint access, int inherit, string name);
    [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] public static extern int SetProcessWorkingSetSize(IntPtr process, nint min, nint max);
    [DllImport("kernel32.dll")] public static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, char* name, uint flags, uint access);
    [DllImport("kernel32.dll")] public static extern int SetWaitableTimer(IntPtr timer, long* due, int period, IntPtr routine, IntPtr arg, int resume);
    [DllImport("kernel32.dll")] public static extern int CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, int inherit, uint pid);
    [DllImport("kernel32.dll")] public static extern int QueryFullProcessImageNameW(IntPtr process, uint flags, char* name, uint* length);
    [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr handle, uint ms);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern int CreateProcessW(string? app, char* line, IntPtr processAttributes,
        IntPtr threadAttributes, int inherit, uint flags, IntPtr environment, string? folder, StartupInfo* startup, ProcessInfo* process);
    [DllImport("kernel32.dll")] public static extern int TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr OpenEventW(uint access, int inherit, string name);
    [DllImport("kernel32.dll")] public static extern int SetEvent(IntPtr handle);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentProcessId();
    [DllImport("kernel32.dll")] public static extern int ProcessIdToSessionId(uint pid, uint* session);
    [DllImport("kernel32.dll")] public static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("advapi32.dll")] public static extern int OpenProcessToken(IntPtr process, uint access, IntPtr* token);
    [DllImport("advapi32.dll")] public static extern int GetTokenInformation(IntPtr token, int kind, void* data, uint size, uint* needed);
    [DllImport("advapi32.dll")] public static extern int ConvertSidToStringSidW(IntPtr sid, char** text);
    [DllImport("kernel32.dll")] public static extern int GetExitCodeProcess(IntPtr process, uint* code);
    [DllImport("kernel32.dll")] public static extern int RegisterWaitForSingleObject(IntPtr* wait, IntPtr handle, delegate* unmanaged<IntPtr, byte, void> callback,
        IntPtr context, uint ms, uint flags);
    [DllImport("kernel32.dll")] public static extern int UnregisterWaitEx(IntPtr wait, IntPtr done);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr attributes, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll")] public static extern int WriteFile(IntPtr file, byte* data, uint bytes, uint* written, IntPtr overlapped);
    [DllImport("winmm.dll")] public static extern int PlaySoundW(char* sound, IntPtr module, uint flags);

    [DllImport("user32.dll")] public static extern int MessageBeep(uint type);
    [DllImport("user32.dll")] public static extern IntPtr CreateIconFromResourceEx(byte* data, uint bytes, int isIcon, uint version, int w, int h, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint PrivateExtractIconsW(string file, int index, int w, int h, IntPtr* icons, uint* ids, uint count, uint flags);
    [DllImport("user32.dll")] public static extern int DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, uint step, IntPtr brush, uint flags);
    [DllImport("user32.dll")] public static extern int DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] public static extern ushort RegisterClassExW(WndClassEx* wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateWindowExW(uint exStyle, string className, string? title, uint style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] public static extern int DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetMessageW(Msg* msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] public static extern int PeekMessageW(Msg* msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] public static extern int TranslateMessage(Msg* msg);
    [DllImport("user32.dll")] public static extern IntPtr DispatchMessageW(Msg* msg);
    [DllImport("user32.dll")] public static extern int PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] public static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr* handles, uint ms, uint mask, uint flags);
    [DllImport("user32.dll")] public static extern nuint SetTimer(IntPtr hwnd, nuint id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] public static extern int KillTimer(IntPtr hwnd, nuint id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string? className, string? title);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, uint* pid);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern int GetWindowTextW(IntPtr hwnd, char* text, int max);
    [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, IntPtr* result);
    [DllImport("user32.dll")] public static extern int GetIconInfo(IntPtr icon, IconInfo* info);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] public static extern int SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern int AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] public static extern int IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern int IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern int IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern int ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] public static extern int SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] public static extern int SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] public static extern int UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, Point* pos, Size* size, IntPtr src, Point* srcPos, uint key, BlendFunction* blend, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] public static extern int ChangeWindowMessageFilterEx(IntPtr hwnd, uint msg, uint action, IntPtr info);
    [DllImport("user32.dll")] public static extern int SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(Point pt, uint flags);
    [DllImport("user32.dll")] public static extern int GetMonitorInfoW(IntPtr monitor, MonitorInfoEx* info);
    [DllImport("user32.dll")] public static extern int EnumDisplayMonitors(IntPtr dc, IntPtr clip, delegate* unmanaged<IntPtr, IntPtr, Rect*, IntPtr, int> proc, IntPtr data);
    [DllImport("user32.dll")] public static extern IntPtr LoadImageW(IntPtr instance, IntPtr name, uint type, int w, int h, uint flags);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] public static extern int GetCursorPos(Point* pt);
    [DllImport("user32.dll")] public static extern int TrackMouseEvent(TrackMouse* track);
    [DllImport("user32.dll")] public static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr monitor, int kind, uint* x, uint* y);

    [DllImport("shell32.dll")] public static extern int Shell_NotifyIconW(uint message, NotifyIconData* data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr ShellExecuteW(IntPtr hwnd, string? verb, string file, string? args, string? dir, int show);

    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern int DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr dc, BitmapInfoHeader* info, uint usage, void** bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] public static extern int DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] public static extern int GdiFlush();
    [DllImport("gdi32.dll")] public static extern int GetObjectW(IntPtr obj, int size, void* data);
}
