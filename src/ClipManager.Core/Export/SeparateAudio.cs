using ClipManager.Core.Editing;

namespace ClipManager.Core.Export;

/// <summary>Eine einzelne Tonspur im fertigen Clip.</summary>
/// <param name="Edit">Spur im Original samt Lautstärke, stummen und leiseren Stellen.</param>
/// <param name="Title">Name der Spur aus der Datei (null = keiner).</param>
/// <param name="Silent">Im Editor bewusst ausgeschaltet: die Spur bleibt an ihrem Platz, ist aber stumm.</param>
/// <param name="Premixed">Ton mit VST-Plugins als WAV ab dem Sprungpunkt (null = direkt aus dem Clip).</param>
public sealed record AudioStem(TrackEdit Edit, string? Title, bool Silent, string? Premixed = null);

/// <summary>
/// Clip in voller Qualität speichern, ohne die Tonspuren zu einer zu verschmelzen (Kev, 31.12.2026). Jede Spur behält ihre
/// Nummer, denn daran hängen Name, Farbe und An/Aus. Spur 1 ist wie bei OBS der Mix und wird neu gemischt, damit andere
/// Programme (die spielen nur Spur 1) genau das Ergebnis abspielen. Eigene Sounds bekommen eine zusätzliche Spur am Ende.
/// </summary>
/// <param name="MixFirst">Spur 1 = neuer Mix. False: Spur 1 war im Editor an, ist also selbst eine Spur und bleibt sie.</param>
public sealed record SeparateAudio(bool MixFirst, string? MixTitle, IReadOnlyList<AudioStem> Stems, bool SoundTrack)
{
    public int Count => (MixFirst ? 1 : 0) + Stems.Count + (SoundTrack ? 1 : 0);

    /// <param name="defaultOn">Spuren, die beim Öffnen von selbst an sind.</param>
    /// <returns>Null, wenn es nichts zu trennen gibt (höchstens eine Spur, oder gar nichts zu hören).</returns>
    public static SeparateAudio? Plan(IReadOnlyList<TrackEdit> tracks, IReadOnlyList<int> defaultOn, bool hasSounds, Func<int, string?>? title = null)
    {
        var anyAudible = tracks.Any(IsAudible);
        if (tracks.Count < 2 || (!anyAudible && !hasSounds))
        {
            return null;
        }

        var mixFirst = !IsAudible(tracks[0]);
        var stems = tracks
            .Skip(mixFirst ? 1 : 0)
            // Ausgeschaltet, obwohl sonst an = soll weg. Von Haus aus aus (z. B. Musik) = bleibt einfach, wie sie ist.
            .Select(t => new AudioStem(t, title?.Invoke(t.Index), !IsAudible(t) && (t.Enabled || defaultOn.Contains(t.Index))))
            .ToList();
        return new SeparateAudio(mixFirst, title?.Invoke(0), stems, hasSounds);
    }

    /// <summary>
    /// Welche Spuren im neuen Clip an sein müssen, damit er in Clippy klingt wie das Ergebnis. Null = genau die, die beim
    /// Öffnen sowieso an sind.
    /// </summary>
    /// <param name="defaultOn">Spuren, die bei einem Clip mit <see cref="Count"/> Spuren von selbst an sind.</param>
    public IReadOnlyList<int>? EnabledAfterwards(IReadOnlyList<int> defaultOn)
    {
        var heard = Stems.Where(s => IsAudible(s.Edit)).Select(s => s.Edit.Index).ToList();
        if (SoundTrack)
        {
            heard.Add(Count - 1);
        }

        // Stumme Spuren, die an sind, stören nicht
        var silent = Stems.Where(s => s.Silent).Select(s => s.Edit.Index);
        return heard.All(defaultOn.Contains) && defaultOn.All(i => heard.Contains(i) || silent.Contains(i)) ? null : heard;
    }

    private static bool IsAudible(TrackEdit track) => track.Enabled && track.Volume > 0;
}
