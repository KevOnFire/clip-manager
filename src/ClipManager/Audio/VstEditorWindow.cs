using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using NAudio.Vst3;

namespace ClipManager.Audio;

/// <summary>
/// Eigenes Fenster mit der echten Oberfläche eines VST3-Plugins (wie in FL Studio). Größe richtet sich nach dem
/// Plugin; zieht das Plugin selbst die Größe, wächst das Fenster mit. Schließen hängt die Oberfläche ab
/// (muss vor dem Entladen des Plugins passieren).
/// </summary>
public sealed class VstEditorWindow : Window
{
    private readonly PluginViewHost _host;

    public VstEditorWindow(string title, Vst3PluginView view)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.CanMinimize;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x24));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _host = new PluginViewHost(view);
        Content = _host;
        Closed += (_, _) => _host.Dispose();
    }
}

/// <summary>
/// Bettet die Plugin-Oberfläche per HWND in WPF ein. Nach dem Beispiel aus NAudio (Vst3EditorHost, MIT):
/// eigene Fensterklasse statt „STATIC“, weil manche Plugins sonst nicht sauber andocken.
/// </summary>
internal sealed class PluginViewHost : HwndHost
{
    private const string ContainerClassName = "Clippy.VstEditorContainer";
    private static readonly object ClassLock = new();
    private static bool _classRegistered;
    private static WndProc? _wndProc; // festhalten, sonst räumt die Speicherbereinigung den Rückruf weg

    private readonly Vst3PluginView _view;
    private IntPtr _container;
    private float _scale = 1f;

    public PluginViewHost(Vst3PluginView view)
    {
        _view = view;
        _view.Resized += OnPluginResized;
    }

    private void OnPluginResized(object? sender, Vst3ViewSize size)
    {
        if (!CheckAccess())
        {
            Dispatcher.Invoke(() => ApplySize(size));
            return;
        }

        ApplySize(size);
    }

    private void ApplySize(Vst3ViewSize size)
    {
        // Plugin meldet echte Pixel, WPF rechnet in geräteunabhängigen Pixeln
        Width = _scale > 0 ? size.Width / _scale : size.Width;
        Height = _scale > 0 ? size.Height / _scale : size.Height;
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        var dpi = GetDpiForWindow(hwndParent.Handle);
        _scale = dpi > 0 ? dpi / 96f : 1f;
        EnsureClass();
        _container = CreateWindowEx(0, ContainerClassName, null, WsChild | WsVisible | WsClipChildren, 0, 0, 100, 100, hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_container == IntPtr.Zero)
        {
            throw new InvalidOperationException(Tr($"Fenster für das Plugin konnte nicht angelegt werden (Fehler {Marshal.GetLastWin32Error()}).",
                $"The plugin window couldn't be created (error {Marshal.GetLastWin32Error()})."));
        }

        _view.AttachTo(_container, _scale);
        ApplySize(_view.GetSize());
        return new HandleRef(this, _container);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        try
        {
            _view.Detach();
        }
        catch (Exception ex)
        {
            Core.Log.Error("Plugin-Oberfläche ließ sich nicht sauber schließen", ex);
        }

        if (_container != IntPtr.Zero)
        {
            DestroyWindow(_container);
            _container = IntPtr.Zero;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _view.Resized -= OnPluginResized;
            try
            {
                _view.Dispose();
            }
            catch (Exception ex)
            {
                Core.Log.Error("Plugin-Oberfläche ließ sich nicht freigeben", ex);
            }
        }

        base.Dispose(disposing);
    }

    private static void EnsureClass()
    {
        lock (ClassLock)
        {
            if (_classRegistered)
            {
                return;
            }

            _wndProc = DefWindowProc;
            var wc = new WndClassEx
            {
                cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = GetModuleHandle(null),
                hCursor = LoadCursor(IntPtr.Zero, (IntPtr)32512),
                hbrBackground = (IntPtr)(15 + 1),
                lpszClassName = ContainerClassName,
            };
            if (RegisterClassEx(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410)
            {
                throw new InvalidOperationException(Tr("Fensterklasse für Plugins konnte nicht angelegt werden.",
                    "The window class for plugins couldn't be created."));
            }

            _classRegistered = true;
        }
    }

    private const uint WsChild = 0x40000000;
    private const uint WsVisible = 0x10000000;
    private const uint WsClipChildren = 0x02000000;

    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string? windowName, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WndClassEx wc);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
