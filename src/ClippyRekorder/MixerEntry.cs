using System.Runtime.InteropServices;

namespace ClippyRekorder;

/// <summary>
/// Hält die Aufnahme aus dem Lautstärkemixer von Windows heraus. Wer den Ton eines anderen Programms aufnimmt, steht dort wie jemand, der
/// selbst Ton macht, obwohl von hier nie etwas zu hören ist. Windows versteckt den Eintrag nur, wenn das schon beim allerersten Ton-Zugriff
/// des Vorgangs auf das Gerät gesagt wird. Deshalb öffnet die Aufnahme vor OBS selbst einen Zugang, der nie etwas abspielt, und behält ihn:
/// Alles, was OBS danach öffnet, gehört zum selben Eintrag. Das alte Mixer-Fenster zeigt nur Lautsprecher, die Windows-Einstellungen auch
/// Programme, die das Mikro benutzen, deshalb dasselbe für jedes eingestellte Mikro.
/// </summary>
internal static unsafe partial class MixerEntry
{
    private const int Output = 0, Input = 1, Console = 0, Communications = 2;
    private const uint DisplayHide = 0x20000000;

    /// <summary>Gerät → offener Zugang (IAudioClient).</summary>
    private static readonly Dictionary<string, nint> Open = [];

    private static nint _devices;
    private static bool _told;

    /// <summary>Vor dem Anlegen der Tonquellen und ab und zu, falls der Lautsprecher gewechselt hat.</summary>
    public static void Hide(IReadOnlyList<AudioSource> sources)
    {
        // Der Test braucht auch die Aufnahme, wie sie vorher war
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("CLIPPY_TEST_MIXER") == "1")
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

            // Der Ton einzelner Programme hängt immer am Standard-Lautsprecher
            HideOnDefault(Output, Console);
            foreach (var source in sources)
            {
                var flow = source.ObsId switch { "wasapi_input_capture" => Input, "wasapi_output_capture" => Output, _ => -1 };
                if (flow < 0)
                {
                    continue;
                }

                // Wie OBS: „Standard“ ist bei Mikros das für Gespräche
                if (source.Settings["device_id"]?.ToString() is { Length: > 0 } id && id != "default")
                {
                    HideOn(id);
                }
                else
                {
                    HideOnDefault(flow, flow == Input ? Communications : Console);
                }
            }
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

    private static void HideOnDefault(int flow, int role)
    {
        nint device;
        if (((delegate* unmanaged<nint, int, int, nint*, int>)Method(_devices, 4))(_devices, flow, role, &device) >= 0)
        {
            HideOn(device);
        }
    }

    private static void HideOn(string id)
    {
        nint device;
        if (Open.ContainsKey(id))
        {
            return;
        }

        fixed (char* name = id)
        {
            if (((delegate* unmanaged<nint, char*, nint*, int>)Method(_devices, 5))(_devices, name, &device) >= 0)
            {
                HideOn(device);
            }
        }
    }

    private static void HideOn(nint device)
    {
        nint client = 0, text, format = 0;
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
            if (((delegate* unmanaged<nint, Guid*, uint, nint, nint*, int>)Method(device, 3))(device, &audioClient, 1, 0, &client) < 0)
            {
                return; // Gerät ist gerade nicht angeschlossen
            }

            Check(((delegate* unmanaged<nint, nint*, int>)Method(client, 8))(client, &format));
            var visible = Visible().Contains(id);
            Check(((delegate* unmanaged<nint, int, uint, long, long, nint, nint, int>)Method(client, 3))(
                client, 0, visible ? 0 : DisplayHide, 1_000_000, 0, format, 0));
            // Den gemerkten Regler setzt Windows manchmal erst kurz danach
            var untouched = IsUntouched(client);
            for (var i = 0; i < 5 && untouched; i++)
            {
                Thread.Sleep(100);
                untouched = IsUntouched(client);
            }

            if (untouched == visible)
            {
                Remember(id, !untouched);
            }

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

    /// <summary>
    /// Geräte, bei denen jemand die Aufnahme im Mixer leiser oder stumm gestellt hat. Da muss der Eintrag bleiben, sonst käme man nicht mehr
    /// an den Regler. Ob er zu sehen ist, steht für Windows aber schon fest, bevor sich der Regler lesen lässt: Es gilt ab dem nächsten Start.
    /// </summary>
    private static string[] Visible()
    {
        try
        {
            return File.Exists(Files.MixerVisible) ? File.ReadAllLines(Files.MixerVisible) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void Remember(string id, bool visible)
    {
        Log.Write(visible ? "Im Lautstärkemixer leiser oder stumm gestellt, ab dem nächsten Start ist der Eintrag wieder zu sehen"
            : "Im Lautstärkemixer wieder normal laut, ab dem nächsten Start ist der Eintrag weg");
        try
        {
            var others = Visible().Where(line => line != id);
            Directory.CreateDirectory(Files.LogFolder);
            File.WriteAllLines(Files.MixerVisible, visible ? others.Append(id) : others);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("Das ließ sich nicht merken: " + ex.Message);
        }
    }

    /// <summary>Regler ganz oben und nicht stumm.</summary>
    private static bool IsUntouched(nint client)
    {
        nint volume;
        float level = 1;
        var muted = 0;
        var iid = new Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8");
        if (((delegate* unmanaged<nint, Guid*, nint*, int>)Method(client, 14))(client, &iid, &volume) >= 0)
        {
            _ = ((delegate* unmanaged<nint, float*, int>)Method(volume, 4))(volume, &level);
            _ = ((delegate* unmanaged<nint, int*, int>)Method(volume, 6))(volume, &muted);
            Release(volume);
        }

        return level > 0.99f && muted == 0;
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
