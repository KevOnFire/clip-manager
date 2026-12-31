namespace ClipManager.Core.Export;

/// <summary>Ein fertig exportierter Clip im Zwischenspeicher.</summary>
/// <param name="LimitMb">Größe, für die er gerechnet wurde (null = volle Qualität).</param>
/// <param name="Fits">False, wenn er trotz allem größer geworden ist als das Limit.</param>
/// <param name="Details">Auflösung und Bitrate zum Anzeigen.</param>
/// <param name="Separate">Die Tonspuren sind einzeln drin (null = alles in einer Spur).</param>
public sealed record FinishedExport(string Path, double? LimitMb, long Bytes, bool Fits, string Details, SeparateAudio? Separate = null)
{
    /// <summary>Andere Programme spielen nur Spur 1: Klingt der Clip dort wie das Ergebnis?</summary>
    public bool PlaysEverywhere => Separate is not { MixFirst: false };
}

/// <summary>
/// Merkt sich im Export-Fenster alle schon fertigen Fassungen des Clips, damit nichts zweimal gerechnet wird
/// (Kev, 28.12.2026: „warum exportiert er nochmal“).
/// </summary>
public sealed class FinishedExports(Func<string, bool>? exists = null)
{
    private readonly Func<string, bool> _exists = exists ?? File.Exists;
    private readonly List<FinishedExport> _all = [];

    public void Add(FinishedExport export) => _all.Add(export);

    /// <summary>
    /// Fassung für genau diese Größe (null = volle Qualität). Ist die volle Qualität schon klein genug, reicht sie auch
    /// für ein Limit.
    /// </summary>
    public FinishedExport? ForSize(double? limitMb)
    {
        var full = Last(e => e.LimitMb == null && e.PlaysEverywhere);
        return limitMb is not { } limit || (full != null && full.Bytes <= Bytes(limit)) ? full : Last(e => e.LimitMb == limit);
    }

    /// <summary>Volle Qualität zum Speichern: mit einzelnen Tonspuren, wenn es welche zu trennen gibt.</summary>
    public FinishedExport? ForKeeping(bool separate) => Last(e => e.LimitMb == null && (e.Separate != null) == separate);

    /// <summary>Beste (größte) Fassung, die unter diese Grenze passt.</summary>
    public FinishedExport? Best(long maxBytes) =>
        _all.Where(e => e.PlaysEverywhere && e.Bytes <= maxBytes && _exists(e.Path)).MaxBy(e => e.Bytes);

    public static long Bytes(double mb) => (long)(mb * 1024 * 1024);

    private FinishedExport? Last(Func<FinishedExport, bool> match) => _all.LastOrDefault(e => match(e) && _exists(e.Path));
}
