namespace ClipManager.Core.Editing;

/// <summary>
/// Die Schere: Stelle zum Rausschneiden wählen, entweder in einem Zug ziehen oder Anfang und Ende anklicken.
/// Ein zweiter Klick auf (fast) dieselbe Stelle zählt nicht, der Anfang bleibt dann stehen.
/// </summary>
public sealed class ScissorCut
{
    private bool _fresh;

    /// <summary>Anfang ist gesetzt, das Ende fehlt noch.</summary>
    public TimeSpan? First { get; private set; }

    /// <summary>Maustaste gedrückt.</summary>
    public void Press(TimeSpan at)
    {
        _fresh = First == null;
        First ??= at;
    }

    /// <summary>Maustaste losgelassen. Gibt die Stelle zurück, wenn sie fertig gewählt ist.</summary>
    public TimeRange? Release(TimeSpan at, bool dragged)
    {
        if (First is not { } first || (_fresh && !dragged) || (at - first).Duration() < EditTimeline.MinSegment)
        {
            return null;
        }

        First = null;
        return first < at ? new TimeRange(first, at) : new TimeRange(at, first);
    }

    public void Reset() => First = null;
}
