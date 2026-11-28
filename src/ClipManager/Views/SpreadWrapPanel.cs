using System.Windows;
using System.Windows.Controls;
using ClipManager.Core.Library;

namespace ClipManager.Views;

/// <summary>
/// Wie ein WrapPanel für die Clip-Kacheln, aber der freie Platz rechts wird auf die Abstände zwischen den
/// Kacheln verteilt. Beim Größerziehen des Fensters wachsen die Abstände stufenlos, bis eine weitere Kachel passt.
/// </summary>
public sealed class SpreadWrapPanel : Panel
{
    /// <summary>Platz pro Kachel inkl. Abstand (wie TileSlotWidth in der Bibliothek).</summary>
    public double SlotWidth { get; set; } = 312;

    /// <summary>Sichtbare Breite einer Kachel (ohne Rand).</summary>
    public double TileWidth { get; set; } = 296;

    /// <summary>Freier Rand rechts, damit die Bildlaufleiste (liegt über dem Inhalt) keine Kachel verdeckt.</summary>
    public double RightGutter { get; set; } = 18;

    /// <summary>Breite, die für Kacheln genutzt wird (ohne den Rand für die Bildlaufleiste).</summary>
    public static double UsableWidth(double width, double gutter) => Math.Max(0, width - gutter);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? SlotWidth * Math.Max(1, InternalChildren.Count) : availableSize.Width;
        var (columns, _) = LibraryQuery.SpreadColumns(UsableWidth(width, RightGutter), SlotWidth, TileWidth);
        double height = 0, rowHeight = 0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            child.Measure(new Size(SlotWidth, double.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            if ((i + 1) % columns == 0 || i == InternalChildren.Count - 1)
            {
                height += rowHeight;
                rowHeight = 0;
            }
        }

        return new Size(double.IsInfinity(availableSize.Width) ? width : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, step) = LibraryQuery.SpreadColumns(UsableWidth(finalSize.Width, RightGutter), SlotWidth, TileWidth);
        double y = 0;
        for (var rowStart = 0; rowStart < InternalChildren.Count; rowStart += columns)
        {
            var rowEnd = Math.Min(InternalChildren.Count, rowStart + columns);
            double rowHeight = 0;
            for (var i = rowStart; i < rowEnd; i++)
            {
                rowHeight = Math.Max(rowHeight, InternalChildren[i].DesiredSize.Height);
            }

            for (var i = rowStart; i < rowEnd; i++)
            {
                InternalChildren[i].Arrange(new Rect((i - rowStart) * step, y, SlotWidth, rowHeight));
            }

            y += rowHeight;
        }

        return finalSize;
    }
}
