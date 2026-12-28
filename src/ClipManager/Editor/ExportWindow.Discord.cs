using System.IO;
using System.Windows;
using ClipManager.Core;
using ClipManager.Core.Discord;

namespace ClipManager.Editor;

/// <summary>Fertigen Clip direkt in einen Discord-Channel senden (Fenster „In Discord senden“ und „Direkt senden an“ nach dem Export).</summary>
public partial class ExportWindow
{
    private readonly bool _discord;
    private bool _prepared;
    private bool _closing;

    // Extra verkleinerte Fassung fürs Senden, wenn der fertige Clip für den Channel zu groß war
    private string? _smallerPath;
    private (DiscordChannel Channel, DiscordWebhook Webhook, DiscordMessage Message)? _sent;

    private static string SendLabel(DiscordChannel? channel) =>
        channel == null ? Tr("Erst einen Channel hinzufügen", "Add a channel first") : Tr($"An {channel.Label} senden", $"Send to {channel.Label}");

    private void UpdateSendButton()
    {
        SendButton.IsEnabled = DoneSend.Selected != null;
        SendButton.Content = SendLabel(DoneSend.Selected);
        SendErrorText.Visibility = Visibility.Collapsed;
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (DoneSend.Selected is not { } channel)
        {
            return;
        }

        // Zu groß für diesen Server (z.B. in voller Qualität exportiert): erst passend machen.
        var ready = new[] { _outputPath, _smallerPath }.FirstOrDefault(path =>
            path != null && File.Exists(path) && new FileInfo(path).Length <= channel.ExportLimitMb * 1024L * 1024);
        if (ready != null)
        {
            await SendAsync(channel, DoneSend.Text, ready);
        }
        else
        {
            await ExportAndSendAsync(DoneSend);
        }
    }

    private async Task ExportAndSendAsync(DiscordPanel panel)
    {
        if (panel.Selected is not { } channel)
        {
            return;
        }

        // Gleich übernehmen: Klappt etwas nicht, stehen Channel und Nachricht unter „Fertig!“ noch da.
        var text = panel.Text;
        DoneSend.Text = text;
        DoneSend.Select(channel);

        var done = (Path: _outputPath, Title: DoneTitle.Text, Text: DoneText.Text, Name: FileNameText.Text);
        var fits = await RunExportAsync(channel.ExportLimitMb);
        var path = _outputPath;
        if (done.Path != null && path != done.Path)
        {
            // Es gab schon einen fertigen Clip: Der bleibt der zum Speichern und Ersetzen, die kleine Fassung ist nur zum Senden da.
            _smallerPath = path;
            (_outputPath, DoneTitle.Text, DoneText.Text, FileNameText.Text) = done;
            if (!fits && !_closing)
            {
                ShowSendError(Tr($"Der Clip ist zu lang für {channel.Label} (max. {channel.ExportLimitMb} MB). Kürzer schneiden hilft.",
                    $"The clip is too long for {channel.Label} (max. {channel.ExportLimitMb} MB). Cutting it shorter helps."));
            }
        }

        if (fits && !_closing)
        {
            await SendAsync(channel, text, path!);
        }
    }

    private async Task SendAsync(DiscordChannel channel, string text, string path)
    {
        if (DiscordChannels.WebhookOf(channel) is not { } webhook)
        {
            ShowSendError(Tr($"Der Link zu {channel.Label} lässt sich nicht mehr lesen. Rechtsklick auf den Channel, „Bearbeiten“ und den Link neu eintragen.",
                $"The link to {channel.Label} can't be read anymore. Right-click the channel, “Edit”, and enter the link again."));
            return;
        }

        StopPreview();
        SetupPanel.Visibility = DonePanel.Visibility = SentPanel.Visibility = Visibility.Collapsed;
        SendErrorText.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressBarControl.Value = 0;
        ProgressText.Text = Tr($"Lade hoch in {channel.Label} …", $"Uploading to {channel.Label} …");
        using var cts = new CancellationTokenSource();
        _cts = cts;
        var uploaded = false;
        var progress = new Progress<double>(f =>
        {
            uploaded = f >= 0.99;
            ProgressBarControl.Value = f;
            ProgressText.Text = f < 0.99 ? Tr($"Lade hoch in {channel.Label} … {Math.Round(f * 100)} %",
                $"Uploading to {channel.Label} … {Math.Round(f * 100)}%") : Tr("Discord verarbeitet den Clip …",
                "Discord is processing the clip …");
        });
        try
        {
            var title = Path.GetFileNameWithoutExtension(_clip.Path);
            var post = new DiscordPost(path, text, title, channel.Forum, DiscordChannels.SenderName, DiscordChannels.SenderPicture);
            var result = await DiscordChannels.Sender.SendAsync(webhook, post, progress, cts.Token);
            channel.Forum = result.Forum;
            DiscordChannels.Remember(channel);
            _sent = (channel, webhook, result.Message);
            ShowSent(channel);
        }
        catch (OperationCanceledException)
        {
            ShowSendError(uploaded
                ? Tr("Abgebrochen, aber der Clip war schon hochgeladen. Schau kurz im Channel nach, ob er angekommen ist.",
                    "Canceled, but the clip was already uploaded. Check the channel to see if it arrived.")
                : Tr("Abgebrochen.", "Canceled."));
        }
        catch (DiscordException ex)
        {
            ShowSendError(ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error("Senden an Discord fehlgeschlagen", ex);
            ShowSendError(Tr("Das Senden hat nicht geklappt.", "Sending didn't work."));
        }
        finally
        {
            _cts = null;
        }
    }

    private void ShowSent(DiscordChannel channel)
    {
        ProgressPanel.Visibility = Visibility.Collapsed;
        DoneSend.Text = string.Empty;
        SentTitle.Text = Tr($"✓ Ist in {channel.Label}", $"✓ It's in {channel.Label}");
        SentOpenButton.Visibility = _sent?.Message.Link(channel.GuildId) != null ? Visibility.Visible : Visibility.Collapsed;
        SentDeleteButton.Visibility = Visibility.Visible;
        SentDeleteButton.IsEnabled = true;
        SentPanel.Visibility = Visibility.Visible;
        if (_discord)
        {
            SentMoreButton.Visibility = Visibility.Visible;
        }
        else
        {
            ShowDone();
        }
    }

    private void ShowSendError(string text)
    {
        ProgressPanel.Visibility = SetupPanel.Visibility = Visibility.Collapsed;
        ShowDone();
        SendErrorText.Text = text;
        SendErrorText.Visibility = Visibility.Visible;
    }

    private void SentClose_Click(object sender, RoutedEventArgs e) => Close();

    private void SentMore_Click(object sender, RoutedEventArgs e)
    {
        SentMoreButton.Visibility = Visibility.Collapsed;
        ShowDone();
    }

    private void SentOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_sent is { } sent && sent.Message.Link(sent.Channel.GuildId) is { } link)
        {
            DiscordChannels.Open(link);
        }
    }

    private async void SentDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_sent is not { } sent)
        {
            return;
        }

        SentDeleteButton.IsEnabled = false;
        try
        {
            await DiscordChannels.Sender.DeleteAsync(sent.Webhook, sent.Message);
            _sent = null;
            SentTitle.Text = Tr($"Aus {sent.Channel.Label} gelöscht", $"Deleted from {sent.Channel.Label}");
            SentDeleteButton.Visibility = SentOpenButton.Visibility = Visibility.Collapsed;
        }
        catch (DiscordException ex)
        {
            SentDeleteButton.IsEnabled = true;
            await Dialogs.ErrorAsync(ex.Message);
        }
    }
}
