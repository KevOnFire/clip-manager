namespace ClipManager.Core.Editing;

public readonly record struct TimeRange(TimeSpan Start, TimeSpan End)
{
    public TimeSpan Duration => End - Start;

    public bool Contains(TimeSpan t) => t >= Start && t < End;
}

public sealed record TimelineSegment(TimeSpan Start, TimeSpan End, bool Removed)
{
    public TimeSpan Duration => End - Start;
}

/// <summary>
/// Speicherbare Form der Bearbeitung (Sekunden als Zahlen, damit es schlicht als JSON geht).
/// </summary>
public sealed class ClipEditState
{
    public double In { get; set; }

    public double Out { get; set; }

    /// <summary>Clip-Länge beim Speichern. Null bei alten Einträgen (vor dem 27.12.2026, siehe <see cref="Media.ClipLength"/>).</summary>
    public double? Length { get; set; }

    public List<double> Splits { get; set; } = new();

    /// <summary>Startzeitpunkte der entfernten Teile.</summary>
    public List<double> Removed { get; set; } = new();

    /// <summary>Tonspuren. Null bei alten Einträgen oder wenn nie etwas an den Spuren geändert wurde.</summary>
    public List<TrackEditState>? Tracks { get; set; }

    /// <summary>Objekte im Video (Boxen, Text, Unschärfe …). Null, wenn keine.</summary>
    public List<OverlayItem>? Overlays { get; set; }

    /// <summary>Zoom-Keyframes. Null, wenn keine.</summary>
    public List<ZoomKey>? Zooms { get; set; }
    /// <summary>Stellen mit anderem Tempo: [Start, Ende, Tempo, Übergang rein, Übergang raus, flüssig 0/1]. Null, wenn keine.</summary>
    public List<double[]>? Speeds { get; set; }

    /// <summary>VST3-Plugins auf den Tonspuren (Reihenfolge = Reihenfolge je Spur). Null, wenn keine.</summary>
    public List<AudioEffect>? Effects { get; set; }

    /// <summary>Bereiche mit eigenen Plugins (Plugins hängen per <see cref="AudioEffect.RangeId"/> dran). Null, wenn keine.</summary>
    public List<EffectRange>? EffectRanges { get; set; }
}

/// <summary>
/// Die Schnitte eines Clips: Anfang/Ende (In/Out), Schnittpunkte und entfernte Teile.
/// Ein Teil ("Segment") ist der Bereich zwischen zwei Schnittpunkten.
/// Das Original wird nie verändert; das hier beschreibt nur, was im Export landet.
/// </summary>
public sealed class EditTimeline
{
    /// <summary>Kürzer als das wird kein Teil (verhindert Mini-Schnipsel durch Doppelklicks).</summary>
    public static readonly TimeSpan MinSegment = TimeSpan.FromMilliseconds(100);

    private readonly List<TimeSpan> _splits = new();
    private readonly HashSet<TimeSpan> _removed = new();
    private readonly Stack<ClipEditState> _undo = new();
    private List<TrackEdit> _tracks = new();
    private List<TrackEdit> _defaultTracks = new();
    private List<OverlayItem> _overlays = new();
    private List<ZoomKey> _zooms = new();
    private List<SpeedRange> _speeds = new();
    private List<AudioEffect> _effects = new();
    private List<EffectRange> _effectRanges = new();

    public EditTimeline(TimeSpan duration)
    {
        Duration = duration;
        Out = duration;
    }

    public event EventHandler? Changed;

    public TimeSpan Duration { get; }

    public TimeSpan In { get; private set; }

    public TimeSpan Out { get; private set; }

    public IReadOnlyList<TimeSpan> Splits => _splits;

    /// <summary>Schnittpunkte, die gerade sichtbar sind (zwischen Anfang und Ende).</summary>
    public IEnumerable<TimeSpan> VisibleSplits => _splits.Where(s => s > In && s < Out);

    public bool CanUndo => _undo.Count > 0;

    /// <summary>True, wenn überhaupt etwas geändert wurde.</summary>
    public bool IsEdited => In > TimeSpan.Zero || Out < Duration || _removed.Count > 0 || TracksEdited || _overlays.Count > 0 || _zooms.Count > 0 || _speeds.Count > 0 || _effects.Count > 0 || _effectRanges.Count > 0;

    /// <summary>Objekte im Video, hinten zuerst (aufsteigendes Z).</summary>
    public IReadOnlyList<OverlayItem> Overlays => _overlays;

    /// <summary>Objekte, die bei t zu sehen sind, hinten zuerst.</summary>
    public IEnumerable<OverlayItem> OverlaysAt(TimeSpan t) => _overlays.Where(o => o.IsVisibleAt(t));

    public OverlayItem? FindOverlay(string id) => _overlays.FirstOrDefault(o => o.Id == id);

    /// <summary>Fügt ein Objekt ganz vorne ein (Werte werden begrenzt). Gibt das gespeicherte Objekt zurück.</summary>
    public OverlayItem AddOverlay(OverlayItem item)
    {
        var copy = item.Clone();
        copy.Normalize(Duration.TotalSeconds);
        SoundTiming.Fit(copy, _speeds, Duration.TotalSeconds);
        if (_overlays.Any(o => o.Id == copy.Id))
        {
            copy.Id = Guid.NewGuid().ToString("N");
        }

        Mutate(() =>
        {
            _overlays.Add(copy);
            Renumber();
        });
        return copy;
    }

    /// <summary>
    /// Legt eine Sprachaufnahme in den Clip, ein Rückgängig-Schritt. Balken, die es von dieser Aufnahme schon gibt, werden ersetzt.
    /// Gibt die gespeicherten Balken zurück.
    /// </summary>
    public IReadOnlyList<OverlayItem> SetVoice(string voiceId, IReadOnlyList<OverlayItem> items)
    {
        var copies = items.Select(item =>
        {
            var copy = item.Clone();
            copy.VoiceId = voiceId;
            copy.Normalize(Duration.TotalSeconds);
            SoundTiming.Fit(copy, _speeds, Duration.TotalSeconds);
            return copy;
        }).ToList();
        Mutate(() =>
        {
            _overlays.RemoveAll(o => o.VoiceId == voiceId);
            _overlays.AddRange(copies);
            Renumber();
        });
        return copies;
    }

    public bool RemoveOverlay(string id)
    {
        var index = _overlays.FindIndex(o => o.Id == id);
        if (index < 0)
        {
            return false;
        }

        Mutate(() =>
        {
            _overlays.RemoveAt(index);
            Renumber();
        });
        return true;
    }

    /// <summary>
    /// Ändert ein Objekt. recordUndo=false für Zwischenschritte beim Ziehen (vorher BeginChange).
    /// </summary>
    public bool UpdateOverlay(string id, Action<OverlayItem> change, bool recordUndo = true)
    {
        var index = _overlays.FindIndex(o => o.Id == id);
        if (index < 0)
        {
            return false;
        }

        void Do()
        {
            var before = _overlays[index];
            var copy = before.Clone();
            change(copy);
            copy.Id = id;
            copy.Normalize(Duration.TotalSeconds);

            // „Zeitlupe ignorieren“ umgeschaltet: ging der Balken bis zum Ende der Datei, soll er das weiterhin.
            var full = copy.KeepSpeed != before.KeepSpeed && SoundTiming.IsFull(before, _speeds, Duration.TotalSeconds);
            SoundTiming.Fit(copy, _speeds, Duration.TotalSeconds, full);
            _overlays[index] = copy;
        }

        Apply(Do, recordUndo);
        return true;
    }

