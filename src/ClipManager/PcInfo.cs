using System.Runtime.InteropServices;

namespace ClipManager;

/// <summary>Kurze Angaben zum PC fürs Feedback (nichts Persönliches): Version, Windows, Grafikkarte.</summary>
internal static class PcInfo
{
    public static string Text
    {
        get
        {
            var version = Environment.OSVersion.Version;
            // Windows 11 meldet sich weiter als 10.0, erkennbar nur an der Build-Nummer
            var windows = $"Windows {(version.Build >= 22000 ? "11" : version.Major.ToString())} ({version.Build})";
            return string.Join(" · ", new[] { $"Clippy {AppUpdater.CurrentVersionText}", windows }.Concat(GraphicsCards()));
        }
    }

    /// <summary>Grafikkarten, an denen gerade ein Bildschirm hängt.</summary>
    private static IEnumerable<string> GraphicsCards()
    {
        var names = new List<string>();
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref device, 0); i++)
        {
            if ((device.StateFlags & AttachedToDesktop) != 0 && !string.IsNullOrWhiteSpace(device.Description))
            {
                names.Add(device.Description.Trim());
            }

            device.Size = Marshal.SizeOf<DisplayDevice>();
        }

        return names.Distinct();
    }

    private const uint AttachedToDesktop = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Key;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice info, uint flags);
}
