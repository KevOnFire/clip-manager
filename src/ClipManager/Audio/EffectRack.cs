using System.Windows;
using ClipManager.Core;
using ClipManager.Core.Editing;
using ClipManager.Editor;

namespace ClipManager.Audio;

/// <summary>
/// Hält die geladenen Plugins eines Clips passend zu <see cref="EditTimeline.Effects"/>: lädt neue, wirft
/// entfernte weg, gibt dem Player die Ketten je Spur und öffnet die Plugin-Fenster. Alles auf dem UI-Thread.
/// </summary>
public sealed class EffectRack : IDisposable
{
    private readonly EditTimeline _timeline;
    private readonly Dictionary<string, EffectSlot> _slots = new();
    private readonly Dictionary<string, string> _errors = new();
    private readonly Dictionary<string, VstEditorWindow> _windows = new();
    private readonly Dictionary<string, RangeChain> _ranges = new();
    private TrackPlayer? _player;
    private bool _disposed;

    public EffectRack(EditTimeline timeline)
    {
        _timeline = timeline;
    }

    /// <summary>Grund, warum ein Plugin nicht geladen werden konnte (für die FX-Karte), sonst null.</summary>
    public string? ErrorOf(string id) => _errors.TryGetValue(id, out var e) ? e : null;

    public bool IsLoaded(string id) => _slots.ContainsKey(id);

    /// <summary>Player, in dem die Plugins laufen (null = noch keiner).</summary>
    public void Attach(TrackPlayer? player)
    {
        _player = player;
        Push();
    }

    /// <summary>An die Zeitleiste angleichen (nach jeder Änderung aufrufen, macht nichts, wenn alles passt).</summary>
    public void Sync()
    {
        if (_disposed)
        {
            return;
        }

        var wanted = _timeline.Effects;
        foreach (var effect in wanted)
        {
            if (_slots.TryGetValue(effect.Id, out var slot))
            {
                slot.Enabled = effect.Enabled;
                continue;
            }

            if (_errors.ContainsKey(effect.Id))
            {
                continue;
            }

            var plugin = VstHost.Instance.Create(effect, out var error);
            if (plugin == null)
            {
                _errors[effect.Id] = error ?? Tr("Ließ sich nicht laden.", "Couldn't be loaded.");
                continue;
            }

            _slots[effect.Id] = new EffectSlot(effect.Id, effect.Name, plugin) { Enabled = effect.Enabled };
        }

        var gone = _slots.Keys.Where(id => wanted.All(e => e.Id != id)).ToList();
        foreach (var id in _errors.Keys.Where(id => wanted.All(e => e.Id != id)).ToList())
        {
            _errors.Remove(id);
        }

        // Reihenfolge kann sich auch ohne neue/entfernte Plugins geändert haben: Ketten immer neu setzen (billig).
        Push();

        foreach (var id in gone)
        {
            CloseWindow(id);
            var slot = _slots[id];
            _slots.Remove(id);
            DisposePlugin(slot);
        }
    }

    /// <summary>Plugin-Fenster öffnen (oder nach vorne holen).</summary>
    public void OpenWindow(string id, string title, Window? owner)
    {
        if (_windows.TryGetValue(id, out var open))
        {
            open.Activate();
            return;
        }

        if (!_slots.TryGetValue(id, out var slot))
        {
            _ = Dialogs.ErrorAsync(ErrorOf(id) ?? Tr("Das Plugin ist nicht geladen.", "The plugin isn't loaded."));
            return;
        }

        try
        {
            var view = slot.Plugin.CreateView();
            if (view == null)
            {
                _ = Dialogs.ErrorAsync(Tr($"„{slot.Name}“ hat kein eigenes Fenster.", $"“{slot.Name}” has no window of its own."));
                return;
            }

            var window = new VstEditorWindow(title, view) { Owner = owner };
            window.Closed += (_, _) =>
            {
                _windows.Remove(id);
                CaptureState(id);
            };
            _windows[id] = window;
            window.Show();
        }
        catch (Exception ex)
        {
            Log.Error($"Fenster von \"{slot.Name}\" konnte nicht geöffnet werden", ex);
            _ = Dialogs.ErrorAsync(Tr($"Das Fenster von „{slot.Name}“ ließ sich nicht öffnen: {ex.Message}",
                $"The window of “{slot.Name}” couldn't be opened: {ex.Message}"));
        }
    }

    public bool IsWindowOpen(string id) => _windows.ContainsKey(id);

    /// <summary>Einstellungen aller Plugins in die Zeitleiste übernehmen (wird dann mit dem Clip gespeichert).</summary>
    public void CaptureStates()
    {
        foreach (var id in _slots.Keys.ToList())
        {
            CaptureState(id);
        }
    }

    private void CaptureState(string id)
    {
        if (_slots.TryGetValue(id, out var slot) && VstHost.SaveState(slot.Plugin) is { } state)
        {
            _timeline.SetEffectState(id, state);
        }
    }

    private void Push()
    {
        // Ketten der Effekt-Bereiche bleiben über Änderungen erhalten (sie halten die Verzögerung für den Ton daneben).
        foreach (var id in _ranges.Keys.Where(id => _timeline.FindEffectRange(id) == null).ToList())
        {
            _ranges.Remove(id);
        }

        _player?.SetEffects(
            track => new TrackFx(
                Chain(track),
                _timeline.EffectRangesOf(track)
                    .Select(r => (RangeOf(r.Id), Chain(track, r.Id)))
                    .ToList()),
            Chain(AudioEffect.AllTracks));
    }

    private RangeChain RangeOf(string id)
    {
        if (!_ranges.TryGetValue(id, out var chain))
        {
            chain = new RangeChain(id);
            _ranges[id] = chain;
        }

        return chain;
    }

    private EffectSlot[] Chain(int track, string? rangeId = null) =>
        _timeline.EffectsFor(track, rangeId)
            .Select(e => _slots.TryGetValue(e.Id, out var s) ? s : null)
            .Where(s => s != null)
            .Cast<EffectSlot>()
            .ToArray();

    private void CloseWindow(string id)
    {
        if (_windows.TryGetValue(id, out var window))
        {
            _windows.Remove(id);
            try
            {
                window.Close();
            }
            catch (Exception ex)
            {
                Log.Error("Plugin-Fenster ließ sich nicht schließen", ex);
            }
        }
    }

    private static void DisposePlugin(EffectSlot slot)
    {
        try
        {
            slot.Plugin.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error($"VST-Plugin \"{slot.Name}\" ließ sich nicht sauber beenden", ex);
        }
    }

    /// <summary>Fenster zu, Einstellungen merken, Player ohne Plugins, Plugins beenden.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Schließen merkt die Einstellungen (Closed-Ereignis), die übrigen hat der Editor vorher übernommen.
        foreach (var id in _windows.Keys.ToList())
        {
            CloseWindow(id);
        }

        _player?.SetEffects(_ => TrackFx.None, Array.Empty<EffectSlot>());
        _player = null;
        foreach (var slot in _slots.Values)
        {
            DisposePlugin(slot);
        }

        _slots.Clear();
    }
}
