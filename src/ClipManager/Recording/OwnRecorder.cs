using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using ClipManager.Core;
using ClipManager.Core.Obs;
using ClipManager.Core.Recording;
using ClipManager.ObsSetup;

namespace ClipManager.Recording;

/// <summary>
/// Clippys eigene Aufnahme ohne OBS. Aufnehmen tut ein eigenes kleines Programm (<c>rekorder\ClippyRekorder.exe</c>), das Mini-Programm im
/// Tray startet es und passt darauf auf. Hier: einschalten, Einstellungen speichern, Stand lesen.
/// </summary>
internal static class OwnRecorder
{
    private static readonly string DataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipManager");
    private static readonly DispatcherTimer SaveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private static RecordingConfig? _config;
    private static bool? _isOn;

    static OwnRecorder() => SaveTimer.Tick += (_, _) => Flush();

    /// <summary>Ein- oder ausgeschaltet.</summary>
    public static event Action? Switched;

    public static string ExePath => Path.Combine(App.AppDirectory, "rekorder", "ClippyRekorder.exe");

    /// <summary>Fehlt nur in selbst gebauten Versionen.</summary>
    public static bool IsAvailable => ToastMini.IsAvailable && File.Exists(ExePath);

    /// <summary>Clippy nimmt selbst auf (sonst OBS).</summary>
    public static bool IsOn => _isOn ??= ToastMini.Load().Recording;

    /// <summary>
    /// „Clippy selbst“ ist ausgewählt. Für neue Nutzer gilt das von Anfang an, aufgenommen wird aber erst, wenn sie es eingerichtet haben
    /// (<see cref="IsOn"/>): Ungefragt nimmt Clippy weder Bildschirm noch Mikro auf.
    /// </summary>
    public static bool IsChosen => IsOn || IsAvailable && App.Settings.RecordWithObs == false;

    /// <summary>Merken, wer die Clips macht.</summary>
    public static void Choose(bool obs)
    {
        if (App.Settings.RecordWithObs != obs)
        {
            App.Settings.RecordWithObs = obs;
            App.SaveSettings();
        }
    }

    /// <summary>Einstellungen, null = noch nie eingerichtet. Nach dem Ändern <see cref="Save"/> aufrufen.</summary>
    public static RecordingConfig? Config => _config ??= RecordingConfig.Load(RecordingConfig.DefaultPath);

    public static RecordingStatus Status() => RecordingStatus.Read(Path.Combine(DataFolder, RecordingStatus.FileName), DateTimeOffset.UtcNow);

    /// <summary>Verbindung zur Aufnahme, solange die Seite offen ist.</summary>
    public static RecorderLink? Link { get; set; }

    /// <summary>Speichern und der Aufnahme Bescheid geben. Beim Ziehen an einem Regler nur einmal am Ende.</summary>
    public static void Save()
    {
        SaveTimer.Stop();
        SaveTimer.Start();
    }

    public static void Flush()
    {
        if (!SaveTimer.IsEnabled)
        {
            return;
        }

        SaveTimer.Stop();
        Write();
    }

