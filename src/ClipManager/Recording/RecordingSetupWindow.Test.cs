using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using ClipManager.Core;
using ClipManager.Core.Library;
using ClipManager.Core.Media;
using ClipManager.Core.Recording;

namespace ClipManager.Recording;

// Letzter Schritt: zeigen, dass die Aufnahme läuft, und einen Test-Clip machen
public partial class RecordingSetupWindow
{
    private const int TestSeconds = 6;

    /// <summary>Leiser als etwa −50 dB hört man nichts mehr.</summary>
    private const float Audible = 0.003f;

    private RecorderLink? _link;
    private CancellationTokenSource? _testing;
    private bool _closeAfterTest;
    private DateTime _startedAt;
    private string? _testClip;

    private void StartTest()
    {
        DoneTitle.Text = Tr("Clippy nimmt jetzt auf", "Clippy is recording now");
        DoneHint.Text = (OwnRecorder.Config!.Hotkeys.Clip is { Key.Length: > 0 } key ? Tr($"Drück im Spiel {key.Text}, dann hast du einen Clip. ",
            $"Press {key.Text} in the game and you have a clip. ") : "")
            + Tr("Dieses Fenster und Clippy selbst brauchst du dafür nicht offen zu lassen.",
                "You don't need to keep this window or Clippy itself open for that.") + (Hint is null ? "" : "\n" + Hint);
        SummaryBox.Visibility = Visibility.Collapsed;
        TestPanel.Visibility = Visibility.Visible;
        TestText.Text = Tr("Dauert ein paar Sekunden und nimmt dabei kurz deinen Desktop auf. Red währenddessen, dann siehst du gleich, ob dein Mikro drauf ist.",
            "Takes a few seconds and briefly records your desktop. Talk while it runs, then you'll see right away if your mic is in it.");
        if (OwnRecorder.Link is null)
        {
            _link = new RecorderLink();
            OwnRecorder.Link = _link;
            _link.Start();
        }

        _startedAt = DateTime.UtcNow;
        _stateTimer.Start();
        ShowState();
    }

    private void ShowState()
    {
        var status = OwnRecorder.Status();
        var late = DateTime.UtcNow - _startedAt > TimeSpan.FromSeconds(25);
        (StateDot.Fill, StateText.Text) = status.State switch
        {
            "capturing" or "ending" => (Green, status.Headline),
            "idle" when !status.NoPicture => (Green, Tr("Bereit. Sobald du ein Spiel startest, geht es von selbst los.",
                "Ready. As soon as you start a game, it begins by itself.")),
            "obs" => (Yellow, Tr("OBS läuft gerade. Solange überlässt Clippy ihm das Spiel. Mach OBS zu, dann geht es hier los.",
                "OBS is running. Until it's closed, Clippy leaves the game to it. Close OBS and it starts here.")),
            "paused" => (Yellow, Tr("Pausiert. Weiter geht es mit einem Rechtsklick auf das Symbol neben der Uhr.",
                "Paused. To continue, right-click the icon next to the clock.")),
            "failed" => (Red, status.Error.Length > 0 ? status.Error : Tr("Die Aufnahme geht gerade nicht. Clippy versucht es gleich nochmal.",
                "Recording doesn't work right now. Clippy will try again in a moment.")),
            "closed" when late => (Red, Tr("Die Aufnahme startet nicht. Vielleicht hat ein Virenscanner sie gestoppt. Mehr dazu steht unter Einstellungen → Aufnahme.",
                "The recording won't start. Maybe an antivirus stopped it. There's more about it under Settings → Recording.")),
            _ => (Yellow, Tr("Aufnahme startet …", "Recording is starting …")),
        };
        TestButton.IsEnabled = _testing is null && status.State is "capturing" or "ending" or "idle" && OwnRecorder.Link is { IsConnected: true };
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_testing is not null)
        {
            return;
        }

