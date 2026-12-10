using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using ClipManager.Core;
using ClipManager.Core.Obs;
using NAudio.CoreAudioApi;

namespace ClipManager.ObsSetup;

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

    public string VersionText => Version.Major > 0 ? $"{Version.Major}.{Version.Minor}.{Version.Build}" : "unbekannte Version";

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

    /// <summary>Startargumente: Replaypuffer gleich an, auf Wunsch nur im Tray.</summary>
    public static string Arguments(bool tray) => tray ? "--startreplaybuffer --minimize-to-tray" : "--startreplaybuffer";

    /// <summary>OBS starten. Der Arbeitsordner muss der exe-Ordner sein, sonst findet OBS seine Dateien nicht.</summary>
    public void Start(bool tray)
    {
        Process.Start(new ProcessStartInfo(Executable, Arguments(tray))
        {
            WorkingDirectory = Path.GetDirectoryName(Executable)!,
            UseShellExecute = true,
        })?.Dispose();
    }

    // ---------- Autostart mit Windows (Verknüpfung im Autostart-Ordner, mit richtigem Arbeitsordner) ----------

    public static string AutostartShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "OBS Studio (Clippy).lnk");

    public static bool IsAutostartEnabled => File.Exists(AutostartShortcut);

    public void SetAutostart(bool on, bool tray)
    {
        if (!on)
        {
            if (File.Exists(AutostartShortcut))
            {
                File.Delete(AutostartShortcut);
            }

            return;
        }

        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows-Verknüpfungen gehen hier nicht.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic link = shell.CreateShortcut(AutostartShortcut);
            link.TargetPath = Executable;
            link.Arguments = Arguments(tray);
            link.WorkingDirectory = Path.GetDirectoryName(Executable)!;
            link.Description = "OBS Studio mit Replaypuffer (eingerichtet von Clippy)";
            link.IconLocation = Executable + ",0";
            link.WindowStyle = tray ? 7 : 1; // 7 = minimiert
            link.Save();
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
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

    /// <summary>Mikrofone (aktive Aufnahmegeräte) für die Auswahl; vorne „kein Mikro“ und „Standard“.</summary>
    public static IReadOnlyList<MicrophoneChoice> Microphones()
    {
        var list = new List<MicrophoneChoice>
        {
            new(null, "Kein Mikrofon"),
            new("default", "Windows-Standard-Mikrofon"),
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
