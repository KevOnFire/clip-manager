using System.Globalization;

namespace ClipManager.Core.Recording;

/// <summary>Was beim Übernehmen aus OBS mitkommt, in Worten.</summary>
public static class RecordingSummary
{
    public static IReadOnlyList<(string Label, string Value)> Of(ObsImportResult import, IReadOnlyList<(string Id, string Name)> monitors)
    {
        var config = import.Config;
        var video = config.Video;
        var list = new List<(string, string)>
        {
            (Tr("Kodierer", "Encoder"), $"{EncoderName(config.Encoder.Id)}, {RecordingPresets.Describe(config.Encoder)}"),
            (Tr("Bild", "Video"), $"{video.OutputWidth}×{video.OutputHeight}, {video.Fps.ToString("0.##", Translation.Culture)} FPS, " + video.Source switch
            {
                RecordingPicture.Game => Tr("nur das Spiel", "only the game"),
                RecordingPicture.Monitor => Tr("ganzer Desktop", "whole desktop"),
                _ => Tr("Spiel, sonst der Desktop", "game, otherwise the desktop"),
            }),
        };
        if (video.Source != RecordingPicture.Game && monitors.FirstOrDefault(m => m.Id == video.MonitorId).Name is { } monitor)
        {
            list.Add(("Monitor", monitor));
        }

        list.Add((Tr("Clip-Länge", "Clip length"), Tr($"{config.Clip.Seconds} Sekunden", $"{config.Clip.Seconds} seconds")));
        list.Add((Tr("Clip-Ordner", "Clip folder"), config.Clip.Folder.Length > 0 ? config.Clip.Folder : Tr("keiner eingestellt", "none set")));
        list.Add((Tr("Clip-Taste", "Clip hotkey"), config.Hotkeys.Clip?.Text ?? Tr("keine eingestellt", "none set")));
        list.Add((Tr("Spuren", "Tracks"), string.Join(", ", config.Audio.Tracks.Select((t, i) => $"{i + 1} {t.Name}"))));
        foreach (var source in config.Sources)
        {
            var parts = new List<string> { source.Muted ? Tr("stumm", "muted") : Decibel(source) };
            var tracks = Enumerable.Range(0, config.Audio.Tracks.Count).Where(source.IsOn).Select(t => (t + 1).ToString()).ToList();
            parts.Add(tracks.Count == 0 ? Tr("auf keiner Spur", "on no track") : tracks.Count == 1 ? Tr($"Spur {tracks[0]}", $"Track {tracks[0]}") : Tr($"Spuren {string.Join(", ", tracks)}",
                $"Tracks {string.Join(", ", tracks)}"));
            if (source.Sync != 0)
            {
                parts.Add(Tr($"{source.Sync} ms verzögert", $"{source.Sync} ms delayed"));
            }

            parts.AddRange(source.Filters.Select(f => f.Enabled ? f.Name : f.Name + Tr(" (aus)", " (off)")));
            list.Add((source.Name, string.Join(", ", parts)));
        }

        list.Add((Tr("Clip-Ton", "Clip sound"), import.ClipSound is null ? Tr("keiner", "none") : Path.GetFileNameWithoutExtension(import.ClipSound.Replace('\\', '/')) + (import.ClipSoundVolume < 100 ? $", {import.ClipSoundVolume} %" : "")));
        return list;
    }

    public static string Decibel(RecordingSource source) => source.Decibel <= -60 ? "−∞ dB" : source.Decibel.ToString("0.0", Translation.Culture).Replace("-", "−") + " dB";

    /// <summary>Kurzer Name für die üblichen Kodierer.</summary>
    public static string EncoderName(string id) => id switch
    {
        "obs_nvenc_h264_tex" => "NVIDIA NVENC H.264",
        "obs_nvenc_hevc_tex" => "NVIDIA NVENC HEVC",
        "obs_nvenc_av1_tex" => "NVIDIA NVENC AV1",
        "h264_texture_amf" => "AMD H.264",
        "h265_texture_amf" => "AMD HEVC",
        "av1_texture_amf" => "AMD AV1",
        "obs_qsv11_v2" => "Intel QuickSync H.264",
        "obs_qsv11_hevc" => "Intel QuickSync HEVC",
        "obs_qsv11_av1" => "Intel QuickSync AV1",
        "obs_x264" => Tr("x264 (Prozessor)", "x264 (processor)"),
        "" => Tr("der beste für diesen PC", "the best one for this PC"),
        _ => id,
    };
}
