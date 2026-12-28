using System.Globalization;
using System.Text.Json.Nodes;

namespace ClippyRekorder;

/// <summary>
/// Ein kaputtes VST-Plugin reißt die ganze Aufnahme mit, und die startet dann immer wieder neu. Deshalb steht beim Laden auf der Platte,
/// welches gerade dran ist. Ist sie zweimal dabei abgestürzt, bleibt dieses Plugin aus, bis es sich ändert oder jemand den Filter neu anlegt.
/// </summary>
internal static class VstGuard
{
    private const int MaxCrashes = 2;

    /// <summary>So lange muss es nach dem Laden gut gehen.</summary>
    private const long SettleMs = 10000;

    private static readonly string FilePath = Path.Combine(Files.LogFolder, "vst-laden.txt");

    /// <summary>Plugin-Datei → Abstürze und Datum der Datei.</summary>
    private static readonly Dictionary<string, (int Crashes, long Stamp)> Known = Read();

    private static readonly HashSet<string> Told = new(StringComparer.OrdinalIgnoreCase);
    private static string _loading = "";
    private static long _loadedAt;

    /// <summary>Darf dieses Plugin geladen werden? Merkt es gleich als „wird geladen“ vor.</summary>
    public static bool Allow(JsonObject settings)
    {
        var path = settings["plugin_path"] is JsonValue v && v.TryGetValue(out string? s) ? s : "";
        if (path.Length == 0)
        {
            return true;
        }

        var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
        var crashes = Known.TryGetValue(path, out var before) && before.Stamp == stamp ? before.Crashes : 0;
        if (crashes >= MaxCrashes)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            Log.Write($"VST-Plugin {name} bleibt aus, die Aufnahme ist damit abgestürzt");
            if (Told.Add(path))
            {
                TrayLink.Send("problem", text: Tr($"Das VST-Plugin „{name}“ hat die Aufnahme abstürzen lassen und bleibt deshalb aus. Der Rest läuft weiter.",
                    $"The VST plugin “{name}” crashed the recording and therefore stays off. Everything else keeps running."));
            }

            return false;
        }

        // Es zählt immer nur das letzte: Das davor ist ja offenbar gut geladen
        Settle(always: true);
        (_loading, _loadedAt) = (path, Environment.TickCount64);
        Known[path] = (crashes + 1, stamp);
        Save();
        return true;
    }

    /// <summary>Alles gut gegangen? Dann ist der Zähler wieder auf null.</summary>
    public static void Settle(bool always = false)
    {
        if (_loading.Length > 0 && (always || Environment.TickCount64 - _loadedAt > SettleMs))
        {
            Known.Remove(_loading);
            _loading = "";
            Save();
        }
    }

    /// <summary>Filter gelöscht: Legt ihn jemand neu an, bekommt das Plugin eine neue Chance.</summary>
    public static void Forget(Settings settings)
    {
        var used = settings.Sources.SelectMany(s => s.Filters).Select(f => f.Settings["plugin_path"]?.ToString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var gone = Known.Keys.Where(path => path != _loading && !used.Contains(path)).ToList();
        if (gone.Count > 0)
        {
            gone.ForEach(path => Known.Remove(path));
            Told.ExceptWith(gone);
            Save();
        }
    }

    private static Dictionary<string, (int, long)> Read()
    {
        var known = new Dictionary<string, (int, long)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var line in File.Exists(FilePath) ? File.ReadAllLines(FilePath) : [])
            {
                var parts = line.Split('\t');
                if (parts.Length == 3 && int.TryParse(parts[0], out var crashes) && long.TryParse(parts[1], out var stamp))
                {
                    known[parts[2]] = (crashes, stamp);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dann eben ohne
        }

        return known;
    }

    private static void Save()
    {
        try
        {
            if (Known.Count == 0)
            {
                File.Delete(FilePath);
                return;
            }

            File.WriteAllLines(FilePath, Known.Select(k => string.Create(CultureInfo.InvariantCulture, $"{k.Value.Crashes}\t{k.Value.Stamp}\t{k.Key}")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"vst-laden.txt: {ex.Message}");
        }
    }
}