    /// <summary>Eine Ebene nach vorne (dir = +1) oder nach hinten (dir = −1).</summary>
    public bool MoveOverlayLayer(string id, int dir)
    {
        var index = _overlays.FindIndex(o => o.Id == id);
        var target = index + Math.Sign(dir);
        if (index < 0 || dir == 0 || target < 0 || target >= _overlays.Count)
        {
            return false;
        }

        Mutate(() =>
        {
            (_overlays[index], _overlays[target]) = (_overlays[target], _overlays[index]);
            Renumber();
        });
        return true;
    }

    /// <summary>Setzt die Reihenfolge, vorne zuerst (wie in der Ebenen-Liste). Unbekannte Ids werden ignoriert.</summary>
    public bool SetOverlayOrder(IReadOnlyList<string> frontToBack, bool recordUndo = true)
    {
        var ordered = frontToBack.Reverse()
            .Select(id => _overlays.FirstOrDefault(o => o.Id == id))
            .OfType<OverlayItem>()
            .Distinct()
            .ToList();
        ordered.InsertRange(0, _overlays.Where(o => !ordered.Contains(o)));
        if (ordered.SequenceEqual(_overlays))
        {
            return false;
        }

        Apply(() =>
        {
            _overlays = ordered;
            Renumber();
        }, recordUndo);
        return true;
    }

    /// <summary>Zoom-Keyframes, nach Zeit sortiert.</summary>
    public IReadOnlyList<ZoomKey> Zooms => _zooms;

    public ZoomKey? FindZoom(string id) => _zooms.FirstOrDefault(z => z.Id == id);

    /// <summary>Ausschnitt bei t (Vorschau).</summary>
    public ZoomView ZoomAt(TimeSpan t) => ZoomPath.At(_zooms, t.TotalSeconds);

    /// <summary>Fügt einen Zoom-Keyframe ein. Gibt den gespeicherten zurück.</summary>
    public ZoomKey AddZoom(ZoomKey key)
    {
        var copy = key.Clone();
        copy.Normalize(Duration.TotalSeconds);
        if (_zooms.Any(z => z.Id == copy.Id))
        {
            copy.Id = Guid.NewGuid().ToString("N");
        }

        Mutate(() =>
        {
            _zooms.Add(copy);
            SortZooms();
        });
        return copy;
    }

    public bool RemoveZoom(string id)
    {
        var index = _zooms.FindIndex(z => z.Id == id);
        if (index < 0)
        {
            return false;
        }

        Mutate(() => _zooms.RemoveAt(index));
        return true;
    }

    /// <summary>Ändert einen Zoom-Keyframe. recordUndo=false für Zwischenschritte beim Ziehen (vorher BeginChange).</summary>
    public bool UpdateZoom(string id, Action<ZoomKey> change, bool recordUndo = true)
    {
        var index = _zooms.FindIndex(z => z.Id == id);
        if (index < 0)
        {
            return false;
        }

        Apply(() =>
        {
            var copy = _zooms[index].Clone();
            change(copy);
            copy.Id = id;
            copy.Normalize(Duration.TotalSeconds);
            _zooms[index] = copy;
            SortZooms();
        }, recordUndo);
        return true;
    }

    private void SortZooms() => _zooms = _zooms.OrderBy(z => z.Time).ToList();

    private void Renumber()
    {
        for (var i = 0; i < _overlays.Count; i++)
        {
            _overlays[i].Z = i;
        }
    }

    /// <summary>Alle VST3-Plugins, je Spur in Abspiel-Reihenfolge.</summary>
    public IReadOnlyList<AudioEffect> Effects => _effects;

    /// <summary>
    /// Plugins einer Spur (oder <see cref="AudioEffect.AllTracks"/>) in Abspiel-Reihenfolge. Ohne <paramref name="rangeId"/>
    /// die der ganzen Spur, sonst die eines Effekt-Bereichs.
    /// </summary>
    public IReadOnlyList<AudioEffect> EffectsFor(int track, string? rangeId = null) =>
        _effects.Where(e => e.Track == track && e.RangeId == rangeId).ToList();

    /// <summary>Gibt es Plugins, die man hört? (Dann rechnet der Export den Ton vorher selbst.)</summary>
    public bool HasActiveEffects => _effects.Any(e => e.Enabled
        && (e.Track == AudioEffect.AllTracks || (TrackAt(e.Track) is { } t && t.Enabled && t.Volume > 0))
        && (e.RangeId == null || FindEffectRange(e.RangeId) != null));

    /// <summary>Alle Effekt-Bereiche (Plugins nur in einem Zeitraum einer Spur).</summary>
    public IReadOnlyList<EffectRange> EffectRanges => _effectRanges;

    /// <summary>Effekt-Bereiche einer Spur, nach Anfang sortiert.</summary>
    public IReadOnlyList<EffectRange> EffectRangesOf(int track) =>
        _effectRanges.Where(r => r.Track == track).OrderBy(r => r.Start).ToList();

    public EffectRange? FindEffectRange(string id)
    {
        var ranges = _effectRanges;
        for (var i = 0; i < ranges.Count; i++)
        {
            if (ranges[i].Id == id)
            {
                return ranges[i];
            }
        }

        return null;
    }

    /// <summary>Effekt-Bereich einer Spur bei t (der zuletzt angelegte liegt oben), sonst null.</summary>
    public EffectRange? EffectRangeAt(int track, TimeSpan t)
    {
        var s = t.TotalSeconds;
        for (var i = _effectRanges.Count - 1; i >= 0; i--)
        {
            var r = _effectRanges[i];
            if (r.Track == track && s >= r.Start && s < r.End)
            {
                return r;
            }
        }

        return null;
    }

    /// <summary>Neuer Effekt-Bereich (noch ohne Plugins).</summary>
    public EffectRange? AddEffectRange(int track, TimeSpan start, TimeSpan end)
    {
        var range = Ordered(Clamp(start), Clamp(end));
        if (TrackAt(track) == null || range.Duration < MinSegment)
        {
            return null;
        }

        var item = new EffectRange { Track = track, Start = range.Start.TotalSeconds, End = range.End.TotalSeconds };
        Mutate(() => _effectRanges = _effectRanges.Append(item).ToList());
        return item;
    }

    /// <summary>Effekt-Bereich samt seiner Plugins entfernen.</summary>
    public bool RemoveEffectRange(string id)
    {
        if (FindEffectRange(id) == null)
        {
            return false;
        }

        Mutate(() =>
        {
            _effectRanges = _effectRanges.Where(r => r.Id != id).ToList();
            _effects = _effects.Where(e => e.RangeId != id).ToList();
        });
        return true;
    }

