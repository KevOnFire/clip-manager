using System.IO;
using System.Windows;
using System.Windows.Controls;
using ClipManager.Core;
using ClipManager.Core.Discord;
using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Settings;
using Microsoft.Win32;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;

namespace ClipManager.Editor;

/// <summary>„Lokal“: auf eine Größe komprimieren, dann rausziehen, kopieren, speichern oder das Original ersetzen.</summary>
public partial class ExportWindow
{
    private SizeChoice[] _sizes = [];
    private SizeChoice _size = null!;
    private string? _savedPath;

    private double? LocalLimitMb => _size.Tier is { } tier ? App.Settings.LimitFor(tier) : null;

    private void SetupSizes(bool full)
    {
        var s = App.Settings;
        _sizes =
        [
            new(DiscordTier.Free, Tr($"Ohne Nitro · {s.LimitFor(DiscordTier.Free)} MB", $"No Nitro · {s.LimitFor(DiscordTier.Free)} MB"),
                Tr($"Discord ohne Nitro (max. {s.LimitFor(DiscordTier.Free)} MB)", $"Discord without Nitro (max. {s.LimitFor(DiscordTier.Free)} MB)")),
            new(DiscordTier.NitroBasic, $"Nitro Basic · {s.LimitFor(DiscordTier.NitroBasic)} MB",
                $"Discord Nitro Basic (max. {s.LimitFor(DiscordTier.NitroBasic)} MB)"),
            new(DiscordTier.Nitro, $"Nitro · {s.LimitFor(DiscordTier.Nitro)} MB", $"Discord Nitro (max. {s.LimitFor(DiscordTier.Nitro)} MB)"),
            new(null, Tr("Volle Qualität", "Full quality"), Tr("Volle Qualität (ohne Größenlimit)", "Full quality (no size limit)")),
        ];
        _size = full ? _sizes[3] : _sizes[s.ExportTargetIndex()];
        RebuildSizes();
        SizeCombo.ItemsSource = _sizes;
        SizeCombo.SelectedItem = _size;
    }