    private static void Write()
    {
        try
        {
            _config?.Save(RecordingConfig.DefaultPath);
            if (Link is { } link)
            {
                _ = link.SendAsync("reload");
            }
            else if (IsOn)
            {
                _ = ReloadAsync();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Aufnahme-Einstellungen speichern", ex);
        }
    }

    /// <summary>Der Aufnahme Bescheid geben, wenn ihre Seite gar nicht offen ist (Knopf oben in der Bibliothek): kurz verbinden, danach wieder trennen.</summary>
    private static async Task ReloadAsync()
    {
        await using var link = new RecorderLink();
        var there = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        link.Connected += on =>
        {
            if (on)
            {
                there.TrySetResult();
            }
        };
        link.Start();
        try
        {
            await there.Task.WaitAsync(TimeSpan.FromSeconds(6));
            await link.AskAsync("reload");
        }
        catch (TimeoutException)
        {
            // Läuft gerade nicht, beim nächsten Start liest sie die Einstellungen sowieso
            Log.Info("Aufnahme nicht erreichbar, neue Einstellungen gelten ab ihrem nächsten Start");
        }
    }

    /// <summary>Andere Einstellungen nehmen (aus OBS übernommen oder ganz neu).</summary>
    public static void Use(RecordingConfig config)
    {
        SaveTimer.Stop();
        _config = config;
        Write();

        // Namen der Spuren gelten auch im Editor, der Ordner in der Bibliothek
        var settings = App.Settings;
        PassTrackNamesOn();
        if (config.Clip.Folder.Length > 0)
        {
            settings.AddClipFolder(config.Clip.Folder);
        }

        App.SaveSettings();
    }

    public static void PassTrackNamesOn()
    {
        var tracks = OwnRecorder.Config?.Audio.Tracks ?? [];
        App.Settings.TrackNames = tracks.Index().Where(t => t.Item.Name.Length > 0).ToDictionary(t => t.Index, t => t.Item.Name);
    }

    /// <summary>Clippy nimmt ab jetzt auf.</summary>
    /// <param name="clipSound">Leer = kein Ton, null = wie zuletzt.</param>
    /// <param name="clipSoundVolume">Null = wie zuletzt.</param>
    /// <param name="toast">Clip-Einblendung an oder aus, null = wie zuletzt.</param>
    public static void TurnOn(string? clipSound, int? clipSoundVolume, bool? toast = null)
    {
        if (!IsOn)
        {
            ForgetPause();
        }

        ToastMini.Change(c =>
        {
            c.Recording = true;
            c.Autostart = true;
            c.Paused = false;
            c.ClipSound = clipSound ?? c.ClipSound;
            c.ClipSoundVolume = clipSound is null ? c.ClipSoundVolume : clipSoundVolume ?? c.ClipSoundVolume;
            c.Enabled = toast ?? c.Enabled;
        });
        _isOn = true;
        Choose(obs: false);
        Log.Info("Aufnahme: Clippy nimmt selbst auf");
        Switched?.Invoke();
    }

    /// <summary>Eine Pause überlebt Neustarts (die Aufnahme legt dafür diese Datei an). Wer sie neu einschaltet, will aber aufnehmen.</summary>
    private static void ForgetPause()
    {
        try
        {
            File.Delete(Path.Combine(DataFolder, "aufnahme-pause.txt"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Alte Pause der Aufnahme vergessen", ex);
        }
    }

    /// <summary>Wieder OBS. Die Einstellungen bleiben, für den Fall, dass man zurückkommt.</summary>
    public static void TurnOff()
    {
        Flush();
        ToastMini.Change(c => c.Recording = false);
        _isOn = false;
        Choose(obs: true);
        Log.Info("Aufnahme: wieder OBS");
        Switched?.Invoke();
    }

    /// <summary>OBS nicht mehr mit Windows starten, sonst wollen beide ans Spiel. Ergebnis: Hinweis, wenn es nicht ging.</summary>
    public static string? StopObsAutostart(bool wanted) => wanted && ObsStartsWithWindows ? SetObsAutostart(false) : null;

    /// <summary>Hatte Clippy den Autostart von OBS ausgeschaltet, kommt er jetzt wieder.</summary>
    public static string? BringObsAutostartBack() => App.Settings.ObsAutostartOff ? SetObsAutostart(true) : null;

    /// <summary>Startet OBS gerade mit Windows?</summary>
    public static bool ObsStartsWithWindows => ObsInstall.IsAutostartEnabled || App.Settings.ObsSetup is { RunAsAdmin: true, AutostartWithWindows: true };

    private static string? SetObsAutostart(bool on)
    {
        try
        {
            if (ObsInstall.Find() is not { } obs)
            {
                return null;
            }

            var setup = App.Settings.ObsSetup ?? new ObsSetupOptions { ObsMajorVersion = obs.MajorVersion };
            var wanted = setup with { AutostartWithWindows = on };
            var hint = obs.ApplyAutostart(wanted);
            if (hint is null)
            {
                App.Settings.ObsAutostartOff = !on;
                if (App.Settings.ObsSetup is not null)
                {
                    App.Settings.ObsSetup = wanted;
                }

                App.SaveSettings();
            }

            return hint;
        }
        catch (Exception ex)
        {
            Log.Error("OBS-Autostart ändern", ex);
            return Tr("Der Autostart von OBS ließ sich nicht ändern: ", "The autostart of OBS couldn't be changed: ") + ex.Message;
        }
    }
}