    /// <summary>Anfang oder Ende eines Effekt-Bereichs verschieben. Gibt die neue Stelle zurück.</summary>
    public TimeSpan? MoveEffectRangeEdge(string id, bool start, TimeSpan to, bool recordUndo = true)
    {
        var index = _effectRanges.FindIndex(r => r.Id == id);
        if (index < 0)
        {
            return null;
        }

        var copy = _effectRanges[index].Clone();
        var min = MinSegment.TotalSeconds;
        var t = Clamp(to).TotalSeconds;
        if (start)
        {
            copy.Start = Math.Min(t, copy.End - min);
        }
        else
        {
            copy.End = Math.Max(t, copy.Start + min);
        }

        Apply(() =>
        {
            var list = _effectRanges.ToList();
            list[index] = copy;
            _effectRanges = list;
        }, recordUndo);
        return TimeSpan.FromSeconds(start ? copy.Start : copy.End);
    }

    public AudioEffect? FindEffect(string id) => _effects.FirstOrDefault(e => e.Id == id);

    /// <summary>Hängt ein Plugin hinten an die Kette seiner Spur.</summary>
    public AudioEffect AddEffect(AudioEffect effect)
    {
        var copy = effect.Clone();
        if (string.IsNullOrEmpty(copy.Id) || _effects.Any(e => e.Id == copy.Id))
        {
            copy.Id = Guid.NewGuid().ToString("N");
        }

        Mutate(() => _effects.Add(copy));
        return copy;
    }

    public bool RemoveEffect(string id)
    {
        var index = _effects.FindIndex(e => e.Id == id);
        if (index < 0)
        {
            return false;
        }

        Mutate(() => _effects.RemoveAt(index));
        return true;
    }

    public bool SetEffectEnabled(string id, bool enabled)
    {
        var index = _effects.FindIndex(e => e.Id == id);
        if (index < 0 || _effects[index].Enabled == enabled)
        {
            return false;
        }

        Mutate(() =>
        {
            var copy = _effects[index].Clone();
            copy.Enabled = enabled;
            _effects[index] = copy;
        });
        return true;
    }

    /// <summary>Plugin in seiner Spur um dir Plätze nach vorne (−) oder hinten (+) schieben.</summary>
    public bool MoveEffect(string id, int dir)
    {
        var effect = FindEffect(id);
        if (effect == null || dir == 0)
        {
            return false;
        }

        var chain = _effects.Where(e => e.Track == effect.Track && e.RangeId == effect.RangeId).ToList();
        var from = chain.IndexOf(effect);
        var to = Math.Clamp(from + dir, 0, chain.Count - 1);
        if (to == from)
        {
            return false;
        }

        Mutate(() =>
        {
            chain.RemoveAt(from);
            chain.Insert(to, effect);
            // Neue Reihenfolge an den alten Plätzen dieser Spur einsetzen, andere Spuren bleiben, wo sie sind.
            var k = 0;
            _effects = _effects.Select(e => e.Track == effect.Track && e.RangeId == effect.RangeId ? chain[k++] : e).ToList();
        });
        return true;
    }

