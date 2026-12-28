using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using ClippyRekorder.Native;

namespace ClippyRekorder;

/// <summary>Startet den Kern von OBS und lädt nur die Module, die fürs Aufnehmen nötig sind. Alles vom selben Thread aufrufen.</summary>
internal static unsafe class ObsCore
{
    private const string VstModule = "obs-vst";

    /// <summary>nv-filters = NVIDIAs Geräusch-Entfernung. Ohne passende Karte meldet es sich selbst ab.</summary>
    private static readonly string[] Modules =
        ["win-capture", "win-wasapi", "obs-ffmpeg", "obs-nvenc", "obs-qsv11", "obs-x264", "obs-filters", "nv-filters"];

    private static readonly string[] LinuxModules = ["linux-capture", "linux-pulseaudio", "obs-ffmpeg", "obs-x264", "obs-filters"];

    private static readonly HashSet<string> Loaded = [];

    /// <summary>Jede Zeile aus dem OBS-Protokoll. Kommt von irgendeinem Thread.</summary>
    public static Action<string>? LogLine;

    public static void Start(string locale)
    {
        if (OperatingSystem.IsWindows() && !File.Exists(Path.Combine(Files.Program, "obs.dll")))
        {
            throw new RecorderException(Tr("Der Aufnahme-Kern fehlt. Installier Clippy bitte neu.",
                "The recording core is missing. Please reinstall Clippy."));
        }

        // Doppelter Boden zu NoModuleFolder: Fragt ein Modul doch einmal im Internet nach, landet es im Nichts
        foreach (var name in new[] { "https_proxy", "http_proxy", "ALL_PROXY" })
        {
            Environment.SetEnvironmentVariable(name, "http://127.0.0.1:9");
        }

        Obs.Prepare();
        Obs.base_set_log_handler(&OnLog, 0);
        Obs.base_set_crash_handler(&OnCrash, 0);

        // OBS sucht die Dateien für Vulkan-Spiele beim Laden unter „..\..\core“, weil obs64.exe sonst in bin\64bit läuft
        var before = Environment.CurrentDirectory;
        var data = OperatingSystem.IsWindows() ? Path.Combine(Files.Program, "data", "libobs") : "/usr/share/obs/libobs";
        Environment.CurrentDirectory = data;
        try
        {
            if (!Obs.obs_startup(locale, Files.NoModuleFolder, 0))
            {
                throw new RecorderException(Tr("Der Aufnahme-Kern startet nicht.", "The recording core won't start."));
            }

            Obs.obs_add_data_path(data.Replace('\\', '/') + "/");
        }
        finally
        {
            Environment.CurrentDirectory = before;
        }

        Log.Write($"OBS-Kern {Obs.Version}");
    }

    /// <summary>Braucht Bild und Ton, also erst nach <see cref="SetVideo"/>.</summary>
    public static void LoadModules()
    {
        // Auch hier: win-capture richtet beim Laden die Vulkan-Aufnahme relativ zum aktuellen Ordner ein
        var before = Environment.CurrentDirectory;
        if (OperatingSystem.IsWindows())
        {
            Environment.CurrentDirectory = Path.Combine(Files.Program, "data", "libobs");
        }

        foreach (var module in OperatingSystem.IsWindows() ? Modules : LinuxModules)
        {
            Load(module);
        }

        Environment.CurrentDirectory = before;
        Obs.obs_post_load_modules();
    }

    /// <summary>
    /// Vor dem Anlegen eines Filters fragen. VST-Plugins ziehen einiges an Speicher nach, ihr Modul kommt deshalb erst dazu, wenn wirklich
    /// eins gebraucht wird. Und sie sind fremde Programme, die mit allen Rechten der Aufnahme laufen.
    /// </summary>
    public static bool CanUse(string filterId, JsonObject settings)
    {
        if (filterId != "vst_filter")
        {
            return true;
        }

        if (OperatingSystem.IsWindows() && Win32.HasExtraRights)
        {
            Log.Write("VST-Plugins gibt es nicht, solange die Aufnahme als Administrator läuft");
            return false;
        }

        if (!VstGuard.Allow(settings))
        {
            return false;
        }

        Load(VstModule);
        return true;
    }

    private static void Load(string module)
    {
        if (!Loaded.Add(module))
        {
            return;
        }

        var (file, data) = OperatingSystem.IsWindows()
            ? (Path.Combine(Files.Program, "core", module, module + ".dll"), Path.Combine(Files.Program, "core", module, "data"))
            : ($"/usr/lib/x86_64-linux-gnu/obs-plugins/{module}.so", $"/usr/share/obs/obs-plugins/{module}");
        if (!File.Exists(file))
        {
            Log.Write($"Modul {module} fehlt");
            return;
        }

        var code = Obs.obs_open_module(out var handle, file.Replace('\\', '/'), data.Replace('\\', '/'));
        if (code != 0 || !Obs.obs_init_module(handle))
        {
            Log.Write($"Modul {module} nicht geladen ({code})");
        }
    }

