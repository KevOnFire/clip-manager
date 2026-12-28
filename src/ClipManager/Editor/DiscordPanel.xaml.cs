using System.Windows;
using System.Windows.Controls;
using ClipManager.Core.Discord;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ClipManager.Editor;

/// <summary>Channel auswählen (kleine Knöpfe) und Nachricht dazu schreiben. Senden macht das Fenster drumherum.</summary>
public partial class DiscordPanel : UserControl
{
    public DiscordPanel()
    {
        InitializeComponent();
        Selected = DiscordChannels.Preferred;
        Rebuild();
    }

    /// <summary>Anderer Channel gewählt, hinzugefügt oder geändert.</summary>
    public event EventHandler? SelectionChanged;

    public DiscordChannel? Selected { get; private set; }

    public string Text
    {
        get => MessageBox.Text;
        set => MessageBox.Text = value;
    }

    public void Select(DiscordChannel? channel)
    {
        Selected = channel;
        Rebuild();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Rebuild()
    {
        Chips.Children.Clear();
        foreach (var channel in DiscordChannels.All)
        {
            var server = channel.Server.Length > 0 ? channel.Server + " · " : string.Empty;
            var chip = Chip(channel.Label, channel == Selected ? "ChipButtonActive" : "ChipButton", Tr($"{server}max. {channel.ExportLimitMb} MB",
                $"{server}max. {channel.ExportLimitMb} MB"));
            chip.Click += (_, _) => Select(channel);
            chip.ContextMenu = Menu(channel);
            Chips.Children.Add(chip);
        }

        var add = Chip("+ Channel", "ChipButtonAdd", Tr("Channel hinzufügen", "Add channel"));
        add.Click += (_, _) =>
        {
            if (DiscordChannels.Add(Window.GetWindow(this)) is { } added)
            {
                Select(added);
            }
        };
        Chips.Children.Add(add);

        var empty = DiscordChannels.All.Count == 0;
        EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        MessageBox.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private Button Chip(string text, string style, string tip) => new()
    {
        Content = new TextBlock { Text = text, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis },
        Style = (Style)FindResource(style),
        Margin = new Thickness(0, 0, 6, 8),
        ToolTip = tip,
    };

    private ContextMenu Menu(DiscordChannel channel)
    {
        var edit = new MenuItem { Header = Tr("Bearbeiten …", "Edit …") };
        edit.Click += (_, _) =>
        {
            if (DiscordChannels.Edit(channel, Window.GetWindow(this)) != null)
            {
                Select(channel);
            }
        };
        var remove = new MenuItem { Header = Tr("Entfernen", "Remove") };
        remove.Click += async (_, _) =>
        {
            if (await DiscordChannels.RemoveAsync(channel))
            {
                Select(channel == Selected ? DiscordChannels.Preferred : Selected);
            }
        };
        return new ContextMenu { Items = { edit, remove } };
    }
}
