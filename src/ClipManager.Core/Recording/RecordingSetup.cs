using System.Text.Json.Nodes;
using ClipManager.Core.Obs;

namespace ClipManager.Core.Recording;

/// <summary>
/// Was der Einrichtungs-Assistent für die Aufnahme ohne OBS abfragt. <see cref="Apply"/> macht daraus die Einstellungen: Spur 1 mit allem, Spiel
/// auf Spur 2, dann Mikro, Discord und Spotify/Browser je auf einer eigenen, ohne Lücken. Gab es schon Einstellungen, ändert sich nur, was
/// im Assistenten anders gewählt wurde. Filter, Lautstärken und eigene Quellen bleiben.
/// </summary>
public sealed record RecordingSetup
{
    private static readonly ObsApp DiscordApp = new("Discord", "Discord.exe");

    /// <summary>Siehe <see cref="RecordingPicture"/>. Vorgeschlagen wird der ganze Desktop (Kev, 29.12.2026).</summary>
    public string Picture { get; init; } = RecordingPicture.Monitor;

    /// <summary>Leer = Hauptmonitor.</summary>
    public string MonitorId { get; init; } = "";

    /// <summary>Höhe des Clips, 0 = wie der Monitor.</summary>
    public int OutputHeight { get; init; }
    public (int Num, int Den) Fps { get; init; } = (60, 1);

    /// <summary>null = Werte so lassen, wie sie sind (eigene oder aus OBS).</summary>
    public ObsQuality? Quality { get; init; } = ObsQuality.Medium;

    /// <summary>Gerät wie in OBS, „default“ = Standard von Windows, null = kein Mikro.</summary>
    public string? Microphone { get; init; } = "default";
    public bool Discord { get; init; } = true;

    /// <summary>Spotify und Browser aufnehmen.</summary>
    public bool Media { get; init; } = true;
    public int Seconds { get; init; } = 60;
    public string Folder { get; init; } = "";
    public RecordingHotkey? Hotkey { get; init; } = new() { Key = ObsHotkeys.Default.ObsName };

    /// <summary>Womit der Assistent anfängt, wenn schon etwas eingestellt ist.</summary>
    /// <param name="mediaApps">Wie bei <see cref="Apply"/>.</param>
    public static RecordingSetup From(RecordingConfig config, int monitorHeight, IReadOnlyList<ObsApp> mediaApps)
    {
        var video = config.Video;
        var height = video.OutputHeight > 0 ? video.OutputHeight : video.BaseHeight;
        return new RecordingSetup
        {
            Picture = video.Source,
            MonitorId = video.MonitorId,
            OutputHeight = monitorHeight > 0 && height >= monitorHeight ? 0 : height,
            Fps = (video.FpsNum, video.FpsDen),
            Quality = RecordingPresets.QualityOf(config.Encoder),
            Microphone = config.Sources.FirstOrDefault(IsMicrophone) is { } mic ? ObsValue.Text(mic.Settings["device_id"]) ?? "default" : null,
            Discord = config.Sources.Any(IsDiscord),
            Media = MediaSources(config, mediaApps).Any(),
            Seconds = config.Clip.Seconds,
            Folder = config.Clip.Folder,
            Hotkey = config.Hotkeys.Clip,
        };
    }

