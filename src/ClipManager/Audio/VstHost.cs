using System.IO;
using ClipManager.Core;
using ClipManager.Core.Audio;
using ClipManager.Core.Editing;
using NAudio.Vst3;

namespace ClipManager.Audio;

/// <summary>
/// VST3-Plugins finden und laden (über NAudio.Vst3, MIT). Nur 64-Bit-VST3; VST2 gibt es nicht mehr sauber.
/// Plugin-Dateien bleiben geladen, solange Clippy läuft (Entladen bringt manche Plugins zum Absturz).
/// Absturzschutz: siehe <see cref="VstLibrary"/>.
/// </summary>
public sealed class VstHost
{
    /// <summary>Plugins rechnen mit derselben Abtastrate wie die Spur-WAVs.</summary>
    public const int SampleRate = Core.Media.AudioTrackCache.SampleRate;

    /// <summary>Größter Block pro process()-Aufruf.</summary>
    public const int BlockSize = 1024;

    private static VstHost? _instance;
    private readonly Dictionary<string, Vst3Module> _modules = new(StringComparer.OrdinalIgnoreCase);
    private Task? _scan;

    private VstHost()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipManager");
        Library = new VstLibrary(folder);
        CrashedPlugin = Library.RecoverAfterCrash();
        if (CrashedPlugin != null)
        {
            Log.Error($"VST-Plugin hat Clippy beim letzten Mal abstürzen lassen und wird nicht mehr geladen: {CrashedPlugin}");
        }
    }

    public static VstHost Instance => _instance ??= new VstHost();

    public VstLibrary Library { get; }

    /// <summary>Plugin, bei dem Clippy beim letzten Mal abgestürzt ist (jetzt gesperrt), sonst null.</summary>
    public string? CrashedPlugin { get; private set; }

    public bool IsScanning => _scan is { IsCompleted: false };

    /// <summary>Ordner, in denen gesucht wird: Windows-Standard (Gemeinsame Dateien\VST3, eigener Benutzer) + eigene.</summary>
    public static IReadOnlyList<string> SearchFolders =>
        Vst3PluginScanner.DefaultSearchPaths
            .Concat(App.Settings.VstFolders.Where(f => !string.IsNullOrWhiteSpace(f)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Sucht Plugins (nur neue/geänderte .vst3 werden geladen, der Rest kommt aus vst.json).
    /// Läuft einmal gleichzeitig; ein zweiter Aufruf wartet auf den ersten.
    /// </summary>
    public Task ScanAsync(IProgress<string>? progress = null)
    {
        if (_scan is { IsCompleted: false } running)
        {
            return running;
        }

        _scan = Task.Run(() => Scan(progress));
        return _scan;
    }

    private void Scan(IProgress<string>? progress)
    {
        var found = new List<(string Path, long Stamp)>();
        foreach (var folder in SearchFolders)
        {
            try
            {
                foreach (var module in Vst3PluginScanner.EnumerateIn(folder))
                {
                    found.Add((module.Path, StampOf(module.Path)));
                }
            }
            catch (Exception ex)
            {
                Log.Error($"VST-Ordner \"{folder}\" konnte nicht durchsucht werden", ex);
            }
        }

        var todo = Library.Plan(found);
        var i = 0;
        foreach (var (path, stamp) in todo)
        {
            i++;
            progress?.Report(Tr($"Prüfe Plugins … {i}/{todo.Count}: {Path.GetFileNameWithoutExtension(path)}",
                $"Checking plugins … {i}/{todo.Count}: {Path.GetFileNameWithoutExtension(path)}"));
            try
            {
                using (Library.Guard(path))
                {
                    using var module = Vst3Module.Load(path);
                    var factory = TryFactory(module);
                    var plugins = module.GetClasses()
                        .Where(c => c.IsEffect)
                        .Select(c => new VstPluginInfo(path, c.ClassId, c.Name, string.IsNullOrWhiteSpace(c.Vendor) ? factory : c.Vendor, c.SubCategories))
                        .ToList();
                    Library.Record(path, stamp, plugins);
                }
            }
            catch (Exception ex)
            {
                // 32-Bit-Plugin, kaputte Datei, fehlende DLL …: merken, damit nicht jedes Mal neu versucht wird
                Log.Error($"VST-Plugin \"{path}\" ließ sich nicht laden", ex);
                Library.Record(path, stamp, Array.Empty<VstPluginInfo>(), failed: true);
            }
        }

        Library.Save();
    }

    private static string TryFactory(Vst3Module module)
    {
        try
        {
            return module.GetFactoryInfo().Vendor;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static long StampOf(string path)
    {
        try
        {
            return Directory.Exists(path)
                ? Directory.GetFiles(path, "*.vst3", SearchOption.AllDirectories).Select(f => File.GetLastWriteTimeUtc(f).Ticks).DefaultIfEmpty(0).Max()
                : File.GetLastWriteTimeUtc(path).Ticks;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Lädt ein Plugin mit seinen gespeicherten Einstellungen. Auf dem UI-Thread aufrufen (das Plugin-Fenster
    /// braucht denselben Thread). Gibt null + Grund zurück, wenn es nicht geht.
    /// </summary>
    public Vst3Plugin? Create(AudioEffect effect, out string? error)
    {
        error = null;
        if (Library.IsBlocked(effect.Path))
        {
            error = Tr("Gesperrt, weil Clippy damit abgestürzt ist.", "Blocked because it crashed Clippy.");
            return null;
        }

        if (!File.Exists(effect.Path) && !Directory.Exists(effect.Path))
        {
            error = Tr("Plugin ist auf diesem PC nicht (mehr) installiert.", "The plugin isn't installed on this PC (anymore).");
            return null;
        }

        try
        {
            using (Library.Guard(effect.Path))
            {
                if (!_modules.TryGetValue(effect.Path, out var module))
                {
                    module = Vst3Module.Load(effect.Path);
                    _modules[effect.Path] = module;
                }

                var info = module.GetClasses().FirstOrDefault(c => c.ClassId == effect.ClassId)
                    ?? module.GetClasses().FirstOrDefault(c => c.IsEffect && c.Name == effect.Name);
                if (info == null)
                {
                    error = Tr("Plugin steckt nicht mehr in der Datei (anderes Update?).", "The plugin is no longer in the file (different update?).");
                    return null;
                }

                var plugin = module.CreatePlugin(info, SampleRate, BlockSize);
                if (plugin.InputChannelCount < 1 || plugin.OutputChannelCount < 1)
                {
                    plugin.Dispose();
                    error = Tr("Plugin hat keinen Ton-Eingang (Instrument?).", "The plugin has no audio input (an instrument?).");
                    return null;
                }

                if (!string.IsNullOrEmpty(effect.State))
                {
                    try
                    {
                        plugin.LoadState(Convert.FromBase64String(effect.State));
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"Einstellungen für \"{effect.Name}\" konnten nicht geladen werden", ex);
                    }
                }

                return plugin;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"VST-Plugin \"{effect.Name}\" ({effect.Path}) konnte nicht geladen werden", ex);
            error = ex.Message;
            return null;
        }
    }

    /// <summary>Einstellungen eines Plugins als Base64 (für die Datenbank). Null, wenn es nicht klappt.</summary>
    public static string? SaveState(Vst3Plugin plugin)
    {
        try
        {
            return Convert.ToBase64String(plugin.SaveState());
        }
        catch (Exception ex)
        {
            Log.Error("Einstellungen eines VST-Plugins konnten nicht gelesen werden", ex);
            return null;
        }
    }
}
