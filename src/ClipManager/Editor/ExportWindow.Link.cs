using System.IO;
using ClipManager.Core;
using ClipManager.Core.Export;
using ClipManager.Core.Share;

namespace ClipManager.Editor;

/// <summary>„Link“: Clip hochladen und einen Link bekommen (auch per Rechtsklick in der Bibliothek).</summary>
public partial class ExportWindow
{
    /// <summary>Erst volle Qualität. Ist die schon fertig und zu groß für den Anbieter, passend dafür.</summary>
    private double? LinkLimitMb =>
        _finished.ForSize(null) is { } full && full.Bytes > ClipUploader.MaxBytes(LinkPanel.Hours) ? ClipUploader.ExportLimitMb(LinkPanel.Hours) : null;

    private async Task CreateLinkAsync()
    {
        if (_cts != null || _closing || !_prepared)
        {
            return;
        }

        LinkPanel.ShowChoose(); // falls der Hinweis offen war
        var hours = LinkPanel.Hours;

        // Ein schon fertiger Clip geht so hoch, wie er ist, ohne ihn nochmal zu rechnen (Kev, 28.12.2026).
        var export = Ready ?? await ExportAsync(LinkLimitMb);
        if (export is { LimitMb: null } && export.Bytes > ClipUploader.MaxBytes(hours) && !_closing)
        {
            export = await ExportAsync(ClipUploader.ExportLimitMb(hours));
        }

        if (export == null || _closing)
        {
            return;
        }

        HideStatus();
        if (export.Bytes > ClipUploader.MaxBytes(hours))
        {
            LinkPanel.ShowChoose(Tr("Der Clip ist zu lang für den Upload. Kürzer schneiden hilft.", "The clip is too long to upload. Try trimming it."));
            return;
        }

        var ct = BeginBusy(Tr("Lade hoch …", "Uploading …"));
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
            var url = await Task.Run(() => SharedLinks.Uploader.UploadAsync(export.Path, hours, progress, ct));

            // Auch merken, wenn das Fenster inzwischen zu ist: Der Clip ist online.
            var link = SharedLinks.Add(url, Path.GetFileNameWithoutExtension(_clip.Path), export.Bytes, hours);
            EndBusy();
            if (!_closing)
            {
                LinkPanel.ShowResult(link);
            }
        }
        catch (OperationCanceledException)
        {
            Fail(uploaded
                ? Tr("Abgebrochen. Der Clip kann trotzdem schon online sein, aber ohne den Link findet ihn niemand.", "Cancelled. The clip may already be online, but nobody can find it without the link.")
                : Tr("Abgebrochen.", "Cancelled."));
        }
        catch (UploadException ex)
        {
            Fail(ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error($"Hochladen fehlgeschlagen ({ex.GetType().Name})");
            Fail(Tr("Das Hochladen hat nicht geklappt.", "The upload didn't work."));
        }

        void Fail(string text)
        {
            EndBusy();
            LinkPanel.ShowChoose(text);
        }
    }
}