    /// <param name="before">Bisherige Einstellungen, null = noch nie eingerichtet.</param>
    /// <param name="monitor">Größe des gewählten Monitors, 0 = unbekannt.</param>
    /// <param name="mediaApps">Spotify und die Browser, die es auf dem PC gibt.</param>
    /// <param name="trackRemoved">Eine Spur fällt weg: ihre Nummer und wie viele es bis eben waren (<see cref="Settings.AppSettings.RemoveTrack"/>).</param>
    public RecordingConfig Apply(RecordingConfig? before, (int Width, int Height) monitor, IReadOnlyList<ObsApp> mediaApps, Action<int, int>? trackRemoved = null)
    {
        var config = before?.Copy() ?? new RecordingConfig { Audio = { Tracks = [new RecordingTrack { Name = Tr("Alles", "Everything") }] } };
        var old = before is null ? null : From(before, monitor.Height, mediaApps);

        var video = config.Video;
        if (old is null || old.MonitorId != MonitorId || old.OutputHeight != OutputHeight)
        {
            (video.BaseWidth, video.BaseHeight) = (0, 0);
            (video.OutputWidth, video.OutputHeight) = OutputHeight > 0 ? ObsSetupPlan.OutputSize(monitor.Width, monitor.Height, OutputHeight) : (0, 0);
        }

        (video.Source, video.MonitorId) = (Picture, MonitorId);
        (video.FpsNum, video.FpsDen) = Fps;
        if (Quality is { } quality && old?.Quality != quality)
        {
            config.Encoder = RecordingPresets.Encoder(quality, config.Encoder.Id);
        }

        (config.Clip.Seconds, config.Clip.Folder, config.Hotkeys.Clip) = (Seconds, Folder, Hotkey);
        config.Hotkeys.KeepApart();

        if (config.Audio.Tracks.Count == 0)
        {
            config.Audio.Tracks.Add(new RecordingTrack { Name = Tr("Alles", "Everything") });
        }

        if (config.Sources.All(s => s.ObsId != RecordingSourceKind.Game))
        {
            Add(config, Tr("Spiel", "Game"), (Tr("Spiel", "Game"), RecordingSourceKind.Game, []));
        }

        var mic = config.Sources.FirstOrDefault(IsMicrophone);
        if (Microphone is null)
        {
            Remove(config, IsMicrophone, trackRemoved);
        }
        else if (mic is null)
        {
            Add(config, Tr("Mikro", "Mic"), (Tr("Mikro", "Mic"), RecordingSourceKind.Microphone, new JsonObject { ["device_id"] = Microphone }));
        }
        else if (old?.Microphone != Microphone)
        {
            mic.Settings["device_id"] = Microphone;
        }

        if (!Discord)
        {
            Remove(config, IsDiscord, trackRemoved);
        }
        else if (!config.Sources.Any(IsDiscord))
        {
            Add(config, "Discord", ("Discord", RecordingSourceKind.Program, RecordingPresets.Program(DiscordApp)));
        }

        if (!Media)
        {
            Remove(config, s => IsMedia(s, mediaApps), trackRemoved);
        }
        else if (!MediaSources(config, mediaApps).Any() && mediaApps.Count > 0)
        {
            Add(config, ObsSetupPlan.MediaTrackName(mediaApps), [.. mediaApps.Select(a => (a.Name, RecordingSourceKind.Program, RecordingPresets.Program(a)))]);
        }

        return config;
    }

    private static bool IsMicrophone(RecordingSource source) => source.ObsId == RecordingSourceKind.Microphone;

    /// <summary>Auch die Testversionen „DiscordPTB“ und „DiscordCanary“.</summary>
    private static bool IsDiscord(RecordingSource source) => source.Program.StartsWith("Discord", StringComparison.OrdinalIgnoreCase);

    /// <summary>Spotify und Browser, die schon aufgenommen werden.</summary>
    public static IEnumerable<RecordingSource> MediaSources(RecordingConfig config, IReadOnlyList<ObsApp> mediaApps) => config.Sources.Where(s => IsMedia(s, mediaApps));

    /// <summary>Auch Browser vom PC, die Clippy nicht mit Namen kennt.</summary>
    private static bool IsMedia(RecordingSource source, IReadOnlyList<ObsApp> mediaApps) => source.Program is { Length: > 0 } exe
        && ObsSetupPlan.KnownBrowsers.Append(ObsSetupPlan.Spotify).Concat(mediaApps).Any(a => a.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));

    /// <summary>Quellen auf Spur 1 und eine neue eigene Spur. Sind schon alle Spuren voll, nur auf Spur 1.</summary>
    private static void Add(RecordingConfig config, string track, params (string Name, string ObsId, JsonObject Settings)[] sources)
    {
        var mixers = 1;
        if (config.Audio.Tracks.Count < RecordingConfig.MaxTracks)
        {
            mixers |= 1 << config.Audio.Tracks.Count;
            config.Audio.Tracks.Add(new RecordingTrack { Name = track, Bitrate = config.Audio.Tracks[0].Bitrate });
        }

        foreach (var (name, id, settings) in sources)
        {
            config.Sources.Add(new RecordingSource { Key = config.NewKey(), Name = config.FreeName(name), ObsId = id, Settings = settings, Mixers = mixers });
        }
    }

    /// <summary>Quellen weg, und mit ihnen die Spuren, auf denen danach nichts mehr liegt. Spur 1 bleibt immer.</summary>
    private static void Remove(RecordingConfig config, Predicate<RecordingSource> which, Action<int, int>? trackRemoved)
    {
        var gone = config.Sources.Where(s => which(s)).ToList();
        config.Sources.RemoveAll(which);

        // Von hinten, dann stimmen die Nummern der Spuren davor weiter
        for (var track = config.Audio.Tracks.Count - 1; track > 0; track--)
        {
            if (gone.Any(s => s.IsOn(track)) && !config.Sources.Any(s => s.IsOn(track)))
            {
                trackRemoved?.Invoke(track, config.Audio.Tracks.Count);
                config.RemoveTrack(track);
            }
        }
    }
}
