using System.IO;
using System.Windows;
using System.Windows.Controls;
using ClipManager.Core;
using ClipManager.Core.Export;
using ClipManager.Core.Share;

namespace ClipManager.Editor;

/// <summary>Clip hochladen und einen Link bekommen: Knopf „Link erstellen“ nach dem Export und Rechtsklick in der Bibliothek.</summary>
public partial class ExportWindow
{
    private const double PreviewHeight = 240;
    private const double SmallPreviewHeight = 130;

    // Aus der Bibliothek: Das Fenster zeigt nur „Link erstellen“, kein „Fertig!“ mit Speichern und Senden.
    private readonly bool _linkOnly;

    // Extra für den Link fertig gemachter Clip in voller Qualität und die Grenze, für die er gerechnet wurde (null = keine)
    private string? _linkPath;
    private bool _exportIsFull;

    private void SetupLink(int? hours)
    {
        LinkPanel.StartRequested += async (_, _) => await CreateLinkAsync();
        if (hours is not { } value)
        {
            return;
        }

        Title = Bar.Title = Tr("Link erstellen", "Create link");
        SetupPanel.Visibility = Visibility.Collapsed;
        DonePanel.Children.Remove(LinkPanel);
        LinkHost.Child = LinkPanel;
        LinkHost.Visibility = LinkPanel.Visibility = Visibility.Visible;
        LinkPanel.Margin = new Thickness(0);
        LinkPanel.SelectHours(value);
    }

    /// <summary>Größen an den Qualitäts-Knöpfen auffrischen.</summary>
    private void UpdateLinkSizes()
    {
        var plan = Exporter.FullQualityPlan(_info?.Height ?? 1080, _info?.Fps ?? 60);
        var full = Tr("höchstens ca. ", "up to approx. ") + SharedLinks.SizeText((plan.VideoKbps + plan.AudioKbps) * 128d * _outputDuration.TotalSeconds);
        var exported = _outputPath != null && !_exportIsFull && File.Exists(_outputPath) ? SharedLinks.SizeText(new FileInfo(_outputPath).Length) : null;
        LinkPanel.SetSizes(exported, full);
    }

    private void Link_Click(object sender, RoutedEventArgs e) => OpenLinkPanel(LinkPanel.Visibility != Visibility.Visible);

    private void OpenLinkPanel(bool open)
    {
        if (open && LinkPanel.Visibility != Visibility.Visible)
        {
            LinkPanel.ShowChoose();
        }

        // Vorschau solange kleiner, sonst wird das Fenster höher als ein normaler Bildschirm.
        LinkPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PreviewGrid.Height = open ? SmallPreviewHeight : PreviewHeight;
        UpdateLinkSizes();
    }

    private async Task CreateLinkAsync()
    {
        if (_cts != null || _closing)
        {
            return;
        }

        LinkPanel.ShowChoose(); // falls der Hinweis offen war
        var hours = LinkPanel.Hours;
        var maxBytes = ClipUploader.MaxBytes(hours);
        var path = LinkPanel.FullQuality && !_exportIsFull ? _linkPath : _outputPath;
        if (path == null || !File.Exists(path))
        {
            path = await ExportForLinkAsync(null);
        }

        if (path != null && !_closing && new FileInfo(path).Length > maxBytes)
        {
            // Zu groß für den Anbieter: nochmal mit fester Grenze rechnen.
            path = await ExportForLinkAsync(ClipUploader.ExportLimitMb(hours));
        }

        if (path != null && !_closing)
        {
            await UploadLinkAsync(path, hours);
        }
    }

    /// <summary>Clip nur für den Link fertig machen, der schon exportierte bleibt der zum Speichern. Null = hat nicht geklappt oder abgebrochen.</summary>
    private async Task<string?> ExportForLinkAsync(double? limitMb)
    {
        var done = (Path: _outputPath, Title: DoneTitle.Text, Text: DoneText.Text, Name: FileNameText.Text);
        var fits = await RunExportAsync(limitMb, extra: true);
        var path = _outputPath;
        (_outputPath, DoneTitle.Text, DoneText.Text, FileNameText.Text) = done;
        if (!fits)
        {
            if (path != done.Path && !_closing)
            {
                ShowLinkError(Tr("Der Clip ist zu lang für den Upload. Kürzer schneiden hilft.", "The clip is too long to upload. Try trimming it."));
            }

            return null;
        }

        // Eine verkleinerte Fassung nicht merken: Mit einer anderen Dauer darf der Clip vielleicht größer sein.
        if (limitMb == null)
        {
            _linkPath = path;
        }

        return path;
    }

    private async Task UploadLinkAsync(string path, int hours)
    {
        StopPreview();
        SetupPanel.Visibility = DonePanel.Visibility = SentPanel.Visibility = LinkHost.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressBarControl.Value = 0;
        ProgressText.Text = Tr("Lade hoch …", "Uploading …");
        using var cts = new CancellationTokenSource();
        _cts = cts;
        var uploaded = false;
        var progress = new Progress<double>(f =>
        {
            uploaded = f >= 0.99;
            ProgressBarControl.Value = f;
            ProgressText.Text = f < 0.99
                ? Tr($"Lade hoch … {Math.Round(f * 100)} %", $"Uploading … {Math.Round(f * 100)}%")
                : Tr("Gleich fertig, Catbox macht den Link …", "Almost done, Catbox is creating the link …");
        });
        try
        {
            var bytes = new FileInfo(path).Length;
            var url = await Task.Run(() => SharedLinks.Uploader.UploadAsync(path, hours, progress, cts.Token));

            // Auch merken, wenn das Fenster inzwischen zu ist: Der Clip ist online.
            var link = SharedLinks.Add(url, Path.GetFileNameWithoutExtension(_clip.Path), bytes, hours);
            if (!_closing)
            {
                ShowLinkPanel();
                LinkPanel.ShowResult(link);
            }
        }
        catch (OperationCanceledException)
        {
            ShowLinkError(uploaded
                ? Tr("Abgebrochen. Der Clip kann trotzdem schon online sein, aber ohne den Link findet ihn niemand.", "Cancelled. The clip may already be online, but nobody can find it without the link.")
                : Tr("Abgebrochen.", "Cancelled."));
        }
        catch (UploadException ex)
        {
            ShowLinkError(ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error($"Hochladen fehlgeschlagen ({ex.GetType().Name})");
            ShowLinkError(Tr("Das Hochladen hat nicht geklappt.", "The upload didn't work."));
        }
        finally
        {
            _cts = null;
        }
    }

    private void ShowLinkPanel()
    {
        ProgressPanel.Visibility = Visibility.Collapsed;
        if (_linkOnly)
        {
            LinkHost.Visibility = Visibility.Visible;
        }
        else
        {
            ShowDone();
            OpenLinkPanel(true);
        }
    }

    private void ShowLinkError(string text)
    {
        if (!_closing)
        {
            ShowLinkPanel();
            LinkPanel.ShowChoose(text);
        }
    }
}
