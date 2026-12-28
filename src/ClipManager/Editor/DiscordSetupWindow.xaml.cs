using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClipManager.Core.Discord;
using Wpf.Ui.Controls;

namespace ClipManager.Editor;

/// <summary>
/// Discord-Channel einrichten: Webhook-Link holen (ein gerade kopierter wird von selbst übernommen), prüfen, Namen geben.
/// Der Link ist danach nur verdeckt zu sehen, falls gerade jemand zuschaut oder gestreamt wird.
/// </summary>
public partial class DiscordSetupWindow : FluentWindow
{
    private static readonly Brush Good = new SolidColorBrush(Color.FromRgb(0x4C, 0xD0, 0x7D));
    private static readonly Brush Bad = new SolidColorBrush(Color.FromRgb(0xFF, 0x9A, 0x90));

    private readonly DiscordChannel? _existing;
    private readonly CancellationTokenSource _cts = new();
    private DiscordWebhook? _webhook;
    private DiscordWebhookInfo? _info;
    private string? _rejected;
    private bool _settingText;
    private int _check;

    public DiscordSetupWindow(DiscordChannel? existing)
    {
        InitializeComponent();
        _existing = existing;
        var limits = new List<LimitItem>
        {
            new(DiscordChannel.NormalLimitMb, Tr("Gar nicht oder Level 1 (max. 20 MB)", "None or level 1 (max. 20 MB)")),
            new(DiscordChannel.BoostLevel2LimitMb, "Level 2 (max. 50 MB)"),
            new(DiscordChannel.BoostLevel3LimitMb, "Level 3 (max. 100 MB)"),
        };
        LimitCombo.ItemsSource = limits;
        LimitCombo.DisplayMemberPath = nameof(LimitItem.Label);
        LimitCombo.SelectedIndex = Math.Max(0, limits.FindIndex(l => l.Mb == existing?.LimitMb));
        if (existing != null)
        {
            Title = Bar.Title = Tr("Channel bearbeiten", "Edit channel");
            HelpPanel.Visibility = Visibility.Collapsed;
            LinkLabel.Text = Tr("Neuer Link (nur wenn der alte nicht mehr geht)", "New link (only if the old one stopped working)");
            LinkBox.PlaceholderText = string.Empty;
            NameBox.Text = existing.Name;
            ServerBox.Text = existing.Server;
            DetailsPanel.Visibility = Visibility.Visible;
        }

        UpdateSave();
        Activated += (_, _) => TryClipboard(clicked: false);
        Closed += (_, _) => _cts.Cancel();
    }

    /// <summary>Der gespeicherte Channel (nach „Speichern“).</summary>
    public DiscordChannel? Channel { get; private set; }

    private void Paste_Click(object sender, RoutedEventArgs e) => TryClipboard(clicked: true);

    /// <summary>Nimmt einen kopierten Webhook-Link. Alles andere aus der Zwischenablage wird nicht angefasst.</summary>
    private void TryClipboard(bool clicked)
    {
        // Beim Bearbeiten nur auf Klick, sonst landete ein noch kopierter Link beim falschen Channel.
        if (!clicked && (_webhook != null || _existing != null))
        {
            return;
        }

        string text;
        try
        {
            text = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
        }
        catch (Exception ex) when (ex is ExternalException or OutOfMemoryException)
        {
            text = string.Empty; // gerade von einem anderen Programm belegt
        }

        if (DiscordWebhook.TryParse(text, out var webhook))
        {
            if (clicked || (webhook.Url != _rejected && !IsKnown(webhook)))
            {
                _ = UseAsync(webhook);
            }
        }
        else if (clicked)
        {
            ShowStatus(Tr("In der Zwischenablage ist kein Webhook-Link. Kopier ihn in Discord mit „Webhook-URL kopieren“.",
                "There's no webhook link in the clipboard. Copy it in Discord with “Copy Webhook URL”."), Bad);
        }
    }

    private static bool IsKnown(DiscordWebhook webhook) =>
        DiscordChannels.All.Any(c => DiscordChannels.WebhookOf(c)?.Url == webhook.Url);

    private void LinkBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_settingText)
        {
            return;
        }

        // Von Hand eingefügt oder getippt
        _webhook = null;
        _info = null;
        _check++;
        if (DiscordWebhook.TryParse(LinkBox.Text, out var webhook))
        {
            _ = UseAsync(webhook);
        }
        else if (LinkBox.Text.Trim().Length > 0)
        {
            ShowStatus(Tr("Das ist noch kein Webhook-Link. Er fängt mit https://discord.com/api/webhooks/ an.",
                "That's not a webhook link yet. It starts with https://discord.com/api/webhooks/."), Bad);
        }
        else
        {
            StatusText.Visibility = Visibility.Collapsed;
        }

        UpdateSave();
    }

    private async Task UseAsync(DiscordWebhook webhook)
    {
        var check = ++_check;
        _webhook = null;
        _info = null;
        _settingText = true;
        LinkBox.Text = $"https://discord.com/api/webhooks/{webhook.Id}/••••••••";
        _settingText = false;
        UpdateSave();

        if (DiscordChannels.All.FirstOrDefault(c => c != _existing && DiscordChannels.WebhookOf(c)?.Url == webhook.Url) is { } same)
        {
            ShowStatus(Tr($"Diesen Link hast du schon als {same.Label} eingerichtet.", $"You've already set up this link as {same.Label}."), Bad);
            return;
        }

        ShowStatus(Tr("Prüfe den Link …", "Checking the link …"), (Brush)FindResource("TextFillColorSecondaryBrush"));
        try
        {
            var info = await DiscordChannels.Sender.CheckAsync(webhook, _cts.Token);
            if (check != _check)
            {
                return;
            }

            _webhook = webhook;
            _info = info;
            ShowStatus(Tr("✓ Link funktioniert", "✓ Link works"), Good);
            DetailsPanel.Visibility = Visibility.Visible;
            HelpPanel.Visibility = Visibility.Collapsed;
            NameBox.Focus();
        }
        catch (DiscordException ex) when (check == _check)
        {
            _rejected = webhook.Url;
            ShowStatus(ex.Message, Bad);
        }
        catch (Exception ex) when (ex is DiscordException or OperationCanceledException)
        {
            // Inzwischen anderer Link oder Fenster zu
        }

        UpdateSave();
    }

    private void ShowStatus(string text, Brush color)
    {
        StatusText.Text = text;
        StatusText.Foreground = color;
        StatusText.Visibility = Visibility.Visible;
    }

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateSave();

    private void UpdateSave() =>
        SaveButton.IsEnabled = NameBox.Text.Trim().TrimStart('#').Trim().Length > 0
            && (_webhook != null || (_existing != null && LinkBox.Text.Trim().Length == 0));

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var channel = _existing ?? new DiscordChannel();
        if (_webhook != null)
        {
            DiscordChannels.SetWebhook(channel, _webhook);
            channel.GuildId = _info?.GuildId;
            channel.Forum = false;
        }

        channel.Name = DiscordChannel.CleanName(NameBox.Text);
        channel.Server = ServerBox.Text.Trim();
        channel.LimitMb = (LimitCombo.SelectedItem as LimitItem)?.Mb ?? DiscordChannel.NormalLimitMb;
        if (_existing == null)
        {
            App.Settings.DiscordChannels.Add(channel);
        }

        DiscordChannels.Save();
        Channel = channel;
        DialogResult = true;
    }

    private sealed record LimitItem(int Mb, string Label);
}
