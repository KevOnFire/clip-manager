using System.Windows;
using System.Windows.Controls;

namespace ClipManager.Views;

/// <summary>
/// Stellt seine Kinder nebeneinander (gleich breite Spalten). Reicht der Platz nicht, stehen sie untereinander.
/// Für die Einstellungen: großes Fenster = zwei Spalten, kleines Fenster = eine.
/// </summary>
public sealed class ColumnsPanel : Panel
{
    /// <summary>So breit muss eine Spalte mindestens sein, sonst kommt alles untereinander.</summary>
    public double MinColumnWidth { get; set; } = 430;

    /// <summary>Abstand zwischen den Spalten.</summary>
    public double Gap { get; set; } = 14;

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = Shown();
        if (children.Count == 0)
        {
            return default;
        }

        var endless = double.IsInfinity(availableSize.Width);
        var total = endless ? children.Count * MinColumnWidth + (children.Count - 1) * Gap : availableSize.Width;
        var width = ColumnWidth(total, children.Count, out var sideBySide);
        foreach (var child in children)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
        }

        return new Size(total, sideBySide ? children.Max(c => c.DesiredSize.Height) : children.Sum(c => c.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = Shown();
        var width = ColumnWidth(finalSize.Width, children.Count, out var sideBySide);
        double x = 0, y = 0;
        foreach (var child in children)
        {
            child.Arrange(new Rect(x, y, width, child.DesiredSize.Height));
            if (sideBySide)
            {
                x += width + Gap;
            }
            else
            {
                y += child.DesiredSize.Height;
            }
        }

        return finalSize;
    }

    private List<UIElement> Shown() => InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();

    private double ColumnWidth(double total, int count, out bool sideBySide)
    {
        var width = (total - (count - 1) * Gap) / Math.Max(1, count);
        sideBySide = count > 1 && width >= MinColumnWidth;
        return Math.Max(0, sideBySide ? width : total);
    }
}

/// <summary>Kacheln in gleich breiten Spalten über die ganze Breite: so viele nebeneinander, wie passen.</summary>
public sealed class TilesPanel : Panel
{
    /// <summary>Schmaler wird eine Kachel nicht (inkl. ihres eigenen Abstands).</summary>
    public double MinTileWidth { get; set; } = 190;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? MinTileWidth * Math.Max(1, InternalChildren.Count) : availableSize.Width;
        var columns = Columns(width);
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(width / columns, double.PositiveInfinity));
        }

        return new Size(width, Rows(columns).Sum(r => r.Max(c => c.DesiredSize.Height)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = Columns(finalSize.Width);
        var width = finalSize.Width / columns;
        double y = 0;
        foreach (var row in Rows(columns))
        {
            var height = row.Max(c => c.DesiredSize.Height);
            for (var i = 0; i < row.Length; i++)
            {
                row[i].Arrange(new Rect(i * width, y, width, height));
            }

            y += height;
        }

        return finalSize;
    }

    private int Columns(double width) => Math.Max(1, (int)(width / MinTileWidth));

    private IEnumerable<UIElement[]> Rows(int columns) => InternalChildren.Cast<UIElement>().Chunk(columns);
}
