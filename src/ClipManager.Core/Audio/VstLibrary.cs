using System.Text.Json;

namespace ClipManager.Core.Audio;

/// <summary>Ein Effekt-Plugin in einer .vst3-Datei.</summary>
public sealed record VstPluginInfo(string Path, string ClassId, string Name, string Vendor, string SubCategories = "")
{
    /// <summary>Art fürs Anzeigen, z.B. „Reverb“ aus „Fx|Reverb“.</summary>
    public string Kind
    {
        get
        {
            var parts = SubCategories.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => !p.Equals("Fx", StringComparison.OrdinalIgnoreCase))
                .ToList();
            return parts.Count > 0 ? string.Join(", ", parts) : Tr("Effekt", "Effect");
        }
    }
}

/// <summary>Eine gefundene .vst3 mit Stand (Änderungszeit) und den Plugins darin. Failed = ließ sich nicht laden.</summary>
public sealed class VstModuleEntry
{
    public string Path { get; set; } = string.Empty;

    public long Stamp { get; set; }

    public bool Failed { get; set; }

    public List<VstPluginInfo> Plugins { get; set; } = new();
}

/// <summary>Gespeicherter Stand der Plugin-Suche (vst.json).</summary>
public sealed class VstLibraryState
{
    public List<VstModuleEntry> Modules { get; set; } = new();

    /// <summary>.vst3-Dateien, die Clippy einmal abstürzen ließen: werden nicht mehr von selbst geladen.</summary>
    public List<string> Blocked { get; set; } = new();
}

/// <summary>
/// Merkt sich die gefundenen VST3-Plugins (damit nicht jedes Mal alle Plugins geladen werden müssen) und
/// schützt vor Plugins, die abstürzen: Vor dem Laden wird die Datei in „vst-laden.txt“ notiert und danach
/// wieder gelöscht. Steht beim nächsten Start noch etwas drin, ist Clippy dabei abgestürzt, und das Plugin
/// kommt auf die Sperrliste.
/// </summary>
public sealed class VstLibrary
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _lock = new();
    private readonly string _file;
    private readonly string _guardFile;

    public VstLibrary(string folder)
    {
        Directory.CreateDirectory(folder);
        _file = System.IO.Path.Combine(folder, "vst.json");
        _guardFile = System.IO.Path.Combine(folder, "vst-laden.txt");
        State = Load(_file);
    }

    public VstLibraryState State { get; private set; }

    /// <summary>Alle bekannten Effekt-Plugins (ohne gesperrte), nach Hersteller und Name.</summary>
    public IReadOnlyList<VstPluginInfo> Plugins
    {
        get
        {
            lock (_lock)
            {
                return State.Modules
                    .Where(m => !m.Failed && !IsBlocked(m.Path))
                    .SelectMany(m => m.Plugins)
                    .OrderBy(p => p.Vendor, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }
    }

    public bool IsBlocked(string path)
    {
        lock (_lock)
        {
            return State.Blocked.Any(b => SamePath(b, path));
        }
    }

    public void Unblock(string path)
    {
        lock (_lock)
        {
            State.Blocked.RemoveAll(b => SamePath(b, path));
            Save();
        }
    }

    /// <summary>Nach einem Absturz beim letzten Mal: Plugin sperren. Gibt den Pfad zurück, sonst null.</summary>
    public string? RecoverAfterCrash()
    {
        try
        {
            if (!File.Exists(_guardFile))
            {
                return null;
            }

            var path = File.ReadAllText(_guardFile).Trim();
            File.Delete(_guardFile);
            if (path.Length == 0)
            {
                return null;
            }

            lock (_lock)
            {
                if (!State.Blocked.Any(b => SamePath(b, path)))
                {
                    State.Blocked.Add(path);
                }

                Save();
            }

            return path;
        }
        catch (Exception ex)
        {
            Log.Error("VST-Absturzschutz konnte nicht gelesen werden", ex);
            return null;
        }
    }

    /// <summary>Vor dem Laden eines Plugins aufrufen, danach das Ergebnis entsorgen (dann ist der Eintrag weg).</summary>
    public IDisposable Guard(string path)
    {
        try
        {
            File.WriteAllText(_guardFile, path);
        }
        catch (Exception ex)
        {
            Log.Error("VST-Absturzschutz konnte nicht geschrieben werden", ex);
        }

        return new GuardScope(_guardFile);
    }

    /// <summary>
    /// Welche der gefundenen .vst3 müssen (neu) geladen werden? Neu = unbekannt oder geändert. Gesperrte nie.
    /// Nicht mehr vorhandene fallen aus der Liste.
    /// </summary>
    public IReadOnlyList<(string Path, long Stamp)> Plan(IEnumerable<(string Path, long Stamp)> found)
    {
        lock (_lock)
        {
            var list = found
                .GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            State.Modules.RemoveAll(m => !list.Any(f => SamePath(f.Path, m.Path)));
            return list
                .Where(f => !IsBlocked(f.Path))
                .Where(f => State.Modules.FirstOrDefault(m => SamePath(m.Path, f.Path)) is not { } known || known.Stamp != f.Stamp)
                .ToList();
        }
    }

    /// <summary>Ergebnis vom Laden einer .vst3 eintragen (Plugins leer + failed = ging nicht).</summary>
    public void Record(string path, long stamp, IEnumerable<VstPluginInfo> plugins, bool failed = false)
    {
        lock (_lock)
        {
            State.Modules.RemoveAll(m => SamePath(m.Path, path));
            State.Modules.Add(new VstModuleEntry { Path = path, Stamp = stamp, Failed = failed, Plugins = plugins.ToList() });
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            try
            {
                var temp = _file + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(State, Json));
                File.Move(temp, _file, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Error("VST-Liste konnte nicht gespeichert werden", ex);
            }
        }
    }

    /// <summary>Suche wie im Auswahl-Fenster: alle Wörter müssen im Namen, Hersteller oder in der Art vorkommen.</summary>
    public static IReadOnlyList<VstPluginInfo> Search(IEnumerable<VstPluginInfo> plugins, string? query)
    {
        var words = (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return plugins
            .Where(p => words.All(w =>
                p.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
                || p.Vendor.Contains(w, StringComparison.OrdinalIgnoreCase)
                || p.SubCategories.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private static VstLibraryState Load(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                return JsonSerializer.Deserialize<VstLibraryState>(File.ReadAllText(file)) ?? new VstLibraryState();
            }
        }
        catch (Exception ex)
        {
            Log.Error("VST-Liste konnte nicht gelesen werden", ex);
        }

        return new VstLibraryState();
    }

    private static bool SamePath(string a, string b) => string.Equals(
        a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private sealed class GuardScope : IDisposable
    {
        private readonly string _file;
        private bool _done;

        public GuardScope(string file) => _file = file;

        public void Dispose()
        {
            if (_done)
            {
                return;
            }

            _done = true;
            try
            {
                File.Delete(_file);
            }
            catch
            {
                // egal: beim nächsten Start würde das Plugin zu Unrecht gesperrt, mehr nicht
            }
        }
    }
}
