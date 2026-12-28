using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using ClipManager.Core;
using ClipManager.Core.Settings;
using ClipManager.Core.Toast;

namespace ClipManager;

/// <summary>Monitor zur Auswahl für die Einblendung (Id = Gerätename wie <c>\\.\DISPLAY2</c>).</summary>
public sealed record ToastMonitor(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// Clippys Seite der Clip-Einblendung: Einstellungsdatei, Mini-Programm (<c>ClippyMini.exe</c>) starten, beenden, testen.
/// Die Einblendung selbst zeigt immer das Mini-Programm, Clippy muss dafür nicht laufen.
/// </summary>
public static class ToastMini
{
    private const string ExeName = "ClippyMini.exe";
    private const uint WmClose = 0x10, WmCopyData = 0x4A;

    public static string ExePath => Path.Combine(App.AppDirectory, ExeName);

    /// <summary>Fehlt nur in selbst gebauten Versionen.</summary>
    public static bool IsAvailable => File.Exists(ExePath);

    public static bool IsRunning => FindWindowW(ToastSignal.WindowClass, null) != IntPtr.Zero;

    public static ToastConfig Load() => ToastConfig.Load(ToastConfig.DefaultPath);

    /// <summary>Speichern, dazu die Farben von Clippy und der Ort von FFmpeg (beides kennt das Mini-Programm nicht).</summary>
    public static void Save(ToastConfig config)
    {
        try
        {
            FillFromClippy(config);
            config.Save(ToastConfig.DefaultPath);
            var recording = new OwnRecordingMemory(config.Recording, config.ClipSound, config.ClipSoundVolume);
            if (App.Settings.OwnRecording != recording && (config.Recording || App.Settings.OwnRecording is not null))
            {
                App.Settings.OwnRecording = recording;
                App.SaveSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Einblendung speichern", ex);
        }
    }

    public static void FillFromClippy(ToastConfig config)
    {
        (config.Accent, config.Accent2) = AccentColors.ToastColors(AccentColors.Stops(App.Settings, App.WindowsAccent()));
        config.Ffmpeg = App.LocateFfmpeg()?.Ffmpeg ?? "";
        config.Language = App.Settings.Language ?? "";
    }

    private static System.Windows.Threading.DispatcherTimer? _accentTimer;

    /// <summary>
    /// Akzentfarbe hat gewechselt: bei „passend zu Clippy“ mitgeben. Kurz warten, weil sie sich beim Ziehen im Farbkreis
    /// dauernd ändert.
    /// </summary>
    public static void AccentChanged()
    {
        if (_accentTimer is null)
        {
            _accentTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _accentTimer.Tick += (_, _) =>
            {
                _accentTimer.Stop();
                PassAccentOn();
            };
        }

        _accentTimer.Stop();
        _accentTimer.Start();
    }

    private static void PassAccentOn()
    {
        var config = Load();
        if (!config.Enabled || config.Color != ToastConfig.AutoColor)
        {
            return;
        }

        var before = (config.Accent, config.Accent2);
        FillFromClippy(config);
        if (before != (config.Accent, config.Accent2))
        {
            Save(config);
        }
    }

    /// <summary>Beim Start von Clippy: Ist eine der Einblendungen an, muss das Mini-Programm laufen (z.B. nach einem Update).</summary>
    public static void OnStartup()
    {
        try
        {
            var config = Load();
            if (!config.KnowsRecording && App.Settings.OwnRecording is { On: true } before)
            {
                Log.Info("Aufnahme: nach einer älteren Version wieder eingeschaltet");
                (config.Recording, config.Autostart, config.ClipSound, config.ClipSoundVolume) = (true, true, before.ClipSound, before.ClipSoundVolume);
            }

            if (!config.Active || !IsAvailable)
            {
                return;
            }

            Save(config);
            ToastAutostart.Set(config.Autostart, ExePath);
            Start();
        }
        catch (Exception ex)
        {
            Log.Error("Einblendung starten", ex);
        }
    }

    /// <summary>Ein- oder ausschalten: speichert, trägt den Autostart ein oder aus, startet oder beendet das Mini-Programm.</summary>
    public static void Apply(ToastConfig config)
    {
        Save(config);
        if (!IsAvailable)
        {
            return;
        }

        if (!ToastAutostart.Set(config.Active && config.Autostart, ExePath))
        {
            Log.Info("Einblendung: Autostart konnte nicht geändert werden");
        }

        if (config.Active)
        {
            if (IsRunning)
            {
                // Die Aufnahme ein- oder ausschalten macht das Mini-Programm selbst, sobald es die neue Datei gelesen hat
                Send(new ToastSignal(ToastSignal.Config));
            }
            else
            {
                Start();
            }
        }
        else
        {
            Stop();
        }
    }

    public static void Start(string arguments = "")
    {
        if (!IsAvailable || IsRunning)
        {
            return;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(ExePath, arguments) { UseShellExecute = false, WorkingDirectory = App.AppDirectory });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Log.Error("ClippyMini.exe starten", ex);
        }
    }

    /// <summary>Beenden (vor einem Update machen das Update-Skript und der Installer mit <c>--beenden</c>).</summary>
    public static void Stop()
    {
        var window = FindWindowW(ToastSignal.WindowClass, null);
        if (window != IntPtr.Zero)
        {
            PostMessageW(window, WmClose, IntPtr.Zero, IntPtr.Zero);
        }
    }

    /// <summary>Einblendung einmal auf dem Bildschirm zeigen, auch wenn sie noch ausgeschaltet ist.</summary>
    public static Task<bool> TestAsync(string game, string clipPath) => TestAsync(new ToastSignal(ToastSignal.Test, game, "", clipPath));

    /// <summary>Mikro-Warnung im Schnelldurchlauf: Warnung, Symbol, „geht wieder“.</summary>
    public static Task<bool> TestMicAsync() => TestAsync(new ToastSignal(ToastSignal.MicTest));

    /// <summary>„Recording: Spiel“ einmal zeigen.</summary>
    public static Task<bool> TestStartAsync(string game) => TestAsync(new ToastSignal(ToastSignal.StartTest, game));

    private static async Task<bool> TestAsync(ToastSignal signal)
    {
        Start("--einmal");
        for (var i = 0; i < 40 && !IsRunning; i++)
        {
            await Task.Delay(75);
        }

        return Send(signal);
    }

    /// <summary>
    /// Einzelne Werte ändern, ohne den Rest anzufassen (Einblendung und Aufnahme teilen sich die Datei), und gleich anwenden.
    /// </summary>
    public static ToastConfig Change(Action<ToastConfig> change)
    {
        var config = ToastConfig.Update(ToastConfig.DefaultPath, change);
        Apply(config);
        return config;
    }

    private static bool Send(ToastSignal signal)
    {
        var window = FindWindowW(ToastSignal.WindowClass, null);
        if (window == IntPtr.Zero)
        {
            return false;
        }

        var bytes = signal.ToBytes();
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var data = new CopyData { Id = ToastSignal.CopyDataId, Bytes = bytes.Length, Data = pin.AddrOfPinnedObject() };
            return SendMessageTimeoutW(window, WmCopyData, IntPtr.Zero, ref data, 2, 1000, out _) != IntPtr.Zero;
        }
        finally
        {
            pin.Free();
        }
    }

    /// <summary>Auswahl „Auf welchem Monitor?“.</summary>
    public static IReadOnlyList<ToastMonitor> Monitors()
    {
        var screens = new List<(string Device, bool Primary, int Width, int Height)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (handle, _, _, _) =>
        {
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
            if (GetMonitorInfoW(handle, ref info))
            {
                screens.Add((info.Device, (info.Flags & 1) != 0, info.Right - info.Left, info.Bottom - info.Top));
            }

            return true;
        }, IntPtr.Zero);

        var list = new List<ToastMonitor> { new(ToastConfig.MonitorGame, Tr("Da, wo das Spiel läuft", "Where the game is running")), new(ToastConfig.MonitorPrimary, Tr("Immer Hauptmonitor",
            "Always main monitor")) };
        if (screens.Count > 1)
        {
            foreach (var s in screens.Where(s => !s.Primary))
            {
                // Nummer wie in den Windows-Einstellungen (\\.\DISPLAY2 → 2)
                var number = new string(s.Device.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray());
                list.Add(new ToastMonitor(s.Device, Tr($"Immer Monitor {number} ({s.Width}×{s.Height})",
                    $"Always monitor {number} ({s.Width}×{s.Height})")));
            }

            list.Add(new ToastMonitor(ToastConfig.MonitorAll, Tr("Auf allen Monitoren", "On all monitors")));
        }

        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyData
    {
        public nint Id;
        public int Bytes;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? className, string? title);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr w, ref CopyData l, uint flags, uint ms, out IntPtr result);
}
