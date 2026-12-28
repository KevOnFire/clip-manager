namespace ClippyRekorder;

/// <summary>Behält im Blick, welches Spiel läuft und ob OBS sein Bild hat.</summary>
internal sealed class GameWatch
{
    /// <summary>So lange braucht OBS höchstens für das erste Bild. Danach stimmt etwas nicht.</summary>
    private const long PictureTimeout = 20000;

    /// <summary>So lange muss die Aufnahme am Spiel dranbleiben, bevor „Recording: …“ kommt (Startbilder und Wechsel beim Laden).</summary>
    private const long AnnounceAfter = 3000;

    private readonly HashSet<(string Path, uint Process)> _announced = [];
    private string? _candidate;
    private long _targetSince, _hookedSince, _lastSeen;
    private Game? _last;

    /// <summary>Das erkannte Spiel. Sein Bild kommt erst etwas später (<see cref="IsHooked"/>).</summary>
    public Game? Target { get; private set; }

    /// <summary>Das Spiel ist im Bild. Beim ganzen Bildschirm reicht, dass es läuft.</summary>
    public bool IsHooked { get; private set; }

    /// <summary>Das Spiel ist schon lange da, aber OBS bekommt sein Bild nicht (Anti-Cheat, Spiel läuft als Administrator).</summary>
    public bool IsWaitingLong => Target is not null && !IsHooked && Environment.TickCount64 - _targetSince > PictureTimeout;

    /// <summary>Wer nach dem Beenden noch schnell clippt, hat das Spiel trotzdem im Clip.</summary>
    public Game? InClip(int clipSeconds) => IsHooked ? Target : InBuffer(clipSeconds) ? _last : null;

    public bool InBuffer(int clipSeconds) => _last is not null && Environment.TickCount64 - _lastSeen < clipSeconds * 1000L;

    /// <summary>Etwa jede Sekunde.</summary>
    public void Look(Settings settings, Scene scene)
    {
        var now = Environment.TickCount64;
        if (Target is { } running && !GameFinder.IsRunning(running))
        {
            Log.Write($"Spiel beendet: {running.Name}");
            SetTarget(null, settings, scene);
        }

        // Gerade in Clippy als „kein Spiel“ eingetragen
        if (Target is { } current && !IsAllowed(current, settings))
        {
            Log.Write($"Zählt nicht mehr als Spiel: {current.Name}");
            SetTarget(null, settings, scene);
        }

        // Erst beim zweiten Mal zählt es, sonst reicht schon ein kurz aufblitzendes Fenster
        var found = GameFinder.InForeground(settings.NotGames, settings.AlwaysGames);
        if (found is not null && !IsAllowed(found, settings))
        {
            found = null;
        }

        var settled = found is not null && found.Path == _candidate;
        _candidate = found?.Path;

        // Ein unbekanntes Vollbild-Programm verdrängt kein richtiges Spiel, das gerade aufgenommen wird
        if (settled && (found!.Path != Target?.Path || found.Process != Target.Process) && (found.Certain || !IsHooked || Target is { Certain: false }))
        {
            Log.Write($"Spiel erkannt: {found.Name} ({found.Exe}){(found.Certain ? "" : ", nur wegen Vollbild")}");
            SetTarget(found, settings, scene);
        }

        var hooked = Target is not null && (scene.Game == 0 || !OperatingSystem.IsWindows() || scene.IsGameHooked || scene.HasGameWindow);
        if (hooked && !IsHooked)
        {
            _hookedSince = now;
            Log.Write($"Bild vom Spiel da: {Target!.Name}");
        }

        IsHooked = hooked;
        if (hooked)
        {
            (_last, _lastSeen) = (Target, now);
        }
    }

    /// <summary>
    /// Was nur wegen Vollbild auffällt, zählt nicht, wenn es schon als Tonquelle im Mixer steckt (Discord, Spotify). Ein richtiges Spiel
    /// schon: Manche nehmen seinen Ton genau so auf.
    /// </summary>
    private static bool IsAllowed(Game game, Settings settings) => !settings.NotGames.Contains(game.Exe, StringComparer.OrdinalIgnoreCase)
        && (game.Certain || settings.UnknownFullscreen && !SoundPrograms(settings).Contains(game.Exe, StringComparer.OrdinalIgnoreCase));

    private static IEnumerable<string> SoundPrograms(Settings settings) => settings.Sources
        .Where(s => s.ObsId == "wasapi_process_output_capture")
        .Select(s => s.Settings["window"]?.ToString().Split(':').ElementAtOrDefault(2) ?? "").Where(exe => exe.Length > 0);

    private void SetTarget(Game? game, Settings settings, Scene scene)
    {
        Target = game;
        IsHooked = false;
        _targetSince = Environment.TickCount64;
        scene.SetWindow(settings, game);
    }

    /// <summary>Neues Bild oder OBS hat übernommen: von vorne suchen.</summary>
    public void Forget() => (Target, IsHooked, _candidate, _last) = (null, false, null, null);

    /// <summary>
    /// Das Spiel, wenn „Recording: …“ jetzt dran ist: einmal pro Spielstart, nicht nochmal beim Raus- und Reintabben. Beim Beenden kommt nichts.
    /// </summary>
    public Game? Announce(long now) =>
        IsHooked && Target is { } game && now - _hookedSince >= AnnounceAfter && _announced.Add((game.Path, game.Process)) ? game : null;
}
