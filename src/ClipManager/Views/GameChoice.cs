using Wpf.Ui.Controls;

namespace ClipManager.Views;

/// <summary>
/// Eintrag in der Spiel-Auswahl der Bibliothek (ersetzt „Alle Ordner“): Alle Spiele, ein Spiel, „Nicht erkannt“,
/// darunter (bei mehreren Clip-Ordnern) die Ordner. Überschriften sind nicht wählbar.
/// </summary>
public sealed record GameChoice(string Label, string? Game = null, string? Folder = null, int? Count = null, bool IsHeader = false, bool IsCurrent = false)
{
    /// <summary>Icon des Spiels (nur, wenn Spiel-Icons an sind).</summary>
    public GameIcon? Icon { get; init; }

    /// <summary>Symbol für Einträge ohne Spiel (Alle Spiele, Nicht erkannt, Ordner).</summary>
    public SymbolRegular Symbol { get; init; }

    public bool HasIcon => Icon != null;

    public bool HasSymbol => Symbol != SymbolRegular.Empty;

    public string CountText => Count is { } n ? n.ToString() : string.Empty;

    public bool IsSelectable => !IsHeader;

    /// <summary>Gleiche Auswahl (für das Wiederherstellen nach dem Neuladen der Liste).</summary>
    public bool SameAs(GameChoice? other) =>
        other != null && !IsHeader && !other.IsHeader
        && string.Equals(Game, other.Game, StringComparison.Ordinal)
        && string.Equals(Folder, other.Folder, StringComparison.OrdinalIgnoreCase);
}
