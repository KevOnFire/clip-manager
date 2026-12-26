using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipManager.Core;
using ClipManager.Core.Library;
using Microsoft.Win32;

namespace ClipManager;

/// <summary>
/// Icons installierter Programme für Spiele, die nicht bei Steam sind (Valorant, Minecraft, Fortnite …): gesucht wird
/// der genau gleiche Name in der Liste „Alle Apps“ von Windows (auch Store-Apps), bei Epic und unter „Installierte Apps“.
/// </summary>
internal static class ShellIcons
{
    private const int IconSize = 64;
    private static readonly Lazy<Dictionary<string, string>> Programs = new(FindPrograms);

    /// <summary>Icon des Programms mit diesem Namen (auch „… Launcher“), oder null.</summary>
    public static BitmapSource? Find(string game) => OnSta(() =>
    {
        var key = ClipGames.Key(game);
        return Programs.Value.TryGetValue(key, out var item) || Programs.Value.TryGetValue(key + "launcher", out item)
            ? IconOf(item)
            : null;
    });

    /// <summary>Icon einer Datei, z.B. einer selbst gewählten .exe.</summary>
    public static BitmapSource? FromFile(string file)
    {
        // Direkt aus der Datei; nur ohne eigenes Icon das, was Windows im Explorer zeigt.
        var handles = new IntPtr[1];
        if (PrivateExtractIcons(file, 0, IconSize, IconSize, handles, IntPtr.Zero, 1, 0) != 1 || handles[0] == IntPtr.Zero)
        {
            return OnSta(() => IconOf(file));
        }

        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(handles[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            DestroyIcon(handles[0]);
        }
    }

    /// <summary>Die Windows-Shell verlangt einen STA-Thread.</summary>
    private static T OnSta<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }) { IsBackground = true, Name = "Spiel-Icons" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return error == null ? result : throw new InvalidOperationException("Icon aus Windows lesen", error);
    }

    /// <summary>Name (als Schlüssel) → Adresse für die Shell (App-Kennung oder Datei).</summary>
    private static Dictionary<string, string> FindPrograms()
    {
        var programs = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string? name, string address)
        {
            if (name != null && ClipGames.Key(name) is { Length: > 0 } key)
            {
                programs.TryAdd(key, address);
            }
        }

        foreach (var source in new Action<Action<string?, string>>[] { AddApps, AddEpic, AddInstalled })
        {
            try
            {
                source(Add);
            }
            catch (Exception ex)
            {
                Log.Error($"Spiel-Icons: {source.Method.Name}", ex);
            }
        }

        return programs;
    }

    private static void AddApps(Action<string?, string> add)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!)!;
        dynamic items = shell.NameSpace("shell:AppsFolder").Items();
        for (var i = 0; i < (int)items.Count; i++)
        {
            var item = items.Item(i);
            add((string?)item.Name, @"shell:AppsFolder\" + (string)item.Path);
        }
    }

    private static void AddEpic(Action<string?, string> add)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*.item"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            string? Text(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (Text("InstallLocation") is { Length: > 0 } install && Text("LaunchExecutable") is { Length: > 0 } exe
                && Path.GetFullPath(Path.Combine(install, exe)) is var path && File.Exists(path))
            {
                add(Text("DisplayName"), path);
            }
        }
    }

    private static void AddInstalled(Action<string?, string> add)
    {
        const string uninstall = @"Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var (root, path) in new[]
        {
            (Registry.CurrentUser, @"Software\" + uninstall),
            (Registry.LocalMachine, @"Software\" + uninstall),
            (Registry.LocalMachine, @"Software\WOW6432Node\" + uninstall),
        })
        {
            using var list = root.OpenSubKey(path);
            foreach (var name in list?.GetSubKeyNames() ?? [])
            {
                using var program = list!.OpenSubKey(name);
                if (program?.GetValue("DisplayName") is string title && program.GetValue("DisplayIcon") is string icon)
                {
                    // „C:\Spiel\spiel.exe,0“ → nur die Datei
                    var comma = icon.LastIndexOf(',');
                    var file = (comma > 0 && int.TryParse(icon[(comma + 1)..], out _) ? icon[..comma] : icon).Trim('"', ' ');
                    if (Path.IsPathFullyQualified(file) && File.Exists(file))
                    {
                        add(title, file);
                    }
                }
            }
        }
    }

    private static BitmapSource? IconOf(string address)
    {
        var id = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(address, IntPtr.Zero, ref id, out var item) != 0)
        {
            return null;
        }

        const int iconOnly = 0x4;
        if (item.GetImage(new NativeSize { Width = IconSize, Height = IconSize }, iconOnly, out var bitmap) != 0)
        {
            return null;
        }

        try
        {
            return ReadBitmap(bitmap);
        }
        finally
        {
            DeleteObject(bitmap);
        }
    }

    /// <summary>HBITMAP mit Durchsichtigkeit lesen (CreateBitmapSourceFromHBitmap verliert sie).</summary>
    private static BitmapSource? ReadBitmap(IntPtr bitmap)
    {
        if (GetObject(bitmap, Marshal.SizeOf<NativeBitmap>(), out var info) == 0 || info.Width <= 0 || info.Height <= 0)
        {
            return null;
        }

        var header = new BitmapInfo { Size = 40, Width = info.Width, Height = -info.Height, Planes = 1, BitCount = 32 };
        var pixels = new byte[info.Width * info.Height * 4];
        var dc = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(dc, bitmap, 0, (uint)info.Height, pixels, ref header, 0) == 0)
            {
                return null;
            }
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, dc);
        }

        // Alte Icons ohne Durchsichtigkeit haben überall Alpha 0.
        var opaque = true;
        for (var i = 3; i < pixels.Length && opaque; i += 4)
        {
            opaque = pixels[i] == 0;
        }

        var image = BitmapSource.Create(info.Width, info.Height, 96, 96, opaque ? PixelFormats.Bgr32 : PixelFormats.Pbgra32, null, pixels, info.Width * 4);
        image.Freeze();
        return image;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public IntPtr Bits;
    }

    /// <summary>BITMAPINFOHEADER plus Platz für die Farbmasken, die GetDIBits dahinter schreiben darf.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
        public int Mask0;
        public int Mask1;
        public int Mask2;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int width, int height, [Out] IntPtr[] icons, IntPtr ids, uint count, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(IntPtr handle, int size, out NativeBitmap bitmap);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapInfo info, uint usage);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);
}
