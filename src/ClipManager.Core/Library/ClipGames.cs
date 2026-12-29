namespace ClipManager.Core.Library;

/// <summary>Ein Spiel in der Auswahl der Bibliothek: Schlüssel (zum Vergleichen), Anzeigename und Anzahl Clips.</summary>
public sealed record GameEntry(string Key, string Name, int Count);

/// <summary>
/// Spiel eines Clips. Erkannt wird es am Dateinamen: was vor Datum/Uhrzeit steht
/// („Valorant 2026-12-11 20-15-03“ vom OBS-Skript, „R.E.P.O._2026-01-29_20-50-58“ von SteelSeries,
/// „Valorant 2026.01.29 - 20.50.58.03.DVR“ von NVIDIA). Allgemeine Namen wie „Replay“ oder
/// „Desktop Capture“ zählen als „Nicht erkannt“. Von Hand zugeordnete Spiele (Tabelle <c>clip_games</c>)
/// gehen vor; ein leerer Eintrag heißt „bewusst kein Spiel“.
/// </summary>
public static class ClipGames
{
    /// <summary>Schlüssel für „Nicht erkannt“ im Filter.</summary>
    public const string UnknownKey = "\u0001unknown";

    // Vergleichs-Schlüssel (nur Buchstaben/Ziffern, klein) von Namen, die kein Spiel sind.
    private static readonly HashSet<string> NotGames = new(StringComparer.Ordinal)
    {
        "replay", "replays", "desktop", "desktopcapture", "desktopaufnahme", "display", "displaycapture",
        "screen", "screencapture", "screenrecording", "screenshot", "bildschirm", "bildschirmaufnahme",
        "aufnahme", "recording", "record", "capture", "clip", "clips", "video", "videos", "obs", "obsstudio",
        "untitled", "unbenannt", "unknown", "unbekannt", "highlight", "highlights", "instantreplay",
        "medal", "steelseries", "nvidia", "shadowplay", "amd", "xbox", "gamebar", "movie", "film",
    };

    /// <summary>Spiel aus dem Dateinamen (ohne Endung), oder null, wenn keins erkennbar ist.</summary>
    public static string? FromName(string name)
    {
        var stamp = ClipDates.StampStart(name);
        if (stamp <= 0)
        {
            return null;
        }

        // „R.E.P.O.“ endet nach dem Kürzen ohne Punkt, wie im OBS-Skript.
        var game = Pretty(name[..stamp]);
        if (game.Length == 0 || game.Length > 60)
        {
            return null;
        }

        var key = Key(game);
        if (key.Length == 0 || NotGames.Contains(key) || key.All(char.IsDigit))
        {
            return null;
        }

        return game;
    }

    /// <summary>
    /// Schöner Anzeigename: ohne ®/™/©, und wenn der Name keine Leerzeichen hat, werden - und _ zu Leerzeichen
    /// (SteelSeries schreibt „Counter-Strike-2“, „Rocket-League®“).
    /// </summary>
    public static string Pretty(string game)
    {
        var s = new string(game.Where(c => c is not ('®' or '™' or '©')).ToArray()).Trim(' ', '_', '-', '.', '–', '(', '[');
        if (!s.Contains(' ') && (s.Contains('-') || s.Contains('_')))
        {
            s = s.Replace('-', ' ').Replace('_', ' ');
        }

        return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Passt das Spiel zur Suche? Ohne Groß/klein, Leerzeichen und Satzzeichen („cs 2“ findet „Counter-Strike 2“ nicht, „counter“ schon).</summary>
    public static bool Matches(string game, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return true;
        }

        var key = Key(game);
        return search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => Key(w) is var k && (k.Length == 0 || key.Contains(k, StringComparison.Ordinal)));
    }

    /// <summary>
    /// Spiele für „Spiel zuordnen“: nach Name, bei einer Suche nur die Treffer. Der genaue Name steht dann ganz oben,
    /// danach alle, die so anfangen, weil Enter den ersten nimmt.
    /// </summary>
    public static IReadOnlyList<GameEntry> Find(IEnumerable<GameEntry> games, string? search)
    {
        var key = Key(search ?? string.Empty);
        return games.Where(g => Matches(g.Name, search))
            .OrderBy(g => key.Length == 0 ? 0 : g.Key == key ? 0 : g.Key.StartsWith(key, StringComparison.Ordinal) ? 1 : 2)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Getippter Name, der als neues Spiel taugt. null = leer, nur Satzzeichen oder gibt es schon.</summary>
    public static string? NewName(IEnumerable<GameEntry> games, string? typed)
    {
        var name = typed?.Trim() ?? string.Empty;
        var key = Key(name);
        return key.Length == 0 || games.Any(g => g.Key == key) ? null : name;
    }

    /// <summary>Vergleichs-Schlüssel: nur Buchstaben und Ziffern, klein („R.E.P.O.“ = „R.E.P.O“ = „repo“).</summary>
    public static string Key(string game) =>
        new(game.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Spiel des Clips: von Hand zugeordnet, sonst aus dem Namen. null = nicht erkannt.</summary>
    public static string? Of(ClipFile clip, IReadOnlyDictionary<string, string>? manual)
    {
        if (manual != null && manual.TryGetValue(clip.Path, out var set))
        {
            return string.IsNullOrWhiteSpace(set) ? null : set.Trim();
        }

        return FromName(clip.Name);
    }

    /// <summary>Filter-Schlüssel des Clips (<see cref="UnknownKey"/> für „Nicht erkannt“).</summary>
    public static string KeyOf(ClipFile clip, IReadOnlyDictionary<string, string>? manual) =>
        Of(clip, manual) is { } game && Key(game) is { Length: > 0 } key ? key : UnknownKey;

    /// <summary>
    /// Alle Spiele mit Anzahl (meiste zuerst, dann Name). Anzeigename = häufigste Schreibweise,
    /// von Hand vergebene Namen gewinnen bei Gleichstand. „Nicht erkannt“ kommt nicht in die Liste, sondern als Zahl.
    /// </summary>
    public static (IReadOnlyList<GameEntry> Games, int Unknown) Group(
        IEnumerable<ClipFile> clips,
        IReadOnlyDictionary<string, string>? manual)
    {
        var spellings = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var unknown = 0;
        foreach (var clip in clips)
        {
            var game = Of(clip, manual);
            var key = game == null ? string.Empty : Key(game);
            if (key.Length == 0)
            {
                unknown++;
                continue;
            }

            counts[key] = counts.GetValueOrDefault(key) + 1;
            if (!spellings.TryGetValue(key, out var names))
            {
                spellings[key] = names = new Dictionary<string, int>(StringComparer.Ordinal);
            }

            // Von Hand vergebene Schreibweise zählt etwas mehr, damit sie bei Gleichstand gewinnt.
            var weight = manual != null && manual.ContainsKey(clip.Path) ? 3 : 2;
            names[game!] = names.GetValueOrDefault(game!) + weight;
        }

        var games = counts
            .Select(c => new GameEntry(
                c.Key,
                spellings[c.Key].OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal).First().Key,
                c.Value))
            .OrderByDescending(g => g.Count)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return (games, unknown);
    }
}
