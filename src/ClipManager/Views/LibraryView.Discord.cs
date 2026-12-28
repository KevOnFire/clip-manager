using System.Windows;
using System.Windows.Controls;
using ClipManager.Core;
using ClipManager.Core.Discord;
using ClipManager.Core.Editing;
using ClipManager.Core.Library;
using ClipManager.Core.Media;
using ClipManager.Core.Share;
using ClipManager.Editor;

namespace ClipManager.Views;

/// <summary>Rechtsklick auf einen Clip → „In Discord senden“ oder „Link erstellen“, ohne ihn erst im Editor zu öffnen.</summary>
public partial class LibraryView
{
    private void MenuDiscord_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender) || sender is not MenuItem parent || TileOf(sender) is not { } tile)
        {
            return;
        }

        parent.Items.Clear();
        foreach (var channel in DiscordChannels.All)
        {
            var item = new MenuItem
            {
                // Als TextBlock, sonst verschluckt das Menü Unterstriche im Namen
                Header = new TextBlock { Text = channel.Server.Length > 0 ? $"{channel.Label} ({channel.Server})" : channel.Label },
            };
            item.Click += async (_, _) => await SendToDiscordAsync(tile, channel);
            parent.Items.Add(item);
        }

        if (parent.Items.Count > 0)
        {
            parent.Items.Add(new Separator());
        }

        var add = new MenuItem { Header = Tr("Channel hinzufügen …", "Add channel …"), Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Add24 } };
        add.Click += async (_, _) =>
        {
            if (DiscordChannels.Add(Window.GetWindow(this)) is { } added)
            {
                DiscordChannels.Remember(added);
                await SendToDiscordAsync(tile, null);
            }
        };
        parent.Items.Add(add);
    }

    /// <summary>Rechtsklick → „Link erstellen“: Klick auf die Dauer lädt den Clip gleich hoch.</summary>
    private void MenuLink_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender) || sender is not MenuItem parent || TileOf(sender) is not { } tile)
        {
            return;
        }

        parent.Items.Clear();
        foreach (var hours in ClipUploader.Hours)
        {
            var item = new MenuItem { Header = ClipUploader.Label(hours), IsEnabled = ClipUploader.IsAvailable(hours) };
            if (!item.IsEnabled)
            {
                item.ToolTip = ClipUploader.UnavailableText;
                ToolTipService.SetShowOnDisabled(item, true);
            }

            item.Click += async (_, _) => await OpenSendWindowAsync(tile, (clip, info, timeline) =>
                new ExportWindow(clip, info, timeline, ExportWay.Link, editor: null, linkHours: hours));
            parent.Items.Add(item);
        }
    }

    /// <summary>Link dazugekommen oder weg: Symbole auf den Kacheln anpassen.</summary>
    private void OnLinksChanged(object? sender, EventArgs e)
    {
        foreach (var tile in PageTiles)
        {
            tile.HasLink = SharedLinks.For(tile.Clip.Path) != null;
        }
    }

    /// <summary>Klick auf das Link-Symbol der Kachel kopiert den Link.</summary>
    private async void TileLink_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is not { } tile)
        {
            return;
        }

        if (SharedLinks.For(tile.Clip.Path) is not { } link)
        {
            tile.HasLink = false; // gerade abgelaufen
            return;
        }

        tile.LinkText = SharedLinks.Copy(link) ? Tr("Kopiert ✓", "Copied ✓") : Tr("Nochmal klicken", "Click again");
        await Task.Delay(TimeSpan.FromSeconds(2));
        tile.LinkText = null;
    }

    /// <summary>Clip mit seinen gespeicherten Schnitten senden. Ohne Channel öffnet sich nur das Fenster zum Auswählen.</summary>
    private Task SendToDiscordAsync(ClipTileViewModel tile, DiscordChannel? channel) =>
        OpenSendWindowAsync(tile, (clip, info, timeline) =>
            new ExportWindow(clip, info, timeline, ExportWay.Discord, editor: null, sendTo: channel));

    private async Task OpenSendWindowAsync(ClipTileViewModel tile, Func<ClipFile, MediaInfo, EditTimeline, ExportWindow> create)
    {
        try
        {
            var clip = tile.Clip;
            var info = tile.Info;
            if (info == null && App.LocateFfmpeg()?.Ffprobe is { } ffprobe)
            {
                info = await new MediaInfoReader(App.ProcessRunner).ReadAsync(ffprobe, clip.Path);
            }

            if (info == null || info.Duration <= TimeSpan.Zero)
            {
                await Dialogs.ErrorAsync(Tr("Die Länge des Clips konnte nicht ermittelt werden.", "The length of the clip couldn't be determined."));
                return;
            }

            var timeline = new EditTimeline(info.Duration);
            timeline.InitTracks(info.AudioTracks.Count, App.Settings.EnabledTracksFor(info.AudioTracks.Count));
            if (App.Db.GetEdit(clip.Path) is { } saved)
            {
                timeline.Load(saved);
            }

            StopPreviews();
            var window = create(clip, info, timeline);
            window.Owner = Window.GetWindow(this);
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            Log.Error($"\"{tile.Clip.Path}\" konnte nicht gesendet werden", ex);
            await Dialogs.ErrorAsync(Tr($"Der Clip konnte nicht gesendet werden: {ex.Message}", $"The clip couldn't be sent: {ex.Message}"));
        }
    }
}
