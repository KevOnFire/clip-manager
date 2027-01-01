using System.Runtime.InteropServices;

namespace ClippyRekorder;

/// <summary>
/// Hält die Aufnahme aus dem Lautstärkemixer von Windows heraus. Wer den Ton eines anderen Programms aufnimmt, steht dort wie jemand, der
/// selbst Ton macht, obwohl von hier nie etwas zu hören ist. Windows versteckt den Eintrag nur, wenn das schon beim allerersten Ton-Zugriff
/// des Vorgangs auf das Gerät gesagt wird. Deshalb öffnet die Aufnahme vor OBS selbst einen Zugang, der nie etwas abspielt, und behält ihn:
/// Alles, was OBS danach öffnet, gehört zum selben Eintrag.
/// </summary>
internal static unsafe partial class MixerEntry
{
    private const int Console = 0, Communications = 2;
    private const uint DisplayHide = 0x20000000;

    /// <summary>Gerät → offener Zugang (IAudioClient).</summary>
    private static readonly Dictionary<string, nint> Open = [];
    private static nint _devices;
    private static bool _told;

    /// <summary>Vor dem Anlegen der Tonquellen und ab und zu, falls der Lautsprecher gewechselt hat.</summary>
    public static void Hide()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            // Nach dem Abziehen oder einem Neustart des Windows-Tons ist der alte Zugang tot
            foreach (var (gone, client) in Open.Where(o => !IsAlive(o.Value)).ToList())
            {
                Release(client);
                Open.Remove(gone);
            }

            if (_devices == 0)
            {
                _ = CoInitializeEx(0, 0);
                Check(CoCreateInstance(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), 0, 1,
                    new Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), out _devices));
            }

            HideOn(Console);
            HideOn(Communications);
        }
        catch (COMException ex)
        {
            if (!_told)
            {
                _told = true;
                Log.Write($"Die Aufnahme bleibt im Lautstärkemixer zu sehen (0x{ex.HResult:X8})");
            }
        }
    }

    private static void HideOn(int role)
    {
        nint device, client = 0, text, format = 0;
        // Kein Lautsprecher da
        if (((delegate* unmanaged<nint, int, int, nint*, int>)Method(_devices, 4))(_devices, 0, role, &device) < 0)
        {
            return;
        }

        try
        {
            Check(((delegate* unmanaged<nint, nint*, int>)Method(device, 5))(device, &text));
            var id = Marshal.PtrToStringUni(text) ?? "";
            Marshal.FreeCoTaskMem(text);
            if (Open.ContainsKey(id))
            {
                return;
            }

            var audioClient = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
            Check(((delegate* unmanaged<nint, Guid*, uint, nint, nint*, int>)Method(device, 3))(device, &audioClient, 1, 0, &client));
            Check(((delegate* unmanaged<nint, nint*, int>)Method(client, 8))(client, &format));
            Check(((delegate* unmanaged<nint, int, uint, long, long, nint, nint, int>)Method(client, 3))(
                client, 0, DisplayHide, 1_000_000, 0, format, 0));
            FullVolume(client);
            Open[id] = client;
            client = 0;
        }
        finally
        {
            Marshal.FreeCoTaskMem(format);
            Release(client);
            Release(device);
        }
    }

    /// <summary>Wer den Regler früher heruntergezogen hat, käme sonst nicht mehr an ihn heran.</summary>
    private static void FullVolume(nint client)
    {
        nint volume;
        var iid = new Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8");
        if (((delegate* unmanaged<nint, Guid*, nint*, int>)Method(client, 14))(client, &iid, &volume) >= 0)
        {
            _ = ((delegate* unmanaged<nint, float, nint, int>)Method(volume, 3))(volume, 1, 0);
            _ = ((delegate* unmanaged<nint, int, nint, int>)Method(volume, 5))(volume, 0, 0);
            Release(volume);
        }
    }

    private static bool IsAlive(nint client)
    {
        uint waiting;
        return ((delegate* unmanaged<nint, uint*, int>)Method(client, 6))(client, &waiting) >= 0;
    }

    private static nint Method(nint thing, int index) => (*(nint**)thing)[index];

    private static void Release(nint thing)
    {
        if (thing != 0)
        {
            Marshal.Release(thing);
        }
    }

    private static void Check(int result)
    {
        if (result < 0)
        {
            throw new COMException(null, result);
        }
    }

    [LibraryImport("ole32.dll")] private static partial int CoInitializeEx(nint reserved, uint mode);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid type, nint outer, uint context, in Guid iid, out nint instance);
}
