using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClippyRekorder.Native;
using Microsoft.Win32;

namespace ClippyRekorder;

/// <summary>Ein erkanntes Spiel mit dem Fenster, das OBS aufnehmen soll.</summary>
/// <param name="Certain">Aus einer Spiele-Bibliothek oder bekannt. Sonst nur ein unbekanntes Programm im Vollbild.</param>
/// <param name="Process">Nummer des Prozesses: Dasselbe Spiel neu gestartet hat eine andere.</param>
internal sealed record Game(string Path, string Name, bool Certain, string Title, string WindowClass, uint Process)
{
    public string Exe => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// Erkennt, ob vorne gerade ein Spiel ist und wie es heißt: über Steam, Epic, GOG, die üblichen Spiele-Ordner oder eine kleine Liste.
/// Fragt Windows nur nach dem Dateipfad des Programms, das Spiel selbst wird dafür nicht angefasst. Nach der Vorlage von eyt (GPL-2.0).
/// </summary>
internal static partial class GameFinder
{
    /// <summary>Kleiner ist es ein Startfenster oder eine Fehlermeldung, kein Spiel.</summary>
    private const int SmallestWidth = 640, SmallestHeight = 360;

    /// <summary>
    /// Spiele ohne eigenen Ordner-Hinweis oder mit unschönem Namen (exe ohne Endung). Dieselben Namen wie bisher beim OBS-Skript,
    /// sonst stünde ein Spiel in der Bibliothek plötzlich zweimal.
    /// </summary>
    private static readonly Dictionary<string, string> KnownGames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["VALORANT-Win64-Shipping"] = "Valorant",
        ["cs2"] = "Counter-Strike 2",
        ["csgo"] = "CS GO",
        ["FortniteClient-Win64-Shipping"] = "Fortnite",
        ["Minecraft.Windows"] = "Minecraft",
        ["r5apex"] = "Apex Legends",
        ["r5apex_dx12"] = "Apex Legends",
        ["League of Legends"] = "League of Legends",
        ["Overwatch"] = "Overwatch",
        ["RocketLeague"] = "Rocket League",
        ["GTA5"] = "GTA V",
        ["GTA5_Enhanced"] = "GTA V",
        ["RainbowSix"] = "Rainbow Six Siege",
        ["RainbowSix_Vulkan"] = "Rainbow Six Siege",
        ["RainbowSix_DX12"] = "Rainbow Six Siege",
        ["cod"] = "Call of Duty",
        ["dota2"] = "Dota 2",
        ["eldenring"] = "Elden Ring",
        ["RobloxPlayerBeta"] = "Roblox",
        ["destiny2"] = "Destiny 2",
        ["TslGame"] = "PUBG",
        ["Marvel-Win64-Shipping"] = "Marvel Rivals",
        ["project8"] = "Deadlock",
        ["deadlock"] = "Deadlock",
        ["REPO"] = "R.E.P.O",
        ["Lethal Company"] = "Lethal Company",
        ["Discovery"] = "The Finals",
        ["TheFinals"] = "The Finals",
        ["EscapeFromTarkov"] = "Escape from Tarkov",
        ["RustClient"] = "Rust",
        ["helldivers2"] = "Helldivers 2",
        ["Cyberpunk2077"] = "Cyberpunk 2077",
        ["RDR2"] = "Red Dead Redemption 2",
        ["DeadByDaylight-Win64-Shipping"] = "Dead by Daylight",
        ["Phasmophobia"] = "Phasmophobia",
        ["Warframe.x64"] = "Warframe",
        ["PathOfExile_x64"] = "Path of Exile",
        ["PathOfExile_x64Steam"] = "Path of Exile",
        ["FallGuys_client_game"] = "Fall Guys",
        ["Wow"] = "World of Warcraft",
        ["Hearthstone"] = "Hearthstone",
        ["Diablo IV"] = "Diablo IV",
        ["GenshinImpact"] = "Genshin Impact",
        ["osu!"] = "osu!",
    };

