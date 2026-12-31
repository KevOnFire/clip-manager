using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using ClipManager.Core;
using ClipManager.Core.Obs;
using NAudio.CoreAudioApi;

namespace ClipManager.ObsSetup;

/// <summary>Ein Monitor zur Auswahl (Id = Geräte-ID wie OBS sie für die Bildschirmaufnahme speichert).</summary>
/// <param name="Number">Nummer wie in Windows.</param>
/// <param name="Left">Linker Rand auf dem Desktop, für die Reihenfolge von links nach rechts.</param>
internal sealed record MonitorChoice(string Id, string Name, int Width, int Height, bool Primary, string Number, int Left)
{
    public override string ToString() => Name;
}

/// <summary>Ein Mikrofon zur Auswahl (Id = WASAPI-Geräte-ID wie OBS sie speichert).</summary>
internal sealed record MicrophoneChoice(string? Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Findet OBS auf dem Rechner, startet/schließt es und kümmert sich um den Autostart mit Windows.</summary>
internal sealed class ObsInstall
{
    public const string DownloadUrl = "https://obsproject.com/de/download";

    private ObsInstall(string exe, Version version)
    {
        Executable = exe;
        Version = version;
    }

    /// <summary>Pfad zu obs64.exe.</summary>
    public string Executable { get; }

    public Version Version { get; }

    public int MajorVersion => Version.Major > 0 ? Version.Major : 31;

    public string VersionText => Version.Major > 0 ? $"{Version.Major}.{Version.Minor}.{Version.Build}" : Tr("unbekannte Version", "unknown version");

    /// <summary>OBS suchen: Eintrag des Installers in der Registry, sonst die üblichen Ordner (auch Steam).</summary>
    public static ObsInstall? Find()
    {
        var folders = new List<string>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = hklm.OpenSubKey(@"SOFTWARE\OBS Studio");
                if (key?.GetValue(null) is string dir && dir.Length > 0)
                {
                    folders.Add(dir);
                }
            }
            catch (Exception ex)
            {
                Log.Error("OBS in der Registry suchen", ex);
            }
        }

        folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "obs-studio"));
        folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steamapps", "common", "OBS Studio"));

        foreach (var folder in folders)
        {
            var exe = Path.Combine(folder, "bin", "64bit", "obs64.exe");
            if (File.Exists(exe))
            {
                return new ObsInstall(exe, ReadVersion(exe));
            }
        }

        return null;
    }

    private static Version ReadVersion(string exe)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exe);
            return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        }
        catch
        {
            return new Version(0, 0, 0);
        }
    }

    public static bool IsRunning()
    {
        var processes = Process.GetProcessesByName("obs64");
        foreach (var p in processes)
        {
            p.Dispose();
        }

        return processes.Length > 0;
    }

    /// <summary>Bittet OBS, sich zu schließen (wie das X oben rechts; OBS fragt evtl. selbst nach).</summary>
    public static void RequestClose()
    {
        foreach (var p in Process.GetProcessesByName("obs64"))
        {
            try
            {
                p.CloseMainWindow();
            }
            catch (Exception ex)
            {
                Log.Error("OBS schließen", ex);
            }
            finally
            {
                p.Dispose();
            }
        }
    }

    public string WorkingDirectory => Path.GetDirectoryName(Executable)!;

    /// <summary>
    /// OBS starten. Mit Admin-Option über die Windows-Aufgabe (dann ohne Nachfrage), sonst direkt.
    /// Der Arbeitsordner muss der exe-Ordner sein, sonst findet OBS seine Dateien nicht.
    /// </summary>
    public void Start(ObsSetupOptions options)
    {
        if (options.RunAsAdmin && TaskExists() && RunHidden("schtasks", $"/Run /TN \"{ObsTask.Name}\"") == 0)
        {
            return;
        }

        Process.Start(new ProcessStartInfo(Executable, ObsSetupPlan.StartArguments(options.StartReplayBuffer, options.StartInTray))
        {
            WorkingDirectory = WorkingDirectory,
            UseShellExecute = true,
        })?.Dispose();
    }

    /// <summary>
    /// Start-Optionen anwenden: Tray (OBS-Einstellung), Replaypuffer automatisch (Skript-Einstellung),
    /// Autostart mit Windows und Admin-Rechte. Admin geht über eine Windows-Aufgabe; Anlegen/Entfernen fragt einmal nach Admin-Rechten.
    /// OBS muss zu sein. Gibt einen Hinweis zurück, wenn etwas nicht ging (null = alles gut).
    /// </summary>
    public string? ApplyStartOptions(ObsSetupOptions options)
    {
        var root = ObsConfigWriter.DefaultConfigRoot;
        ObsConfigWriter.SetTray(root, MajorVersion, options.StartInTray);
        ObsConfigWriter.SetScriptSetting(root, "clip-ton.lua", "auto_replay", options.StartReplayBuffer, options.SceneCollectionFile, ObsScripts.DefaultTarget);
        return ApplyAutostart(options);
    }

    /// <summary>Nur Autostart und Admin-Rechte, ohne die Dateien von OBS anzufassen. Geht deshalb auch, während OBS läuft.</summary>
    public string? ApplyAutostart(ObsSetupOptions options)
    {
        var args = ObsSetupPlan.StartArguments(options.StartReplayBuffer, options.StartInTray);
        if (options.RunAsAdmin)
        {
            SetAutostart(false, options);
            var xml = ObsTask.Xml(Executable, args, WorkingDirectory, $"{Environment.UserDomainName}\\{Environment.UserName}", options.AutostartWithWindows);
            var file = Path.Combine(Path.GetTempPath(), "clippy-obs-aufgabe.xml");
            File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
            try
            {
                var code = RunElevated("schtasks", $"/Create /TN \"{ObsTask.Name}\" /XML \"{file}\" /F");
                if (code == 0)
                {
                    return null;
                }

                if (TaskExists())
                {
                    return Tr("Die Admin-Aufgabe konnte nicht geändert werden (Nachfrage abgelehnt?). OBS startet weiter wie bisher mit Admin-Rechten.",
                        "The admin task couldn't be changed (prompt declined?). OBS keeps starting with admin rights as before.");
                }

                SetAutostart(options.AutostartWithWindows, options);
                return Tr("Die Admin-Aufgabe konnte nicht angelegt werden (Nachfrage abgelehnt?). OBS startet ohne Admin-Rechte.",
                    "The admin task couldn't be created (prompt declined?). OBS starts without admin rights.");
            }
            finally
            {
                try { File.Delete(file); } catch { /* egal */ }
            }
        }

        if (TaskExists() && RunElevated("schtasks", $"/Delete /TN \"{ObsTask.Name}\" /F") != 0)
        {
            // Die Aufgabe bleibt und startet OBS weiter. Kein zweiter Autostart daneben, sonst startet OBS doppelt.
            return Tr("Die Admin-Aufgabe konnte nicht entfernt werden (Nachfrage abgelehnt?). OBS startet weiter mit Admin-Rechten.",
                "The admin task couldn't be removed (prompt declined?). OBS keeps starting with admin rights.");
        }

        SetAutostart(options.AutostartWithWindows, options);
        return null;
    }

    /// <summary>
    /// Was nach einem Problem in <see cref="ApplyStartOptions"/> wirklich gilt: Admin nur, wenn es die Aufgabe gibt.
    /// Gibt es sie noch von vorher, startet OBS auch weiter so mit Windows wie vorher.
    /// </summary>
    public static ObsSetupOptions Effective(ObsSetupOptions wanted, ObsSetupOptions? before)
    {
        var admin = TaskExists();
        return wanted with
        {
            RunAsAdmin = admin,
            AutostartWithWindows = admin && before is { RunAsAdmin: true } ? before.AutostartWithWindows : wanted.AutostartWithWindows,
        };
    }

    public static bool TaskExists() => RunHidden("schtasks", $"/Query /TN \"{ObsTask.Name}\"") == 0;

    private static int RunHidden(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p is null)
            {
                return -1;
            }

            p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            return p.HasExited ? p.ExitCode : -1;
        }
        catch (Exception ex)
        {
            Log.Error($"{exe} {args}", ex);
            return -1;
        }
    }

    /// <summary>Mit Admin-Rechten ausführen (Windows fragt nach). -1 = abgelehnt oder Fehler.</summary>
    private static int RunElevated(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (p is null)
            {
                return -1;
            }

            p.WaitForExit(30000);
            return p.HasExited ? p.ExitCode : -1;
        }
        catch (Exception ex)
        {
            Log.Error($"Als Admin: {exe} {args}", ex);
            return -1;
        }
    }

    // ---------- Autostart mit Windows (Verknüpfung im Autostart-Ordner, mit richtigem Arbeitsordner) ----------

    public static string AutostartShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "OBS Studio (Clippy).lnk");

    public static bool IsAutostartEnabled => File.Exists(AutostartShortcut);

    public void SetAutostart(bool on, ObsSetupOptions options)
    {
        if (!on)
        {
            if (File.Exists(AutostartShortcut))
            {
                File.Delete(AutostartShortcut);
            }

            return;
        }

        ShellFiles.CreateShortcut(
            AutostartShortcut,
            Executable,
            Tr("OBS Studio mit Replaypuffer (eingerichtet von Clippy)", "OBS Studio with replay buffer (set up by Clippy)"),
            ObsSetupPlan.StartArguments(options.StartReplayBuffer, options.StartInTray),
            WorkingDirectory,
            options.StartInTray ? 7 : 1);
    }

    // ---------- Was ist noch installiert ----------

    public static bool HasDiscord()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[] { "Discord", "DiscordPTB", "DiscordCanary" }.Any(d => Directory.Exists(Path.Combine(local, d)));
    }

    public static bool HasSpotify()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return File.Exists(Path.Combine(roaming, "Spotify", "Spotify.exe"))
            || File.Exists(Path.Combine(local, "Microsoft", "WindowsApps", "Spotify.exe"));
    }

    /// <summary>
    /// Installierte Browser aus der Windows-Liste „StartMenuInternet“ (dort trägt sich jeder Browser ein,
    /// der Standardbrowser werden kann), für Rechner und Nutzer. Ergebnis ohne doppelte exe.
    /// </summary>
    public static IReadOnlyList<ObsApp> InstalledBrowsers()
    {
        var result = new List<ObsApp>();
        var roots = new List<RegistryKey>();
        try
        {
            roots.Add(RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64));
            roots.Add(RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32));
            roots.Add(RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default));
            foreach (var root in roots)
            {
                using var list = root.OpenSubKey(@"SOFTWARE\Clients\StartMenuInternet");
                if (list is null)
                {
                    continue;
                }

                foreach (var name in list.GetSubKeyNames())
                {
                    using var command = list.OpenSubKey(name + @"\shell\open\command");
                    if (command?.GetValue(null) is not string line || line.Length == 0)
                    {
                        continue;
                    }

                    // „"C:\…\chrome.exe" --irgendwas“ → Pfad bis zur exe
                    var path = line.StartsWith('"') ? line[1..Math.Max(1, line.IndexOf('"', 1))] : line.Split(' ')[0];
                    var app = ObsSetupPlan.BrowserFor(path);
                    if (!app.Exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        || ObsSetupPlan.IsIgnoredBrowser(app)
                        || result.Any(r => string.Equals(r.Exe, app.Exe, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    result.Add(app);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Browser suchen", ex);
        }
        finally
        {
            foreach (var root in roots)
            {
                root.Dispose();
            }
        }

        return result;
    }

    // ---------- Monitore ----------

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct DevMode
    {
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields, PositionX, PositionY, DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)]
        public string FormName;
        public short LogPixels;
        public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public int IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice dd, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode dm);

    /// <summary>
    /// Alle Monitore mit echter Auflösung. Die ID ist dieselbe, die OBS bei der Bildschirmaufnahme speichert
    /// (EnumDisplayDevices mit EDD_GET_DEVICE_INTERFACE_NAME).
    /// </summary>
    public static IReadOnlyList<MonitorChoice> Monitors()
    {
        var list = new List<MonitorChoice>();
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (handle, _, _, _) =>
            {
                var info = new MonitorInfoEx { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfoEx>() };
                if (!GetMonitorInfo(handle, ref info))
                {
                    return true;
                }

                var mode = new DevMode { Size = (short)System.Runtime.InteropServices.Marshal.SizeOf<DevMode>() };
                int width = info.Monitor.Right - info.Monitor.Left, height = info.Monitor.Bottom - info.Monitor.Top;
                if (EnumDisplaySettings(info.Device, -1, ref mode) && mode.PelsWidth > 0)
                {
                    (width, height) = (mode.PelsWidth, mode.PelsHeight);
                }

                var device = new DisplayDevice { Size = System.Runtime.InteropServices.Marshal.SizeOf<DisplayDevice>() };
                var id = EnumDisplayDevices(info.Device, 0, ref device, 1) ? device.DeviceID : info.Device;
                var primary = (info.Flags & 1) != 0;
                // Nummer wie in Windows (\\.\DISPLAY2 → 2)
                var digits = new string(info.Device.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray());
                var number = digits.Length > 0 ? digits : (list.Count + 1).ToString();
                var name = $"Monitor {number}: {width}×{height}" + (primary ? Tr(" (Hauptmonitor)", " (main monitor)") : "");
                list.Add(new MonitorChoice(id, name, width, height, primary, number, info.Monitor.Left));
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Log.Error("Monitore auflisten", ex);
        }

        return list.OrderByDescending(m => m.Primary).ToList();
    }

    /// <summary>Mikrofone (aktive Aufnahmegeräte) für die Auswahl; vorne „kein Mikro“ und „Standard“.</summary>
    public static IReadOnlyList<MicrophoneChoice> Microphones()
    {
        var list = new List<MicrophoneChoice>
        {
            new(null, Tr("Kein Mikrofon", "No microphone")),
            new("default", Tr("Windows-Standard-Mikrofon", "Windows default microphone")),
        };

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (device)
                {
                    list.Add(new MicrophoneChoice(device.ID, device.FriendlyName));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Mikrofone auflisten", ex);
        }

        return list;
    }
}
