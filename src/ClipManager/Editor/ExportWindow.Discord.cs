using System.IO;
using System.Windows;
using ClipManager.Core;
using ClipManager.Core.Discord;
using ClipManager.Core.Export;

namespace ClipManager.Editor;

/// <summary>„Discord“: Clip passend für den Channel machen und direkt hinschicken.</summary>
public partial class ExportWindow
{
    private (DiscordChannel Channel, DiscordWebhook Webhook, DiscordMessage Message)? _sent;

    private async void Send_Click(object sender, RoutedEventArgs e) => await SendAsync();

    private async Task SendAsync()
    {
        if (_cts != null || SendPanel.Selected is not { } channel)
        {
            return;
        }

        if (DiscordChannels.WebhookOf(channel) is not { } webhook)
        {
            ShowStatus(Tr($"Der Link zu {channel.Label} lässt sich nicht mehr lesen. Rechtsklick auf den Channel, „Bearbeiten“ und den Link neu eintragen.",
                $"The link to {channel.Label} can't be read anymore. Right-click the channel, “Edit”, and enter the link again."), warning: true);
            return;
        }

        // Schon fertig und klein genug für diesen Server: nicht nochmal rechnen.
        var export = Ready ?? _finished.ForSize(channel.ExportLimitMb) ?? await ExportAsync(channel.ExportLimitMb);
        if (export == null || _closing)
        {
            return;
        }

        if (export.Bytes > FinishedExports.Bytes(channel.ExportLimitMb))
        {
            ShowStatus(Tr($"Der Clip ist zu lang für {channel.Label} (max. {channel.ExportLimitMb} MB). Kürzer schneiden hilft.",
                $"The clip is too long for {channel.Label} (max. {channel.ExportLimitMb} MB). Cutting it shorter helps."), warning: true);
            return;
        }

        var ct = BeginBusy(Tr($"Lade hoch in {channel.Label} …", $"Uploading to {channel.Label} …"));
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
            var post = new DiscordPost(export.Path, SendPanel.Text, title, channel.Forum, DiscordChannels.SenderName, DiscordChannels.SenderPicture);
            var result = await DiscordChannels.Sender.SendAsync(webhook, post, progress, ct);
            channel.Forum = result.Forum;
            DiscordChannels.Remember(channel);
            _sent = (channel, webhook, result.Message);
            EndBusy();
            ShowSent(channel);
        }
        catch (OperationCanceledException)
        {
            Fail(uploaded
                ? Tr("Abgebrochen, aber der Clip war schon hochgeladen. Schau kurz im Channel nach, ob er angekommen ist.",
                    "Canceled, but the clip was already uploaded. Check the channel to see if it arrived.")
                : Tr("Abgebrochen.", "Canceled."));
        }
        catch (DiscordException ex)
        {
            Fail(ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error("Senden an Discord fehlgeschlagen", ex);
            Fail(Tr("Das Senden hat nicht geklappt.", "Sending didn't work."));
        }

        void Fail(string text)
        {
            EndBusy();
            ShowStatus(text, warning: true);
        }
    }

    private void ShowSent(DiscordChannel channel)
    {
        SendPanel.Text = string.Empty;
        SentTitle.Text = Tr($"✓ Ist in {channel.Label}", $"✓ It's in {channel.Label}");
        SentOpenButton.Visibility = Show(_sent?.Message.Link(channel.GuildId) != null);
        SentDeleteButton.Visibility = Visibility.Visible;
        SentDeleteButton.IsEnabled = true;
        SentPanel.Visibility = Visibility.Visible;
        UpdateView();
    }

    private void SentClose_Click(object sender, RoutedEventArgs e) => Close();

    private void SentMore_Click(object sender, RoutedEventArgs e)
    {
        SentPanel.Visibility = Visibility.Collapsed;
        UpdateView();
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