    public static void SetVideo(VideoSize size, Settings settings, int fpsNum, int fpsDen)
    {
        var module = Marshal.StringToCoTaskMemUTF8(OperatingSystem.IsWindows() ? "libobs-d3d11" : "/usr/lib/x86_64-linux-gnu/libobs-opengl.so.30");
        try
        {
            var info = new Obs.VideoInfo
            {
                GraphicsModule = module,
                FpsNum = (uint)fpsNum,
                FpsDen = (uint)fpsDen,
                BaseWidth = (uint)size.BaseWidth,
                BaseHeight = (uint)size.BaseHeight,
                OutputWidth = (uint)size.Width,
                OutputHeight = (uint)size.Height,
                Format = settings.Format.ToUpperInvariant() switch { "I420" => 1, "I444" => 10, "I010" => 17, "P010" => 18, "RGB" or "BGRA" => 7, _ => 2 },
                GpuConversion = 1,
                ColorSpace = settings.ColorSpace switch { "601" => 1, "sRGB" => 3, "2100PQ" => 4, "2100HLG" => 5, _ => 2 },
                Range = settings.Range.Equals("Full", StringComparison.OrdinalIgnoreCase) ? 2 : 1,
                Scale = settings.Scale.ToLowerInvariant() switch { "bilinear" => 3, "lanczos" => 4, "area" => 5, _ => 2 },
            };
            var code = Obs.obs_reset_video(ref info);
            if (code != 0)
            {
                throw new RecorderException(code == -2
                    ? Tr("Die Grafikkarte kann das nicht aufnehmen. Ist der Grafiktreiber aktuell?",
                        "The graphics card can't record this. Is the graphics driver up to date?")
                    : Tr($"Das Bild ließ sich nicht einrichten (OBS-Fehler {code}).", $"The video couldn't be set up (OBS error {code})."));
            }

            Obs.obs_set_video_levels(settings.SdrWhite, settings.HdrPeak);
        }
        finally
        {
            Marshal.FreeCoTaskMem(module);
        }
    }

    public static void SetAudio(Settings settings)
    {
        var info = new Obs.AudioInfo
        {
            SamplesPerSecond = (uint)settings.SampleRate,
            Speakers = settings.Speakers switch { "Mono" => 1, "2.1" => 3, "4.0" => 4, "4.1" => 5, "5.1" => 6, "7.1" => 8, _ => 2 },
        };
        if (!Obs.obs_reset_audio2(ref info))
        {
            throw new RecorderException(Tr("Der Ton ließ sich nicht einrichten.", "The audio couldn't be set up."));
        }
    }

    public static void Stop()
    {
        Obs.obs_shutdown();
        Obs.base_set_log_handler(null, 0);
    }

    /// <summary>Einstellungen als obs_data, danach mit <c>obs_data_release</c> freigeben.</summary>
    public static nint Data(JsonObject settings)
    {
        var data = Obs.obs_data_create_from_json(settings.ToJsonString());
        return data != 0 ? data : Obs.obs_data_create();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnLog(int level, byte* format, nint args, nint param)
    {
        try
        {
            // 400 = Debug. Davon gibt es sehr viel
            if (level < 400)
            {
                var text = WithoutTitles(Obs.Format(format, args));
                Log.Write($"[OBS{(level <= 100 ? " FEHLER" : level <= 200 ? " Warnung" : "")}] {text}");
                LogLine?.Invoke(text);
            }
        }
        catch (Exception)
        {
            // Aus OBS heraus darf hier nichts hochgehen
        }
    }

    /// <summary>In Fenstertiteln stehen auch mal Namen von Servern, Dateien oder Freunden. Das Protokoll schickt man weiter, dort haben sie nichts verloren.</summary>
    private static string WithoutTitles(string text) => !text.Contains("title:", StringComparison.Ordinal) ? text
        : string.Join('\n', text.Split('\n').Select(line => line.TrimStart().StartsWith("title:", StringComparison.Ordinal) ? "\ttitle: …" : line));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnCrash(byte* format, nint args, nint param)
    {
        try
        {
            Log.Write($"[OBS ABSTURZ] {Obs.Format(format, args)}");
        }
        catch (Exception)
        {
            // Geht gleich sowieso zu
        }

        Environment.FailFast(null);
    }
}

/// <summary>Größe der Arbeitsfläche und des fertigen Videos, beides gerade Zahlen.</summary>
internal readonly record struct VideoSize(int BaseWidth, int BaseHeight, int Width, int Height)
{
    /// <summary>H.264 in der Grafikkarte geht nur bis zu dieser Breite.</summary>
    private const int MaxH264Width = 4096;

    public static VideoSize For(Settings settings, (int Width, int Height) monitor, bool h264)
    {
        var (width, height) = settings.BaseWidth >= 32 && settings.BaseHeight >= 32
            ? (settings.BaseWidth, settings.BaseHeight)
            : monitor is { Width: >= 32, Height: >= 32 } ? monitor : (1920, 1080);
        var (outWidth, outHeight) = settings.OutputHeight < 32 ? (width, height)
            : settings.OutputWidth >= 32 ? (settings.OutputWidth, settings.OutputHeight)
            : ((int)Math.Round((double)width * settings.OutputHeight / height), settings.OutputHeight);
        if (h264 && outWidth > MaxH264Width)
        {
            (outWidth, outHeight) = (MaxH264Width, (int)((long)outHeight * MaxH264Width / outWidth));
        }

        return new VideoSize(width & ~1, height & ~1, outWidth & ~3, outHeight & ~1);
    }
}

/// <summary>Fehler mit einer Meldung, die man dem Nutzer so zeigen kann.</summary>
internal sealed class RecorderException(string message) : Exception(message);