    /// <summary>
    /// Merkt die Einstellungen eines Plugins (aus dem Plugin-Fenster). Kein Rückgängig-Schritt:
    /// Drehen am Plugin ist kein Schnitt.
    /// </summary>
    public bool SetEffectState(string id, string? state)
    {
        var index = _effects.FindIndex(e => e.Id == id);
        if (index < 0 || _effects[index].State == state)
        {
            return false;
        }

        var copy = _effects[index].Clone();
        copy.State = state;
        _effects[index] = copy;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Kopiert die Plugins einer Spur auf alle anderen Spuren (deren bisherige Plugins fliegen raus).</summary>
    public bool CopyEffectsToAllTracks(int track)
    {
        var source = EffectsFor(track);
        if (track == AudioEffect.AllTracks || _tracks.Count < 2)
        {
            return false;
        }

        Mutate(() =>
        {
            // Plugins der Effekt-Bereiche bleiben, wo sie sind; ersetzt werden nur die Ketten der ganzen Spuren.
            var result = _effects.Where(e => e.Track == AudioEffect.AllTracks || e.Track == track || e.RangeId != null).ToList();
            foreach (var t in _tracks.Where(t => t.Index != track))
            {
                result.AddRange(source.Select(e =>
                {
                    var copy = e.Clone();
                    copy.Id = Guid.NewGuid().ToString("N");
                    copy.Track = t.Index;
                    return copy;
                }));
            }

            _effects = result;
        });
        return true;
    }

    /// <summary>Alle Tonspuren mit ihrer Bearbeitung.</summary>
    public IReadOnlyList<TrackEdit> Tracks => _tracks;

    /// <summary>Spuren, die im Export und in der Vorschau zu hören sind.</summary>
    public IEnumerable<TrackEdit> AudibleTracks => _tracks.Where(t => t.Enabled && t.Volume > 0);

    /// <summary>
    /// Eigene Kopie, in der nur diese Spur zu hören ist (für einen Discord-Sound). Sie ist auch dann an, wenn sie im Editor
    /// aus oder ganz leise gestellt ist: Wer in ihr eine Stelle aufzieht, will sie hören. Schnitte, stumme Stellen, Tempo und
    /// Plugins bleiben, Objekte und eigene Sounds fehlen.
    /// </summary>
    public EditTimeline Solo(int track)
    {
        var state = ToState();
        state.Overlays = null;
        state.Zooms = null;
        var copy = new EditTimeline(Duration);
        copy.InitTracks(_tracks.Count, _defaultTracks.Where(t => t.Enabled).Select(t => t.Index));
        copy.Load(state);
        copy._tracks = copy._tracks
            .Select(t => t with { Enabled = t.Index == track, Volume = t.Index == track && t.Volume <= 0 ? 1 : t.Volume })
            .ToList();
        return copy;
    }

    private bool TracksEdited => !_tracks.SequenceEqual(_defaultTracks, TrackComparer.Instance);

    /// <summary>
    /// Legt die Spuren an. enabledByDefault: welche Spuren ohne Bearbeitung an sind
    /// (bei OBS normalerweise alle außer Spur 1, dem Mix). Gespeicherte Spuren werden danach per Load geladen.
    /// </summary>
    public void InitTracks(int count, IEnumerable<int> enabledByDefault)
    {
        var enabled = enabledByDefault.ToHashSet();
        _defaultTracks = Enumerable.Range(0, Math.Max(0, count))
            .Select(i => new TrackEdit(i, enabled.Contains(i), 1, Array.Empty<TimeRange>()))
            .ToList();
        _tracks = _defaultTracks.ToList();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool SetTrackEnabled(int index, bool enabled)
    {
        if (TrackAt(index) is not { } track || track.Enabled == enabled)
        {
            return false;
        }

        Mutate(() => _tracks[index] = track with { Enabled = enabled });
        return true;
    }

    /// <summary>
    /// Lautstärke (1 = original, 0 = stumm, bis 2 = doppelt). recordUndo=false für Zwischenschritte
    /// beim Ziehen eines Reglers; den Ausgangswert vorher mit BeginTrackVolumeChange sichern.
    /// </summary>
    public bool SetTrackVolume(int index, double volume, bool recordUndo = true)
    {
        volume = Math.Clamp(volume, 0, TrackEdit.MaxVolume);
        if (TrackAt(index) is not { } track || Math.Abs(track.Volume - volume) < 0.0001)
        {
            return false;
        }

        if (recordUndo)
        {
            Mutate(() => _tracks[index] = track with { Volume = volume });
        }
        else
        {
            _tracks[index] = track with { Volume = volume };
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    /// <summary>Merkt den jetzigen Stand für Rückgängig, bevor ein Regler gezogen wird.</summary>
    public void BeginTrackVolumeChange() => BeginChange();

    /// <summary>
    /// Merkt den jetzigen Stand für Rückgängig, bevor etwas gezogen wird (Regler, Ränder).
    /// Die Zwischenschritte danach mit recordUndo=false, dann ist das Ziehen ein einziger Rückgängig-Schritt.
    /// </summary>
    public void BeginChange() => _undo.Push(Snapshot());

    /// <summary>Macht in einer Spur den Bereich a–b stumm (Reihenfolge egal).</summary>
    public bool MuteTrackRange(int index, TimeSpan a, TimeSpan b)
    {
        var range = Ordered(a, b);
        if (TrackAt(index) is not { } track || range.Duration < MinSegment || RangeSet.Covers(track.Muted, range))
        {
            return false;
        }

        Mutate(() => _tracks[index] = track with { Muted = RangeSet.Add(track.Muted, range) });
        return true;
    }

    /// <summary>
    /// Ändert in einer Spur die Lautstärke im Bereich a–b um <paramref name="db"/> (minus = leiser, plus = lauter),
    /// mit Übergang rein/raus in Sekunden.
    /// </summary>
    public bool DuckTrackRange(int index, TimeSpan a, TimeSpan b, double db, double fadeIn = DuckRange.FadeSeconds, double fadeOut = DuckRange.FadeSeconds)
    {
        var range = Ordered(Clamp(a), Clamp(b));
        if (TrackAt(index) is not { } track || range.Duration < MinSegment || !double.IsFinite(db))
        {
            return false;
        }

        var duck = DuckRange.Create(range, db, fadeIn, fadeOut);
        if (duck.Db == 0)
        {
            return false;
        }

        Mutate(() => _tracks[index] = track with { Ducked = AddDuck(track.Ducked, duck) });
        return true;
    }

    /// <summary>Index des leiser gemachten Bereichs einer Spur bei t, oder -1.</summary>
    public int DuckRangeIndexAt(int index, TimeSpan t)
    {
        if (TrackAt(index) is not { } track)
        {
            return -1;
        }

        for (var i = 0; i < track.Ducked.Count; i++)
        {
            if (track.Ducked[i].Range.Contains(t))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Macht die leiser gemachte Stelle bei t wieder normal laut.</summary>
    public bool RemoveDuckAt(int index, TimeSpan t)
    {
        var i = DuckRangeIndexAt(index, t);
        if (i < 0)
        {
            return false;
        }

        var track = _tracks[index];
        Mutate(() => _tracks[index] = track with { Ducked = track.Ducked.Where((_, n) => n != i).ToList() });
        return true;
    }

    /// <summary>Die Stelle bei t (oder null).</summary>
    public DuckRange? DuckAt(int index, TimeSpan t)
    {
        var i = DuckRangeIndexAt(index, t);
        return i < 0 ? null : _tracks[index].Ducked[i];
    }

    /// <summary>Ändert dB und Übergänge der Stelle bei t. 0 dB = Stelle entfernen.</summary>
    public bool SetDuckAt(int index, TimeSpan t, double db, double fadeIn, double fadeOut)
    {
        var i = DuckRangeIndexAt(index, t);
        if (i < 0 || !double.IsFinite(db))
        {
            return false;
        }

        var track = _tracks[index];
        var ducked = track.Ducked.ToList();
        var changed = DuckRange.Create(ducked[i].Range, db, fadeIn, fadeOut);
        if (changed.Db == 0)
        {
            return RemoveDuckAt(index, t);
        }

        if (changed == ducked[i])
        {
            return false;
        }

        ducked[i] = changed;
        Mutate(() => _tracks[index] = track with { Ducked = ducked });
        return true;
    }

    /// <summary>Verschiebt Anfang oder Ende einer leiser gemachten Stelle (Rand ziehen). Gibt den neuen Wert zurück.</summary>
    public TimeSpan? MoveDuckEdge(int index, int rangeIndex, bool start, TimeSpan to, bool recordUndo = true)
    {
        if (TrackAt(index) is not { } track || rangeIndex < 0 || rangeIndex >= track.Ducked.Count)
        {
            return null;
        }

        to = Clamp(to);
        var old = track.Ducked[rangeIndex];
        var range = start
            ? old.Range with { Start = to < old.Range.End - MinSegment ? to : old.Range.End - MinSegment }
            : old.Range with { End = to > old.Range.Start + MinSegment ? to : old.Range.Start + MinSegment };
        var ducked = AddDuck(track.Ducked.Where((_, n) => n != rangeIndex), old with { Range = range });
        Apply(() => _tracks[index] = track with { Ducked = ducked }, recordUndo);
        return start ? range.Start : range.End;
    }

    /// <summary>Neue Stelle ersetzt den überlappenden Teil anderer Stellen; sortiert nach Anfang.</summary>
    private static List<DuckRange> AddDuck(IEnumerable<DuckRange> existing, DuckRange duck)
    {
        var result = new List<DuckRange>();
        foreach (var other in existing)
        {
            foreach (var rest in RangeSet.Subtract(new[] { other.Range }, duck.Range))
            {
                if (rest.Duration >= MinSegment)
                {
                    result.Add(other with { Range = rest });
                }
            }
        }

        result.Add(duck);
        return result.OrderBy(d => d.Range.Start).ToList();
    }

    /// <summary>Index des stummen Bereichs einer Spur bei t, oder -1.</summary>
    public int MutedRangeIndexAt(int index, TimeSpan t)
    {
        if (TrackAt(index) is not { } track)
        {
            return -1;
        }

        for (var i = 0; i < track.Muted.Count; i++)
        {
            if (track.Muted[i].Contains(t))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Macht den stummen Bereich bei t wieder laut.</summary>
    public bool UnmuteTrackAt(int index, TimeSpan t)
    {
        var i = MutedRangeIndexAt(index, t);
        if (i < 0)
        {
            return false;
        }

        var track = _tracks[index];
        Mutate(() => _tracks[index] = track with { Muted = track.Muted.Where((_, n) => n != i).ToList() });
        return true;
    }

    /// <summary>
    /// Verschiebt Anfang oder Ende eines stummen Bereichs (Rand ziehen). Gibt den neuen Wert zurück.
    /// Überlappt er danach einen anderen, werden beide zusammengelegt.
    /// </summary>
    public TimeSpan? MoveMutedEdge(int index, int rangeIndex, bool start, TimeSpan to, bool recordUndo = true)
    {
        if (TrackAt(index) is not { } track || rangeIndex < 0 || rangeIndex >= track.Muted.Count)
        {
            return null;
        }

        to = Clamp(to);
        var old = track.Muted[rangeIndex];
        var range = start
            ? old with { Start = to < old.End - MinSegment ? to : old.End - MinSegment }
            : old with { End = to > old.Start + MinSegment ? to : old.Start + MinSegment };
        var others = track.Muted.Where((_, n) => n != rangeIndex);
        var muted = RangeSet.Add(others, range);
        Apply(() => _tracks[index] = track with { Muted = muted }, recordUndo);
        return start ? range.Start : range.End;
    }

    /// <summary>
    /// Ganze stumme Stelle verschieben (Alt + ziehen, Kev 13.12.2026). <paramref name="before"/> = Stellen beim Start
    /// des Ziehens, damit überfahrene Stellen erst beim Loslassen zusammenwachsen. Gibt den neuen Anfang zurück.
    /// </summary>
    public TimeSpan? MoveMutedRange(int index, IReadOnlyList<TimeRange> before, int rangeIndex, TimeSpan newStart, bool recordUndo = true)
    {
        if (TrackAt(index) is not { } track || rangeIndex < 0 || rangeIndex >= before.Count)
        {
            return null;
        }

        var old = before[rangeIndex];
        var moved = Shifted(old, newStart);
        var muted = RangeSet.Add(before.Where((_, n) => n != rangeIndex), moved);
        Apply(() => _tracks[index] = track with { Muted = muted }, recordUndo);
        return moved.Start;
    }

    /// <summary>Ganze Stelle mit geänderter Lautstärke verschieben (wie <see cref="MoveMutedRange"/>).</summary>
    public TimeSpan? MoveDuckRange(int index, IReadOnlyList<DuckRange> before, int rangeIndex, TimeSpan newStart, bool recordUndo = true)
    {
        if (TrackAt(index) is not { } track || rangeIndex < 0 || rangeIndex >= before.Count)
        {
            return null;
        }

        var old = before[rangeIndex];
        var moved = Shifted(old.Range, newStart);
        var ducked = AddDuck(before.Where((_, n) => n != rangeIndex), old with { Range = moved });
        Apply(() => _tracks[index] = track with { Ducked = ducked }, recordUndo);
        return moved.Start;
    }

    /// <summary>Ganzen Plugin-Bereich verschieben (Länge bleibt).</summary>
    public TimeSpan? MoveEffectRange(string id, TimeSpan newStart, bool recordUndo = true)
    {
        var index = _effectRanges.FindIndex(r => r.Id == id);
        if (index < 0)
        {
            return null;
        }

        var copy = _effectRanges[index].Clone();
        var moved = Shifted(new TimeRange(TimeSpan.FromSeconds(copy.Start), TimeSpan.FromSeconds(copy.End)), newStart);
        copy.Start = moved.Start.TotalSeconds;
        copy.End = moved.End.TotalSeconds;
        Apply(() =>
        {
            var list = _effectRanges.ToList();
            list[index] = copy;
            _effectRanges = list;
        }, recordUndo);
        return moved.Start;
    }

    /// <summary>Bereich mit gleicher Länge an neuen Anfang, innerhalb des Clips.</summary>
    private TimeRange Shifted(TimeRange range, TimeSpan newStart)
    {
        var length = range.End - range.Start;
        var latest = Duration - length;
        var start = newStart < TimeSpan.Zero ? TimeSpan.Zero : newStart > latest ? latest : newStart;
        return new TimeRange(start, start + length);
    }

    /// <summary>Holt den entfernten Teil bei t zurück.</summary>
    public bool RestoreAt(TimeSpan t) => SegmentAt(t) is { Removed: true } && ToggleRemovedAt(t);

    /// <summary>Schnittpunkte, die an einen entfernten Teil grenzen (deren Ränder man ziehen kann).</summary>
    public IEnumerable<TimeSpan> RemovedEdges
    {
        get
        {
            var segments = Segments;
            for (var i = 1; i < segments.Count; i++)
            {
                if (segments[i].Removed != segments[i - 1].Removed)
                {
                    yield return segments[i].Start;
                }
            }
        }
    }

    /// <summary>
    /// Verschiebt einen Schnittpunkt (z.B. den Rand eines entfernten Teils), höchstens bis kurz vor
    /// die Nachbarn. Gibt die neue Position zurück oder null, wenn es den Punkt nicht gibt.
    /// </summary>
    public TimeSpan? MoveSplit(TimeSpan from, TimeSpan to, bool recordUndo = true)
    {
        var i = _splits.IndexOf(from);
        if (i < 0)
        {
            return null;
        }

        var lower = (i > 0 ? _splits[i - 1] : TimeSpan.Zero) + MinSegment;
        var upper = (i < _splits.Count - 1 ? _splits[i + 1] : Duration) - MinSegment;
        if (upper < lower)
        {
            return from;
        }

        to = to < lower ? lower : to > upper ? upper : to;
        if (to == from)
        {
            return from;
        }

        void Place(TimeSpan old, TimeSpan now)
        {
            _splits[i] = now;
            if (_removed.Remove(old))
            {
                _removed.Add(now);
            }
        }

        // Rand einer entfernten Stelle bis über Anfang oder Ende gezogen: vom Clip muss etwas übrig bleiben.
        Place(from, to);
        var keeps = KeepsSomething(In, Out);
        Place(to, from);
        if (!keeps)
        {
            return from;
        }

        Apply(() => Place(from, to), recordUndo);
        return to;
    }

    /// <summary>
    /// Macht in einer Spur den Teil (zwischen zwei Schnitten) bei t stumm, oder wieder laut,
    /// wenn er schon komplett stumm ist.
    /// </summary>
    public bool ToggleTrackMuteAt(int index, TimeSpan t)
    {
        if (TrackAt(index) is not { } track || SegmentAt(t) is not { } segment)
        {
            return false;
        }

        var range = new TimeRange(segment.Start, segment.End);
        var muted = RangeSet.Covers(track.Muted, range)
            ? RangeSet.Subtract(track.Muted, range)
            : RangeSet.Add(track.Muted, range);
        Mutate(() => _tracks[index] = track with { Muted = muted });
        return true;
    }

    public bool IsTrackMutedAt(int index, TimeSpan t) => TrackAt(index)?.IsMutedAt(t) ?? true;

    /// <summary>Alle Teile zwischen In und Out, mit Markierung, ob sie entfernt sind.</summary>
    public IReadOnlyList<TimelineSegment> Segments
    {
        get
        {
            var points = new List<TimeSpan> { In };
            points.AddRange(_splits.Where(s => s > In && s < Out));
            points.Add(Out);

            var result = new List<TimelineSegment>();
            for (var i = 0; i < points.Count - 1; i++)
            {
                result.Add(new TimelineSegment(points[i], points[i + 1], _removed.Contains(RegionStart(points[i]))));
            }

            return result;
        }
    }

    /// <summary>Was im Export bleibt, benachbarte Teile zusammengefasst.</summary>
    public IReadOnlyList<TimeRange> KeptRanges
    {
        get
        {
            var result = new List<TimeRange>();
            foreach (var segment in Segments.Where(s => !s.Removed))
            {
                if (result.Count > 0 && result[^1].End == segment.Start)
                {
                    result[^1] = result[^1] with { End = segment.End };
                }
                else
                {
                    result.Add(new TimeRange(segment.Start, segment.End));
                }
            }

            return result;
        }
    }

    /// <summary>Länge des fertigen Clips (mit Zeitlupe/Zeitraffer).</summary>
    public TimeSpan OutputDuration => _speeds.Count == 0
        ? KeptRanges.Aggregate(TimeSpan.Zero, (sum, r) => sum + r.Duration)
        : SpeedMap.OutputDuration(SpeedPieces);

    /// <summary>Stellen mit anderem Tempo, sortiert, ohne Überschneidung.</summary>
    public IReadOnlyList<SpeedRange> Speeds => _speeds;

    /// <summary>Die behaltenen Bereiche als Stücke mit festem Tempo (für Export und Vorschau).</summary>
    public IReadOnlyList<SpeedPiece> SpeedPieces => SpeedMap.Pieces(KeptRanges, _speeds);

    /// <summary>Tempo bei t (1 = normal).</summary>
    public double SpeedAt(TimeSpan t) => SpeedMap.SpeedAt(_speeds, t.TotalSeconds);

    public int SpeedRangeIndexAt(TimeSpan t) => _speeds.FindIndex(s => s.Range.Contains(t));

    public SpeedRange? SpeedRangeAt(TimeSpan t) => _speeds.FirstOrDefault(s => s.Range.Contains(t));

    /// <summary>
    /// Setzt das Tempo von a bis b. Überdeckt alte Tempo-Stellen in dem Bereich (der Rest von ihnen bleibt).
    /// Tempo 1 = dort wieder normal.
    /// </summary>
    public bool SetSpeedRange(TimeSpan a, TimeSpan b, double speed, double rampIn = SpeedRange.RampSeconds, double rampOut = SpeedRange.RampSeconds, bool smooth = false)
    {
        var range = Ordered(a, b);
        if (range.Duration < MinSegment)
        {
            return false;
        }

        var item = SpeedRange.Create(range, speed, rampIn, rampOut, smooth);
        Mutate(() =>
        {
            var list = CutOut(_speeds, range);
            if (Math.Abs(item.Speed - 1) > 0.001)
            {
                list.Add(item);
            }

            ReplaceSpeeds(list.OrderBy(s => s.Range.Start).ToList());
        });
        return true;
    }

    /// <summary>
    /// Neue Tempo-Stellen übernehmen. Sounds, die ihr Tempo behalten, sind dadurch früher oder später zu Ende:
    /// Balken, die bis zum Ende der Datei gingen, gehen danach wieder genau bis dahin.
    /// </summary>
    private void ReplaceSpeeds(List<SpeedRange> speeds)
    {
        var before = _speeds;
        var duration = Duration.TotalSeconds;
        _speeds = speeds;
        for (var i = 0; i < _overlays.Count; i++)
        {
            if (_overlays[i] is { IsSound: true, KeepSpeed: true } sound)
            {
                var copy = sound.Clone();
                SoundTiming.Fit(copy, speeds, duration, SoundTiming.IsFull(sound, before, duration));
                _overlays[i] = copy;
            }
        }
    }

    /// <summary>Ändert die Tempo-Stelle bei t (gleicher Bereich, neue Werte).</summary>
    public bool ChangeSpeedAt(TimeSpan t, double speed, double rampIn, double rampOut, bool smooth)
    {
        var current = SpeedRangeAt(t);
        return current != null && SetSpeedRange(current.Range.Start, current.Range.End, speed, rampIn, rampOut, smooth);
    }

    /// <summary>Macht die Tempo-Stelle bei t wieder normal.</summary>
    public bool RemoveSpeedAt(TimeSpan t)
    {
        var index = SpeedRangeIndexAt(t);
        if (index < 0)
        {
            return false;
        }

        Mutate(() => ReplaceSpeeds(_speeds.Where((_, i) => i != index).ToList()));
        return true;
    }

    /// <summary>Rand einer Tempo-Stelle verschieben (nicht über Nachbarn hinaus). Gibt die neue Stelle des Rands zurück.</summary>
    public TimeSpan? MoveSpeedEdge(int rangeIndex, bool start, TimeSpan to, bool recordUndo = true)
    {
        if (rangeIndex < 0 || rangeIndex >= _speeds.Count)
        {
            return null;
        }

        var item = _speeds[rangeIndex];
        var min = rangeIndex > 0 ? _speeds[rangeIndex - 1].Range.End : TimeSpan.Zero;
        var max = rangeIndex < _speeds.Count - 1 ? _speeds[rangeIndex + 1].Range.Start : Duration;
        to = start
            ? Max(min, Min(to, item.Range.End - MinSegment))
            : Min(max, Max(to, item.Range.Start + MinSegment));
        var range = start ? item.Range with { Start = to } : item.Range with { End = to };
        Apply(() =>
        {
            var list = _speeds.ToList();
            list[rangeIndex] = item with { Range = range };
            ReplaceSpeeds(list);
        }, recordUndo);
        return to;
    }

    /// <summary>
    /// Ganze Tempo-Stelle verschieben, sodass sie bei <paramref name="start"/> beginnt (Länge bleibt,
    /// nicht über Nachbarn oder Clip-Rand hinaus). Gibt den neuen Anfang zurück.
    /// </summary>
    public TimeSpan? MoveSpeedRange(int rangeIndex, TimeSpan start, bool recordUndo = true)
    {
        if (rangeIndex < 0 || rangeIndex >= _speeds.Count)
        {
            return null;
        }

        var item = _speeds[rangeIndex];
        var length = item.Range.Duration;
        var min = rangeIndex > 0 ? _speeds[rangeIndex - 1].Range.End : TimeSpan.Zero;
        var max = (rangeIndex < _speeds.Count - 1 ? _speeds[rangeIndex + 1].Range.Start : Duration) - length;
        start = max < min ? item.Range.Start : Max(min, Min(start, max));
        Apply(() =>
        {
            var list = _speeds.ToList();
            list[rangeIndex] = item with { Range = new TimeRange(start, start + length) };
            ReplaceSpeeds(list);
        }, recordUndo);
        return start;
    }

    /// <summary>Alle Ränder von Tempo-Stellen (zum Einrasten/Ziehen).</summary>
    public IEnumerable<TimeSpan> SpeedEdges => _speeds.SelectMany(s => new[] { s.Range.Start, s.Range.End });

    private static List<SpeedRange> CutOut(IEnumerable<SpeedRange> speeds, TimeRange cut)
    {
        var result = new List<SpeedRange>();
        foreach (var s in speeds)
        {
            if (s.Range.End <= cut.Start || s.Range.Start >= cut.End)
            {
                result.Add(s);
                continue;
            }

            if (s.Range.Start < cut.Start && cut.Start - s.Range.Start >= MinSegment)
            {
                result.Add(s with { Range = new TimeRange(s.Range.Start, cut.Start) });
            }

            if (s.Range.End > cut.End && s.Range.End - cut.End >= MinSegment)
            {
                result.Add(s with { Range = new TimeRange(cut.End, s.Range.End) });
            }
        }

        return result;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    public TimelineSegment? SegmentAt(TimeSpan t) =>
        Segments.FirstOrDefault(s => t >= s.Start && t < s.End)
        ?? (t == Out ? Segments.LastOrDefault() : null);

    /// <summary>Setzt den Anfang. Liegt er hinter dem Ende, passiert nichts.</summary>
    public bool SetIn(TimeSpan t)
    {
        t = Clamp(t);
        if (Out - t < MinSegment || t == In || !KeepsSomething(t, Out))
        {
            return false;
        }

        Mutate(() => In = t);
        return true;
    }

    public bool SetOut(TimeSpan t)
    {
        t = Clamp(t);
        if (t - In < MinSegment || t == Out || !KeepsSomething(In, t))
        {
            return false;
        }

        Mutate(() => Out = t);
        return true;
    }

    /// <summary>Bleibt zwischen start und end etwas übrig, oder ist dort (fast) alles schon rausgeschnitten?</summary>
    private bool KeepsSomething(TimeSpan start, TimeSpan end)
    {
        var points = new List<TimeSpan> { start };
        points.AddRange(_splits.Where(s => s > start && s < end));
        points.Add(end);
        var kept = TimeSpan.Zero;
        for (var i = 0; i + 1 < points.Count; i++)
        {
            if (!_removed.Contains(RegionStart(points[i])))
            {
                kept += points[i + 1] - points[i];
            }
        }

        return kept >= MinSegment;
    }

    /// <summary>Setzt einen Schnittpunkt. Der neue rechte Teil erbt "entfernt" vom bisherigen Teil.</summary>
    public bool Split(TimeSpan t)
    {
        t = Clamp(t);
        if (!CanSplit(t))
        {
            return false;
        }

        Mutate(() => SplitCore(t));
        return true;
    }

    /// <summary>Entfernt den Teil an Position t oder holt ihn zurück.</summary>
    public bool ToggleRemovedAt(TimeSpan t)
    {
        var segment = SegmentAt(t);
        if (segment == null)
        {
            return false;
        }

        // Mindestens ein Teil muss übrig bleiben.
        if (!segment.Removed && Segments.Count(s => !s.Removed) <= 1)
        {
            return false;
        }

        var key = RegionStart(segment.Start);
        Mutate(() =>
        {
            if (!_removed.Remove(key))
            {
                _removed.Add(key);
            }
        });
        return true;
    }

    /// <summary>Entfernt den Bereich zwischen a und b (setzt dafür zwei Schnitte).</summary>
    public bool RemoveRange(TimeSpan a, TimeSpan b)
    {
        var start = Clamp(a < b ? a : b);
        var end = Clamp(a < b ? b : a);
        if (end - start < MinSegment)
        {
            return false;
        }

        // Bis kurz vor den Rand (oder den nächsten Schnitt) gezogen: den winzigen Rest mitnehmen.
        // Dort ist kein eigener Schnitt möglich, es passierte sonst gar nichts.
        start = SnapToCut(start);
        end = SnapToCut(end);

        var before = Snapshot();
        if (CanSplit(start))
        {
            SplitCore(start);
        }

        if (CanSplit(end))
        {
            SplitCore(end);
        }

        foreach (var segment in Segments.Where(s => s.Start >= start && s.End <= end))
        {
            _removed.Add(RegionStart(segment.Start));
        }

        if (!Segments.Any(s => !s.Removed) || before.Removed.Count == _removed.Count)
        {
            Restore(before);
            return false;
        }

        _undo.Push(before);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Liegt t näher als <see cref="MinSegment"/> an Anfang, Ende oder einem Schnitt, gibt es diese Stelle zurück.</summary>
    private TimeSpan SnapToCut(TimeSpan t)
    {
        var nearest = VisibleSplits.Append(In).Append(Out).MinBy(p => (p - t).Duration());
        return (nearest - t).Duration() < MinSegment ? nearest : t;
    }

    /// <summary>
    /// Nur den Bereich a–b behalten: Anfang und Ende in einem Schritt setzen. War dort alles rausgeschnitten,
    /// kommt es wieder rein (sonst bliebe vom Clip nichts übrig).
    /// </summary>
    public bool KeepOnly(TimeSpan a, TimeSpan b)
    {
        var range = Ordered(a, b);
        if (range.Duration < MinSegment || (range.Start == In && range.End == Out))
        {
            return false;
        }

        Mutate(() =>
        {
            if (!KeepsSomething(range.Start, range.End))
            {
                _removed.Remove(RegionStart(range.Start));
                foreach (var split in _splits.Where(s => s > range.Start && s < range.End))
                {
                    _removed.Remove(split);
                }
            }

            In = range.Start;
            Out = range.End;
        });
        return true;
    }

    public void Reset()
    {
        if (!IsEdited && _splits.Count == 0 && !TracksEdited && _overlays.Count == 0 && _zooms.Count == 0 && _speeds.Count == 0 && _effects.Count == 0 && _effectRanges.Count == 0)
        {
            return;
        }

        Mutate(() =>
        {
            In = TimeSpan.Zero;
            Out = Duration;
            _splits.Clear();
            _removed.Clear();
            _tracks = _defaultTracks.ToList();
            _overlays = new List<OverlayItem>();
            _zooms = new List<ZoomKey>();
            _speeds = new List<SpeedRange>();
            _effects = new List<AudioEffect>();
            _effectRanges = new List<EffectRange>();
        });
    }

    public bool Undo()
    {
        if (_undo.Count == 0)
        {
            return false;
        }

        Restore(_undo.Pop());
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Für die Vorschau: Wohin springen, wenn die Wiedergabe bei t ist?
    /// Gibt t zurück, wenn t in einem behaltenen Teil liegt, sonst den Anfang des nächsten,
    /// oder null, wenn danach nichts mehr kommt.
    /// </summary>
    public TimeSpan? NextPlayable(TimeSpan t)
    {
        foreach (var range in KeptRanges)
        {
            if (t < range.Start)
            {
                return range.Start;
            }

            if (t < range.End)
            {
                return t;
            }
        }

        return null;
    }

    public ClipEditState ToState() => Snapshot();

    public void Load(ClipEditState state)
    {
        Restore(Media.ClipLength.ExtendToEnd(state, Duration));
        _undo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool CanSplit(TimeSpan t)
    {
        var segment = SegmentAt(t);
        return segment != null && t - segment.Start >= MinSegment && segment.End - t >= MinSegment;
    }

    private void SplitCore(TimeSpan t)
    {
        var inheritsRemoved = _removed.Contains(RegionStart(t));
        _splits.Add(t);
        _splits.Sort();
        if (inheritsRemoved)
        {
            _removed.Add(t);
        }
    }

    /// <summary>
    /// "Entfernt" hängt an Bereichen zwischen Schnittpunkten (unabhängig von Anfang/Ende).
    /// Schlüssel ist der Schnittpunkt links davon, ganz vorne 0. So bleibt die Markierung
    /// erhalten, wenn Anfang oder Ende verschoben werden.
    /// </summary>
    private TimeSpan RegionStart(TimeSpan t)
    {
        var result = TimeSpan.Zero;
        foreach (var split in _splits)
        {
            if (split > t)
            {
                break;
            }

            result = split;
        }

        return result;
    }

    private ClipEditState Snapshot() => new()
    {
        In = In.TotalSeconds,
        Out = Out.TotalSeconds,
        Length = Duration.TotalSeconds,
        Splits = _splits.Select(s => s.TotalSeconds).ToList(),
        Removed = _removed.Select(s => s.TotalSeconds).OrderBy(s => s).ToList(),
        Tracks = TracksEdited
            ? _tracks.Select(t => new TrackEditState
            {
                Index = t.Index,
                Enabled = t.Enabled,
                Volume = t.Volume,
                Muted = t.Muted.Select(r => new[] { r.Start.TotalSeconds, r.End.TotalSeconds }).ToList(),
                Ducked = t.Ducked.Select(d => new[] { d.Range.Start.TotalSeconds, d.Range.End.TotalSeconds, d.Db, d.FadeIn, d.FadeOut }).ToList(),
            }).ToList()
            : null,
        Overlays = _overlays.Count > 0 ? _overlays.Select(o => o.Clone()).ToList() : null,
        Zooms = _zooms.Count > 0 ? _zooms.Select(z => z.Clone()).ToList() : null,
        Speeds = _speeds.Count > 0
            ? _speeds.Select(s => new[] { s.Range.Start.TotalSeconds, s.Range.End.TotalSeconds, s.Speed, s.RampIn, s.RampOut, s.Smooth ? 1 : 0 }).ToList()
            : null,
        Effects = _effects.Count > 0 ? _effects.Select(e => e.Clone()).ToList() : null,
        EffectRanges = _effectRanges.Count > 0 ? _effectRanges.Select(r => r.Clone()).ToList() : null,
    };

    private void Restore(ClipEditState state)
    {
        In = Clamp(TimeSpan.FromSeconds(state.In));
        Out = state.Out <= 0 ? Duration : Clamp(TimeSpan.FromSeconds(state.Out));
        // Sekunden als Kommazahl runden minimal: Ohne das galt der Clip nach „Rückgängig“ manchmal weiter als geschnitten.
        if ((Duration - Out).Duration() < TimeSpan.FromMilliseconds(1))
        {
            Out = Duration;
        }

        if (Out - In < MinSegment)
        {
            In = TimeSpan.Zero;
            Out = Duration;
        }

        _splits.Clear();
        _splits.AddRange(state.Splits.Select(TimeSpan.FromSeconds).Where(s => s > TimeSpan.Zero && s < Duration).Distinct().OrderBy(s => s));
        _removed.Clear();
        foreach (var r in state.Removed.Select(TimeSpan.FromSeconds))
        {
            _removed.Add(r);
        }

        _overlays = (state.Overlays ?? new List<OverlayItem>())
            .Where(o => o != null)
            .OrderBy(o => o.Z)
            .Select(o =>
            {
                var copy = o.Clone();
                copy.Normalize(Duration.TotalSeconds);
                return copy;
            })
            .GroupBy(o => o.Id)
            .Select(g => g.First())
            .ToList();
        Renumber();

        _zooms = (state.Zooms ?? new List<ZoomKey>())
            .Where(z => z != null)
            .Select(z =>
            {
                var copy = z.Clone();
                copy.Normalize(Duration.TotalSeconds);
                return copy;
            })
            .GroupBy(z => z.Id)
            .Select(g => g.First())
            .OrderBy(z => z.Time)
            .ToList();

        var speeds = new List<SpeedRange>();
        foreach (var d in (state.Speeds ?? new List<double[]>()).Where(d => d is { Length: >= 3 } && double.IsFinite(d[2])))
        {
            var range = Ordered(Clamp(TimeSpan.FromSeconds(d[0])), Clamp(TimeSpan.FromSeconds(d[1])));
            if (range.Duration < MinSegment)
            {
                continue;
            }

            var item = SpeedRange.Create(
                range,
                d[2],
                d.Length >= 4 ? d[3] : SpeedRange.RampSeconds,
                d.Length >= 5 ? d[4] : SpeedRange.RampSeconds,
                d.Length >= 6 && d[5] > 0);
            if (Math.Abs(item.Speed - 1) > 0.001)
            {
                speeds = CutOut(speeds, range);
                speeds.Add(item);
            }
        }

        _speeds = speeds.OrderBy(s => s.Range.Start).ToList();
        foreach (var overlay in _overlays)
        {
            SoundTiming.Fit(overlay, _speeds, Duration.TotalSeconds);
        }

        var end = Duration.TotalSeconds;
        _effectRanges = (state.EffectRanges ?? new List<EffectRange>())
            .Where(r => r != null && r.Track >= 0 && !string.IsNullOrEmpty(r.Id) && double.IsFinite(r.Start) && double.IsFinite(r.End))
            .Select(r =>
            {
                var copy = r.Clone();
                copy.Start = Math.Clamp(Math.Min(r.Start, r.End), 0, end);
                copy.End = Math.Clamp(Math.Max(r.Start, r.End), 0, end);
                return copy;
            })
            .Where(r => r.End - r.Start >= MinSegment.TotalSeconds - 1e-6)
            .GroupBy(r => r.Id)
            .Select(g => g.First())
            .ToList();

        var rangeIds = _effectRanges.Select(r => r.Id).ToHashSet();
        _effects = (state.Effects ?? new List<AudioEffect>())
            .Where(e => e != null && !string.IsNullOrWhiteSpace(e.Path) && e.Track >= AudioEffect.AllTracks)
            .Where(e => e.RangeId == null || rangeIds.Contains(e.RangeId))
            .Select(e => e.Clone())
            .GroupBy(e => e.Id)
            .Select(g => g.First())
            .ToList();

        _tracks = _defaultTracks.ToList();
        foreach (var saved in state.Tracks ?? new List<TrackEditState>())
        {
            if (saved.Index < 0 || saved.Index >= _tracks.Count)
            {
                continue;
            }

            var muted = new List<TimeRange>();
            foreach (var pair in saved.Muted.Where(p => p is { Length: 2 }))
            {
                var range = new TimeRange(Clamp(TimeSpan.FromSeconds(pair[0])), Clamp(TimeSpan.FromSeconds(pair[1])));
                muted = RangeSet.Add(muted, range);
            }

            var ducked = new List<DuckRange>();
            foreach (var d in (saved.Ducked ?? new List<double[]>()).Where(d => d is { Length: >= 3 } && double.IsFinite(d[2])))
            {
                var range = Ordered(Clamp(TimeSpan.FromSeconds(d[0])), Clamp(TimeSpan.FromSeconds(d[1])));
                if (range.Duration >= MinSegment)
                {
                    var duck = d.Length >= 5
                        ? DuckRange.Create(range, d[2], d[3], d[4])
                        : DuckRange.Create(range, d[2]);
                    if (duck.Db != 0)
                    {
                        ducked = AddDuck(ducked, duck);
                    }
                }
            }

            _tracks[saved.Index] = new TrackEdit(saved.Index, saved.Enabled, Math.Clamp(saved.Volume, 0, TrackEdit.MaxVolume), muted) { Ducked = ducked };
        }
    }

    private TrackEdit? TrackAt(int index) => index >= 0 && index < _tracks.Count ? _tracks[index] : null;

    /// <summary>Vergleicht Spuren inhaltlich (die Listen der stummen Stellen sind eigene Objekte).</summary>
    private sealed class TrackComparer : IEqualityComparer<TrackEdit>
    {
        public static readonly TrackComparer Instance = new();

        public bool Equals(TrackEdit? x, TrackEdit? y) => x is not null && y is not null && x.SameAs(y);

        public int GetHashCode(TrackEdit obj) => obj.Index;
    }

    private void Apply(Action change, bool recordUndo)
    {
        if (recordUndo)
        {
            Mutate(change);
        }
        else
        {
            change();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private TimeRange Ordered(TimeSpan a, TimeSpan b) =>
        a < b ? new TimeRange(Clamp(a), Clamp(b)) : new TimeRange(Clamp(b), Clamp(a));

    private void Mutate(Action change)
    {
        _undo.Push(Snapshot());
        change();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private TimeSpan Clamp(TimeSpan t) =>
        t < TimeSpan.Zero ? TimeSpan.Zero : t > Duration ? Duration : t;
}