    /// <summary>Können im Vollbild laufen oder liegen in Spiele-Ordnern, sind aber keine Spiele (exe ohne Endung).</summary>
    private static readonly HashSet<string> NoGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "vlc", "mpv", "mpc-hc64", "mpc-be64", "PotPlayerMini64", "wmplayer", "Microsoft.Media.Player", "Video.UI", "Plex", "Photos", "PhotosApp",
        "Discord", "DiscordPTB", "DiscordCanary", "Spotify", "Teams", "ms-teams", "Zoom", "WhatsApp", "Telegram", "Slack",
        "obs64", "ClippyRekorder", "ClippyMini", "ClipManager", "Medal", "Streamlabs OBS", "NVIDIA App", "NVIDIA Overlay",
        "POWERPNT", "WINWORD", "EXCEL", "Code", "devenv", "rider64", "UnrealEditor", "Unity", "blender", "Photoshop", "Resolve", "Adobe Premiere Pro",
        "steam", "steamwebhelper", "EADesktop", "Battle.net", "GalaxyClient", "upc", "UbisoftConnect", "Playnite.FullscreenApp", "Playnite.DesktopApp",
        "Riot Client", "RiotClientUx", "RiotClientServices", "LeagueClient", "LeagueClientUx", "SocialClubHelper",
        "wallpaper32", "wallpaper64", "vrmonitor", "vrserver", "Soundpad", "ApplicationFrameHost",
        // Bildschirmfotos: Beim Ausschneiden liegt ihr Fenster über dem ganzen Bildschirm
        "SnippingTool", "ScreenClippingHost", "ScreenSketch", "ShareX", "Greenshot", "Lightshot", "Flameshot",
    };

    /// <summary>Zählen nie als Spiel, auch wenn sie sich nicht bei Windows angemeldet haben (z. B. ohne Installation benutzt).</summary>
    private static readonly string[] Browsers =
    [
        "chrome", "firefox", "zen", "brave", "opera", "msedge", "vivaldi", "librewolf", "waterfox", "floorp", "arc", "chromium", "thorium",
    ];

    private static readonly string[] HelperWords =
        ["launcher", "crashhandler", "crashreport", "crashpad", "crashsender", "installer", "uninstall", "anticheat", "anti-cheat", "start_protected_game", "redist", "updater"];

    /// <summary>In diesen Ordnern liegt pro Spiel ein Unterordner mit seinem Namen.</summary>
    private static readonly string[] GameFolders =
    [
        @"\Riot Games\", @"\XboxGames\", @"\Epic Games\", @"\EA Games\", @"\Origin Games\", @"\GOG Galaxy\Games\", @"\GOG Games\",
        @"\Ubisoft Game Launcher\games\", @"\Rockstar Games\",
    ];

    // Der Name eines Spiels ändert sich nicht. So wird jede Bibliothek pro Spiel nur einmal durchsucht
    private static readonly Dictionary<string, string?> LibraryNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Das Spiel im vordersten Fenster, null = dort ist keins.</summary>
    /// <param name="excluded">exe-Namen, die der Nutzer ausgeschlossen hat.</param>
    /// <param name="included">exe-Namen, die für ihn immer ein Spiel sind, auch im Fenster.</param>
    public static Game? InForeground(IReadOnlyCollection<string> excluded, IReadOnlyCollection<string> included)
    {
        if (!OperatingSystem.IsWindows())
        {
            return ForTesting();
        }

        var window = Win32.GetForegroundWindow();
        if (window == 0 || !Win32.GetWindowRect(window, out var area))
        {
            return null;
        }

        _ = Win32.GetWindowThreadProcessId(window, out var process);
        if (process == Environment.ProcessId || PathOf(process) is not { } path)
        {
            return null;
        }

        var chosen = included.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);
        if (!chosen && IsNoGame(path, excluded))
        {
            return null;
        }

        var title = TitleOf(window);
        var name = CertainName(path, title);
        var certain = name is not null || chosen;
        var fullscreen = IsFullscreen(window, area);
        if (!fullscreen && (!certain || area.Width < SmallestWidth || area.Height < SmallestHeight))
        {
            return null;
        }

        return new Game(path, name ?? GuessName(path, title), certain, title, ClassOf(window), process);
    }

    /// <summary>
    /// Das Fenster des Spiels, wenn man es gerade wirklich sieht: Es ist vorne, oder nichts liegt darüber (man klickt auf dem zweiten
    /// Monitor etwas an). Sonst 0.
    /// </summary>
    /// <param name="last">Das Ergebnis vom letzten Mal.</param>
    public static nint VisibleWindow(Game game, nint last)
    {
        var front = Win32.GetForegroundWindow();
        if (front != 0 && Belongs(front, game))
        {
            return front;
        }

        if (last == 0 || !Win32.GetWindowRect(last, out var area) || area.Width <= 0 || area.Height <= 0)
        {
            return 0;
        }

        // Mitte und vier Stellen drumherum. Minimierte Fenster liegen weit außerhalb, dort findet Windows nichts
        foreach (var (x, y) in new[] { (2, 2), (1, 1), (3, 1), (1, 3), (3, 3) })
        {
            var hit = Win32.WindowFromPoint((uint)(area.Left + area.Width * x / 4) | (long)(area.Top + area.Height * y / 4) << 32);
            if (hit == 0 || !Belongs(hit, game))
            {
                return 0;
            }
        }

        return last;
    }

    private static bool Belongs(nint window, Game game)
    {
        _ = Win32.GetWindowThreadProcessId(window, out var process);
        return process == game.Process || string.Equals(PathOf(process), game.Path, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Unter Linux (nur Tests) steht das „Spiel“ in einer Datei: exe, Name, Fenstertitel, Fensterklasse.</summary>
    private static Game? ForTesting()
    {
        var file = Path.Combine(Files.LogFolder, "testspiel.txt");
        return File.Exists(file) && File.ReadAllLines(file) is [var path, var name, var title, var windowClass, ..]
            ? new Game(path, name, true, title, windowClass, 1) : null;
    }

    /// <summary>Läuft das Programm noch? Der Vergleich läuft über den Namen, Spiele starten sich manchmal selbst neu.</summary>
    public static bool IsRunning(Game game)
    {
        if (!OperatingSystem.IsWindows())
        {
            return ForTesting() is not null;
        }

        // Erst der bekannte Prozess: Alle Programme durchzusehen kostet jedes Mal ein paar Millisekunden
        var handle = Win32.OpenProcess(0x100000, false, game.Process);
        if (handle != 0)
        {
            var over = Win32.WaitForSingleObject(handle, 0) == 0;
            Win32.CloseHandle(handle);
            if (!over)
            {
                return true;
            }
        }

        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(game.Path));
        foreach (var process in processes)
        {
            process.Dispose();
        }

        return processes.Length > 0;
    }

    /// <summary>Alle, die unter Windows als Standardbrowser wählbar sind.</summary>
    [SupportedOSPlatform("windows")]
    private static readonly Lazy<List<string>> InstalledBrowsers = new(FindBrowsers);

    [SupportedOSPlatform("windows")]
    private static List<string> FindBrowsers()
    {
        var found = new List<string>();
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            Try(() =>
            {
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var clients = root.OpenSubKey(@"SOFTWARE\Clients\StartMenuInternet");
                foreach (var name in clients?.GetSubKeyNames() ?? [])
                {
                    using var command = clients!.OpenSubKey($@"{name}\shell\open\command");
                    if (command?.GetValue(null) is string line && line.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) is >= 0 and var end)
                    {
                        found.Add(Path.GetFileName(line[..(end + 4)].TrimStart('"')));
                    }
                }

                return null;
            });
        }

        return found;
    }

    [SupportedOSPlatform("windows")]
    private static bool IsNoGame(string path, IReadOnlyCollection<string> excluded)
    {
        var exe = Path.GetFileName(path);
        var name = Path.GetFileNameWithoutExtension(path);
        return excluded.Contains(exe, StringComparer.OrdinalIgnoreCase)
            || Browsers.Contains(name, StringComparer.OrdinalIgnoreCase)
            || InstalledBrowsers.Value.Contains(exe, StringComparer.OrdinalIgnoreCase)
            || NoGames.Contains(name)
            || HelperWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase))
            || name.StartsWith("setup", StringComparison.OrdinalIgnoreCase) || name.EndsWith("setup", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + '\\', StringComparison.OrdinalIgnoreCase);
    }

    [SupportedOSPlatform("windows")]
    private static string? CertainName(string path, string title)
    {
        var exe = Path.GetFileNameWithoutExtension(path);
        if (KnownGames.TryGetValue(exe, out var known))
        {
            return known;
        }

        // Minecraft Java läuft als „javaw.exe“ wie jedes andere Java-Programm
        if (exe.Equals("javaw", StringComparison.OrdinalIgnoreCase) && title.StartsWith("Minecraft", StringComparison.Ordinal))
        {
            return "Minecraft";
        }

        if (!LibraryNames.TryGetValue(path, out var name))
        {
            name = GameName.Clean(FromSteam(path) ?? FromEpic(path) ?? FromGog(path) ?? FolderAfter(path, GameFolders)?.Name);
            LibraryNames[path] = name;
        }

        return name;
    }

    /// <summary>Steam schreibt zu jedem Spiel eine Datei mit Ordner und richtigem Namen.</summary>
    private static string? FromSteam(string path)
    {
        if (FolderAfter(path, [@"\steamapps\common\"]) is not var (common, folder))
        {
            return null;
        }

        return Try(() =>
        {
            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(common)!, "appmanifest_*.acf"))
            {
                var text = File.ReadAllText(file);
                if (string.Equals(SteamValue(text, "installdir"), folder, StringComparison.OrdinalIgnoreCase))
                {
                    return SteamValue(text, "name");
                }
            }

            return null;
        }) ?? folder;
    }

    private static string? SteamValue(string text, string key)
    {
        var match = Regex.Match(text, $"\"{key}\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase);
        return match.Success ? Regex.Unescape(match.Groups[1].Value) : null;
    }

    private static string? FromEpic(string path) => Try(() =>
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(folder))
        {
            return null;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*.item"))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            if (json.RootElement.TryGetProperty("InstallLocation", out var place) && IsInside(path, place.GetString())
                && json.RootElement.TryGetProperty("DisplayName", out var name))
            {
                return name.GetString();
            }
        }

        return null;
    });

    [SupportedOSPlatform("windows")]
    private static string? FromGog(string path) => Try(() =>
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var games = root.OpenSubKey(@"SOFTWARE\GOG.com\Games");
        foreach (var id in games?.GetSubKeyNames() ?? [])
        {
            using var game = games!.OpenSubKey(id);
            if (IsInside(path, game?.GetValue("path") as string))
            {
                return game!.GetValue("gameName") as string;
            }
        }

        return null;
    });

    /// <summary>Eine kaputte oder gesperrte Bibliothek soll die Aufnahme nicht stören, dann hilft eben der nächste Weg.</summary>
    private static string? Try(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or JsonException or ArgumentException or InvalidOperationException)
        {
            Log.Write($"Spiele-Bibliothek nicht gelesen: {ex.Message}");
            return null;
        }
    }

    private static bool IsInside(string path, string? folder) => !string.IsNullOrWhiteSpace(folder)
        && path.StartsWith(folder.Replace('/', '\\').TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    /// <summary>„D:\Steam\steamapps\common\Rust\Rust.exe“ wird zu („D:\Steam\steamapps\common“, „Rust“).</summary>
    private static (string Parent, string Name)? FolderAfter(string path, string[] markers)
    {
        foreach (var marker in markers)
        {
            var start = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            var name = start + marker.Length;
            var end = start < 0 ? -1 : path.IndexOf('\\', name);
            if (end > 0)
            {
                return (path[..(name - 1)], path[name..end]);
            }
        }

        return null;
    }

    /// <summary>Unbekanntes Programm: Name aus den Datei-Eigenschaften, sonst Fenstertitel, sonst exe.</summary>
    private static string GuessName(string path, string title) =>
        GameName.Guess(Try(() => FileVersionInfo.GetVersionInfo(path).ProductName), title, Path.GetFileNameWithoutExtension(path));

    private static unsafe bool IsFullscreen(nint window, Win32.Rect area)
    {
        const long maximized = 0x01000000, border = 0x00800000;
        var style = Win32.GetWindowLongPtr(window, -16);
        if ((style & maximized) != 0 && (style & border) != 0)
        {
            return false; // Normales, groß gezogenes Fenster
        }

        var monitor = new Win32.MonitorInfo { Size = sizeof(Win32.MonitorInfo) };
        return Win32.GetMonitorInfo(Win32.MonitorFromWindow(window, 2), ref monitor)
            && Math.Abs(area.Left - monitor.Area.Left) <= 2 && Math.Abs(area.Top - monitor.Area.Top) <= 2
            && Math.Abs(area.Right - monitor.Area.Right) <= 2 && Math.Abs(area.Bottom - monitor.Area.Bottom) <= 2;
    }

    private static unsafe string? PathOf(uint process)
    {
        var handle = Win32.OpenProcess(0x1000, false, process); // Nur Grunddaten lesen
        if (handle == 0)
        {
            return null;
        }

        var text = stackalloc char[1024];
        var length = 1024;
        var ok = Win32.QueryFullProcessImageName(handle, 0, text, ref length);
        Win32.CloseHandle(handle);
        return ok ? new string(text, 0, length) : null;
    }

    private static unsafe string TitleOf(nint window)
    {
        var text = stackalloc char[512];
        return new string(text, 0, Win32.GetWindowText(window, text, 512));
    }

    private static unsafe string ClassOf(nint window)
    {
        var text = stackalloc char[512];
        return new string(text, 0, Win32.GetClassName(window, text, 512));
    }
}