        _testing = new CancellationTokenSource();
        var stop = _testing.Token;
        var clicked = DateTimeOffset.UtcNow;
        var testing = false;
        ResultPanel.Visibility = Visibility.Collapsed;
        TestButton.IsEnabled = false;
        try
        {
            if (OwnRecorder.Status().State != "capturing")
            {
                // Ohne Spiel gäbe es nichts aufzunehmen, deshalb nur für den Test den Desktop. Geht Clippy dabei zu, hört das von selbst auf
                testing = true;
                if (OwnRecorder.Link is not { } recorder || await recorder.AskAsync("test", new JsonObject { ["on"] = true }) is null)
                {
                    throw new IOException(Tr("Die Aufnahme antwortet gerade nicht.", "The recording isn't responding right now."));
                }
            }

            await WaitAsync(60, status =>
            {
                if (status.State != "capturing" || status.Since is not { } since)
                {
                    TestText.Text = Tr("Gleich geht es los …", "Starting in a moment …");
                    return false;
                }

                // Lief sie schon vorher, zählt erst die Zeit ab dem Klick
                var left = TestSeconds - (int)(DateTimeOffset.UtcNow - (since > clicked ? since : clicked)).TotalSeconds;
                TestText.Text = left > 0 ? Tr($"Aufnahme läuft, sag mal was … {left}", $"Recording, say something … {left}") : Tr("Clip wird gespeichert …", "Saving clip …");
                return left <= 0 && status.CanSave;
            }, stop);

            var before = OwnRecorder.Status();
            if (OwnRecorder.Link is not { } link || !await link.SendAsync("clip"))
            {
                throw new IOException(Tr("Die Verbindung zur Aufnahme ist weg.", "The connection to the recording is lost."));
            }

            var saved = await WaitAsync(30, s => !s.Saving && (s.LastClip, s.LastClipAt, s.LastClipError) != (before.LastClip, before.LastClipAt, before.LastClipError), stop);
            if (saved.LastClipError.Length > 0)
            {
                throw new IOException(saved.LastClipError);
            }

            TestText.Text = Tr("Clip wird geprüft …", "Checking clip …");
            await ShowResultAsync(saved.LastClip, stop);
        }
        catch (OperationCanceledException)
        {
            TestText.Text = Tr("Abgebrochen.", "Canceled.");
        }
        catch (Exception ex)
        {
            Log.Error("Test-Clip", ex);
            TestText.Text = Tr("Der Test-Clip hat nicht geklappt: ", "The test clip didn't work: ") + ex.Message;
        }
        finally
        {
            if (testing && OwnRecorder.Link is { } recorder)
            {
                await recorder.SendAsync("test", new JsonObject { ["on"] = false });
            }

            _testing.Dispose();
            _testing = null;
            ShowState();
            if (_closeAfterTest)
            {
                Close();
            }
        }
    }

    private static async Task<RecordingStatus> WaitAsync(int seconds, Func<RecordingStatus, bool> ready, CancellationToken stop)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end; await Task.Delay(200, stop))
        {
            var status = OwnRecorder.Status();
            if (ready(status))
            {
                return status;
            }

            if (status.State == "failed")
            {
                throw new IOException(status.Error.Length > 0 ? status.Error : Tr("Die Aufnahme geht gerade nicht.",
                    "Recording doesn't work right now."));
            }
        }

        throw new TimeoutException(Tr("Die Aufnahme hat nicht rechtzeitig geantwortet.", "The recording didn't respond in time."));
    }

    /// <summary>Was ist wirklich im Clip? Bild, Größe und ob auf jeder Spur etwas zu hören ist.</summary>
    private async Task ShowResultAsync(string path, CancellationToken stop)
    {
        var file = new FileInfo(path);
        _testClip = path;
        ResultTracks.Children.Clear();
        ResultPanel.Visibility = Visibility.Visible;
        TestText.Text = Tr($"Klappt, der Clip ist da ({Math.Max(1, file.Length / 1_000_000)} MB).",
            $"It works, the clip is there ({Math.Max(1, file.Length / 1_000_000)} MB).");
        if (App.LocateFfmpeg() is not { Ffprobe: { } ffprobe } ffmpeg || await new MediaInfoReader(App.ProcessRunner).ReadAsync(ffprobe, path, stop) is not { } info)
        {
            return;
        }

        var clip = new ClipFile(path, file.DirectoryName!, file.Length, file.LastWriteTimeUtc);
        var waves = await App.AudioTracks.GetOrCreateAsync(ffmpeg.Ffmpeg, clip, info.AudioTracks.Count, stop);
        if (waves is null)
        {
            return;
        }

        var loud = await Task.Run(() => waves.Select(w => Waveform.ReadPeaks(w, 1).Max() > Audible).ToList(), stop);
        var config = OwnRecorder.Config!;
        foreach (var (index, heard) in loud.Index())
        {
            var name = index < config.Audio.Tracks.Count ? config.Audio.Tracks[index].Name : Tr($"Spur {index + 1}", $"Track {index + 1}");
            ResultTracks.Children.Add(TrackChip.Create(index, name, heard ? Tr("✓ Ton da", "✓ Audio found") : Tr("still", "silent")));
        }

        var microphone = config.Sources.FirstOrDefault(s => s.ObsId == RecordingSourceKind.Microphone);
        var own = microphone is null ? [] : Enumerable.Range(1, Math.Max(0, loud.Count - 1)).Where(microphone.IsOn).ToList();
        TestText.Text += own.Count > 0 && !own.Any(t => loud[t])
            ? Tr(" Auf deinem Mikro war aber nichts zu hören. Hast du geredet? Sonst schau unter Einstellungen → Aufnahme nach.",
                " But nothing was heard on your mic. Did you talk? Otherwise have a look under Settings → Recording.")
            : Tr(" „Still“ heißt nur, dass dort gerade nichts lief.", " “Silent” only means that nothing was playing there.");
    }

    private void ShowClip_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(_testClip))
        {
            ShellFiles.OpenWithDefaultApp(_testClip);
        }
    }

    private async void DeleteClip_Click(object sender, RoutedEventArgs e)
    {
        if (_testClip is not { } path)
        {
            return;
        }

        try
        {
            await ShellFiles.MoveToRecycleBinWithRetryAsync(path);
            ResultPanel.Visibility = Visibility.Collapsed;
            TestText.Text = Tr("Der Test-Clip liegt im Papierkorb.", "The test clip is in the Recycle Bin.");
        }
        catch (Exception ex)
        {
            Log.Error("Test-Clip löschen", ex);
            TestText.Text = Tr("Der Test-Clip ließ sich nicht löschen: ", "The test clip couldn't be deleted: ") + ex.Message;
        }
    }
}
