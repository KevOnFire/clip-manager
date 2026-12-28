using System.Windows;
using System.Windows.Controls;
using ClipManager.Core.Updates;
using UiMessageBox = Wpf.Ui.Controls.MessageBox;
using UiMessageBoxResult = Wpf.Ui.Controls.MessageBoxResult;

namespace ClipManager;

/// <summary>Kleine Dialoge im Look des Programms.</summary>
internal static class Dialogs
{
    public static async Task<bool> ConfirmAsync(string title, string text, string primaryButton)
    {
        var box = new UiMessageBox
        {
            Title = title,
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            PrimaryButtonText = primaryButton,
            CloseButtonText = Tr("Abbrechen", "Cancel"),
            IsSecondaryButtonEnabled = false,
        };
        return await box.ShowDialogAsync() == UiMessageBoxResult.Primary;
    }

    /// <summary>Zwei Antworten zur Wahl: true = erste, false = zweite, null = abgebrochen.</summary>
    public static async Task<bool?> AskAsync(string title, string text, string first, string second)
    {
        var box = new UiMessageBox
        {
            Title = title,
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            PrimaryButtonText = first,
            SecondaryButtonText = second,
            CloseButtonText = Tr("Abbrechen", "Cancel"),
        };
        return await box.ShowDialogAsync() switch
        {
            UiMessageBoxResult.Primary => true,
            UiMessageBoxResult.Secondary => false,
            _ => null,
        };
    }

    public static async Task InfoAsync(string title, string text)
    {
        var box = new UiMessageBox
        {
            Title = title,
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            CloseButtonText = "OK",
            IsPrimaryButtonEnabled = false,
            IsSecondaryButtonEnabled = false,
        };
        await box.ShowDialogAsync();
    }

    public static async Task ErrorAsync(string text)
    {
        var box = new UiMessageBox
        {
            Title = Tr("Das hat nicht geklappt", "That didn't work"),
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            CloseButtonText = "OK",
            IsPrimaryButtonEnabled = false,
            IsSecondaryButtonEnabled = false,
        };
        await box.ShowDialogAsync();
    }

    /// <summary>Fragt nach einem Text. Gibt null zurück, wenn abgebrochen wurde.</summary>
    public static async Task<string?> PromptAsync(string title, string label, string initialText, string primaryButton)
    {
        var input = new TextBox { Text = initialText, MinWidth = 380 };
        input.Loaded += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };

        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap, MaxWidth = 380 });
        panel.Children.Add(input);

        var box = new UiMessageBox
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = primaryButton,
            CloseButtonText = Tr("Abbrechen", "Cancel"),
            IsSecondaryButtonEnabled = false,
        };
        return await box.ShowDialogAsync() == UiMessageBoxResult.Primary ? input.Text : null;
    }

    /// <summary>Zeigt Changelog-Einträge (neueste zuerst) in einem scrollbaren Dialog.</summary>
    public static async Task ShowChangelogAsync(string title, IReadOnlyList<ChangelogEntry> entries)
    {
        var panel = new StackPanel();
        if (entries.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = AppUpdater.LastError ?? Tr("Keine Einträge gefunden. Bist du online?",
                "No entries found. Are you online?"), TextWrapping = TextWrapping.Wrap });
        }

        foreach (var entry in entries)
        {
            var header = $"Version {entry.Version.ToString(3)}{(entry.IsBeta ? $" (Beta{(entry.Prs is { } prs ? " " + prs : "")})" : "")}";
            if (entry.Date is { } date)
            {
                header += Tr($"  ·  {date.ToLocalTime():dd.MM.yyyy}", $"  ·  {date.ToLocalTime().ToString("dd MMM yyyy", Translation.Culture)}");
            }

            panel.Children.Add(new TextBlock
            {
                Text = header,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, panel.Children.Count == 0 ? 0 : 18, 0, 6),
            });

            var lines = entry.Lines.Count > 0 ? entry.Lines : new[] { Tr("Kleine Verbesserungen.", "Small improvements.") };
            foreach (var line in lines)
            {
                var bullet = line.StartsWith("• ", StringComparison.Ordinal);
                panel.Children.Add(new TextBlock
                {
                    Text = line,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(bullet ? 8 : 0, 2, 0, 2),
                    Opacity = bullet ? 0.9 : 1,
                });
            }
        }

        var box = new UiMessageBox
        {
            Title = title,
            Content = new ScrollViewer
            {
                Content = panel,
                MaxHeight = 460,
                // Feste Breite, die sicher in den Dialog passt (480 wurde rechts abgeschnitten)
                Width = 440,
                // Ohne waagerechtes Scrollen bekommen die Zeilen die echte Breite und brechen um, statt abgeschnitten zu werden
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(0, 0, 12, 0),
            },
            CloseButtonText = Tr("Schließen", "Close"),
            IsPrimaryButtonEnabled = false,
            IsSecondaryButtonEnabled = false,
        };
        await box.ShowDialogAsync();
    }
}
