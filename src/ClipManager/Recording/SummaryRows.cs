using System.Windows;
using System.Windows.Controls;

namespace ClipManager.Recording;

/// <summary>Zusammenfassung am Ende einer Einrichtung: links blass, worum es geht, rechts die Wahl.</summary>
public sealed class SummaryRows : Grid
{
    public SummaryRows()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        ColumnDefinitions.Add(new ColumnDefinition());
    }

    public void Clear()
    {
        Children.Clear();
        RowDefinitions.Clear();
    }

    public void Add(string label, string value)
    {
        var row = RowDefinitions.Count;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var (column, text, brush) in new[] { (0, label, "TextFillColorSecondaryBrush"), (1, value, "TextFillColorPrimaryBrush") })
        {
            var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 12, 4) };
            block.SetResourceReference(TextBlock.ForegroundProperty, brush);
            SetRow(block, row);
            SetColumn(block, column);
            Children.Add(block);
        }
    }
}