    private void SizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SizeCombo.SelectedItem is not SizeChoice size || size == _size)
        {
            return;
        }

        _size = size;
        HideStatus();
        UpdateView();
    }

    /// <summary>Größe gewählt: rechnen (falls es die Fassung noch nicht gibt), dann den fertigen Clip zum Rausziehen zeigen.</summary>
    private async void SizeStart_Click(object sender, RoutedEventArgs e)
    {
        HideStatus();
        if (await LocalExportAsync() == null)
        {
            return; // abgebrochen oder fehlgeschlagen: die Frage nach der Größe steht wieder da
        }

        _askSize = false;
        UpdateView();
    }

    private void OtherSize_Click(object sender, RoutedEventArgs e)
    {
        _askSize = true;
        HideStatus();
        UpdateView();
    }

    private void RebuildSizes()
    {
        SizeChips.Children.Clear();
        foreach (var size in _sizes)
        {
            var chip = new Button
            {
                Content = size.Label,
                Style = (Style)FindResource(size == _size ? "ChipButtonActive" : "ChipButton"),
                Margin = new Thickness(0, 0, 6, 8),
            };
            chip.Click += (_, _) =>
            {
                _size = size;
                HideStatus();
                RebuildSizes();
                UpdateView();
            };
            SizeChips.Children.Add(chip);
        }
    }

    private void UpdateLocal(FinishedExport? ready)
    {
        LocalButtons.IsEnabled = SizeStartButton.IsEnabled = _prepared;
        SizeStartButton.Content = ready != null ? Tr("Weiter", "Next") : Tr("Exportieren", "Export");

        // Kam die Größe schon als eigener Schritt, reicht hier der Weg zurück.
        SizeChips.Visibility = Show(!_startsWithSize);
        OtherSizeButton.Visibility = Show(_startsWithSize);
        LocalHint.Text = ready != null
            ? Tr("Fass das Video oben an und zieh es in Discord, den Explorer oder WhatsApp Web.",
                "Grab the video above and drag it into Discord, Explorer or WhatsApp Web.")
            : LocalLimitMb is { } limit
                ? Tr($"Clippy macht den Clip kleiner als {limit:0} MB. Danach kannst du ihn oben direkt rausziehen.",
                    $"Clippy makes the clip smaller than {limit:0} MB. Then you can drag it right out of the video above.")
                : Tr("Ohne Größenlimit, so gut wie das Original. Danach kannst du ihn oben direkt rausziehen.",
                    "No size limit, as good as the original. Then you can drag it right out of the video above.");
        if (LocalLimitMb == null && _separate != null)
        {
            LocalHint.Text += Tr(" Die Tonspuren bleiben beim Speichern einzeln.", " The audio tracks stay separate when you save.");
        }

        LocalMainButton.Content = ready != null ? Tr("Kopieren (in Discord Strg+V)", "Copy (Ctrl+V in Discord)")
            : LocalLimitMb is { } mb ? Tr($"Auf {mb:0} MB komprimieren", $"Compress to {mb:0} MB")
            : Tr("In voller Qualität exportieren", "Export in full quality");
        LocalMainButton.Icon = new SymbolIcon(ready != null ? SymbolRegular.Copy24 : SymbolRegular.ArrowExportUp24);
        ShowInExplorerButton.Visibility = Show(_savedPath != null);
    }

    /// <summary>Fassung in der gewählten Größe, wird nur gerechnet, wenn es sie noch nicht gibt.</summary>
    /// <param name="keep">Zum Speichern oder Ersetzen: volle Qualität behält dann immer alle Tonspuren.</param>
    private async Task<FinishedExport?> LocalExportAsync(bool keep = false)
    {
        keep &= LocalLimitMb == null;
        if ((keep ? _finished.ForKeeping(_separate != null) : _finished.ForSize(LocalLimitMb)) is { } ready)
        {
            return ready;
        }

        // Größe für das nächste Mal merken („Speichern unter …“ im Editor ist immer volle Qualität)
        if (!_saveMode && !_quickReplace)
        {
            App.Settings.RememberExportTarget(_size.Tier);
            App.SaveSettings();
        }

        var export = await ExportAsync(LocalLimitMb, keep);
        return _closing ? null : export;
    }

    private async void LocalMain_Click(object sender, RoutedEventArgs e)
    {
        if (_finished.ForSize(LocalLimitMb) is not { } ready)
        {
            if (await LocalExportAsync() is { Fits: true } export)
            {
                ShowStatus(Tr($"✓ Fertig, {SizeText(export.Bytes)}", $"✓ Done, {SizeText(export.Bytes)}"));
            }

            return;
        }

        if (await ClipboardFiles.SetFileAsync(ready.Path))
        {
            ShowStatus(Tr("✓ Kopiert. In Discord einfach Strg+V drücken.", "✓ Copied. Just press Ctrl+V in Discord."));
        }
        else
        {
            ShowStatus(Tr("Kopieren hat nicht geklappt, ein anderes Programm benutzt gerade die Zwischenablage. Versuch es nochmal oder zieh den Clip raus.",
                "Copying didn't work, another program is using the clipboard right now. Try again or drag the clip out."), warning: true);
        }
    }

    private async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            FileName = Path.GetFileNameWithoutExtension(_clip.Path) + ".mp4",
            InitialDirectory = Directory.Exists(App.ExportFolder) ? App.ExportFolder : Path.GetDirectoryName(_clip.Path),
            Filter = Tr("MP4-Video|*.mp4", "MP4 video|*.mp4"),
            DefaultExt = ".mp4",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        if (string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(_clip.Path), StringComparison.OrdinalIgnoreCase))
        {
            await Dialogs.ErrorAsync(Tr("Um das Original zu überschreiben, nimm bitte \"Original ersetzen\". Dann landet das alte im Papierkorb.",
                "To overwrite the original, please use \"Replace original\". Then the old one goes to the Recycle Bin."));
            return;
        }

        if (await LocalExportAsync(keep: true) is { } export)
        {
            await SaveToAsync(export, dialog.FileName);
        }
    }

    private async void SaveCopy_Click(object sender, RoutedEventArgs e)
    {
        if (await LocalExportAsync(keep: true) is { } export)
        {
            await SaveToAsync(export, ExportCommand.OutputPath(Path.GetDirectoryName(_clip.Path)!, _clip.Path, Tr("Kopie", "Copy")));
        }
    }

    private async Task SaveToAsync(FinishedExport export, string target)
    {
        try
        {
            await Task.Run(() => File.Copy(export.Path, target, overwrite: true));
            _savedPath = target;
            MarkSeen(target);
            SaveTrackState(export, target);
            UpdateView();
            ShowStatus(Tr($"✓ Gespeichert: {target}", $"✓ Saved: {target}"));
        }
        catch (Exception ex)
        {
            Log.Error($"Speichern nach \"{target}\" fehlgeschlagen", ex);
            await Dialogs.ErrorAsync(Tr($"Speichern fehlgeschlagen: {ex.Message}", $"Saving failed: {ex.Message}"));
        }
    }

    private async void Replace_Click(object sender, RoutedEventArgs e)
    {
        var warning = LocalLimitMb != null
            ? Tr("\n\nAchtung: Das ist die verkleinerte Version. Für volle Qualität vorher „Volle Qualität“ auswählen.",
                "\n\nCareful: This is the smaller version. For full quality, choose “Full quality” first.")
            : string.Empty;
        if (!await Dialogs.ConfirmAsync(
            Tr("Original ersetzen?", "Replace original?"),
            Tr($"Das Original kommt in den Papierkorb (dort kannst du es zurückholen) und der geschnittene Clip nimmt seinen Platz ein.{warning}",
                $"The original goes to the Recycle Bin (you can get it back from there) and the cut clip takes its place.{warning}"),
            Tr("Ersetzen", "Replace")))
        {
            return;
        }

        if (await LocalExportAsync(keep: true) is { } export)
        {
            await ReplaceOriginalAsync(export);
        }
    }

    /// <summary>Neuer Clip an den Platz des Originals, das kommt in den Papierkorb. Danach schließt sich das Fenster.</summary>
    private async Task ReplaceOriginalAsync(FinishedExport export)
    {
        if (_replacing)
        {
            return;
        }

        var original = _clip.Path;
        var target = Path.ChangeExtension(original, ".mp4");
        if (!string.Equals(target, original, StringComparison.OrdinalIgnoreCase) && File.Exists(target))
        {
            await Dialogs.ErrorAsync(Tr($"Es gibt schon eine Datei \"{Path.GetFileName(target)}\". Nimm lieber \"Als Kopie speichern\".",
                $"There is already a file \"{Path.GetFileName(target)}\". Better use \"Save as copy\"."));
            return;
        }

        // Erst den neuen Clip komplett daneben legen (Endung, die die Bibliothek nicht anzeigt), dann das Original in den
        // Papierkorb und umbenennen. So gibt es nie einen halben Clip unter dem richtigen Namen.
        var part = target + ".neu";
        _replacing = true;
        LocalOptions.IsEnabled = WayTabs.IsEnabled = false;
        ShowStatus(Tr("Original wird ersetzt …", "Replacing original …"));
        try
        {
            await Task.Run(() =>
            {
                File.Copy(export.Path, part, overwrite: true);

                // Datum behalten: Clips ohne Datum im Namen rutschten sonst in der Bibliothek ganz nach oben
                File.SetLastWriteTimeUtc(part, File.GetLastWriteTimeUtc(original));
            });

            // Der Editor muss die Datei loslassen, sonst kann Windows sie nicht verschieben.
            _editor?.ReleaseClip();
            OriginalReplaced = true;
            await ShellFiles.MoveToRecycleBinWithRetryAsync(original);
            await Task.Run(() => File.Move(part, target, overwrite: false));
            MarkSeen(target);
        }
        catch (Exception ex)
        {
            Log.Error($"Ersetzen von \"{original}\" fehlgeschlagen", ex);
            DeleteFile(part);
            _replacing = false;
            await Dialogs.ErrorAsync(File.Exists(original)
                ? Tr($"Ersetzen hat nicht geklappt: {ex.Message}\n\nDein Original ist unverändert. Der neue Clip liegt noch hier: {export.Path}",
                    $"Replacing didn't work: {ex.Message}\n\nYour original is unchanged. The new clip is still here: {export.Path}")
                : Tr($"Ersetzen hat nicht geklappt: {ex.Message}\n\nDas Original liegt im Papierkorb, dort kannst du es wiederherstellen. Der neue Clip liegt noch hier: {export.Path}",
                    $"Replacing didn't work: {ex.Message}\n\nThe original is in the Recycle Bin, you can restore it there. The new clip is still here: " +
                    $"{export.Path}"));
            if (OriginalReplaced)
            {
                Close();
            }
            else
            {
                LocalOptions.IsEnabled = WayTabs.IsEnabled = true;
                ShowStatus(Tr("Das Original ist unverändert.", "The original is unchanged."), warning: true);
            }

            return;
        }

        try
        {
            // Die Schnitte sind jetzt im Clip drin, also nichts mehr gespeichert lassen.
            App.Db.SaveEdit(original, null);
            if (!string.Equals(target, original, StringComparison.OrdinalIgnoreCase))
            {
                App.Db.MovePath(original, target);
                SharedLinks.MovePath(original, target);
            }

            SaveTrackState(export, target);
            EditorView.NotifyEditsChanged(original);
            ReplacedBy = target;
        }
        catch (Exception ex)
        {
            Log.Error("Datenbank nach dem Ersetzen nicht aktualisiert", ex);
        }

        _replacing = false;
        Close();
    }

    /// <summary>
    /// Sind im neuen Clip andere Spuren an als sonst (z. B. nur der Mix), das für ihn merken. Sonst klänge er beim Öffnen anders
    /// als das Ergebnis.
    /// </summary>
    private void SaveTrackState(FinishedExport export, string path)
    {
        if (export.Separate is not { } separate
            || separate.EnabledAfterwards(App.Settings.EnabledTracksFor(separate.Count)) is not { } enabled)
        {
            return;
        }

        try
        {
            var timeline = new EditTimeline(_outputDuration);
            timeline.InitTracks(separate.Count, App.Settings.EnabledTracksFor(separate.Count));
            for (var i = 0; i < separate.Count; i++)
            {
                timeline.SetTrackEnabled(i, enabled.Contains(i));
            }

            App.Db.SaveEdit(path, timeline.ToState());
            EditorView.NotifyEditsChanged(path);
        }
        catch (Exception ex)
        {
            Log.Error($"Spuren für \"{path}\" konnten nicht gemerkt werden", ex);
        }
    }

    /// <summary>Selbst gespeicherte Dateien nicht als "NEU" in der Bibliothek markieren.</summary>
    private static void MarkSeen(string path)
    {
        try
        {
            App.Db.MarkSeen(new[] { path });
        }
        catch (Exception ex)
        {
            Log.Error($"\"{path}\" konnte nicht als angeschaut gemerkt werden", ex);
        }
    }

    private void ShowInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (_savedPath is { } path)
        {
            ShellFiles.ShowInExplorer(path);
        }
    }

    private sealed record SizeChoice(DiscordTier? Tier, string Label, string LongLabel);
}
