using System.Text.Json.Nodes;
using ClipManager.Core.Obs;

namespace ClipManager.Core.Recording;

/// <summary>Fertige Einstellungen: Qualitätsstufen und Tonquellen.</summary>
public static class RecordingPresets
{
    /// <summary>Werte einer Stufe für diesen Encoder. Bei NVIDIA genau Kevs Einstellung.</summary>
    public static RecordingEncoder Encoder(ObsQuality quality, string encoderId)
    {
        var preset = ObsSetupPlan.PresetFor(quality);
        var kind = encoderId.Contains("nvenc", StringComparison.OrdinalIgnoreCase) ? ObsEncoderKind.Nvidia
            : encoderId.Contains("amf", StringComparison.OrdinalIgnoreCase) ? ObsEncoderKind.Amd : ObsEncoderKind.Cpu;
        var settings = ObsConfigWriter.EncoderSettings(new ObsSetupOptions { Quality = quality, Encoder = kind });
        settings.Remove("preset2");
        settings.Remove("psycho_aq");
        if (encoderId.Contains("hevc") || encoderId.Contains("h265") || encoderId.Contains("av1"))
        {
            settings["profile"] = "main";
        }

        if (encoderId.Contains("qsv"))
        {
            // Intel kennt andere Namen für dieselben Dinge
            settings.Remove("preset");
            settings["max_bitrate"] = preset.MaxBitrate;
        }

        return new RecordingEncoder { Id = encoderId, Settings = settings };
    }

    /// <summary>Welche Stufe ist eingestellt? null = etwas Eigenes.</summary>
    public static ObsQuality? QualityOf(RecordingEncoder encoder)
    {
        foreach (var preset in ObsSetupPlan.Presets)
        {
            if (JsonNode.DeepEquals(Encoder(preset.Quality, encoder.Id).Settings, encoder.Settings))
            {
                return preset.Quality;
            }
        }

        return null;
    }

    /// <summary>„VBR 10 Mbit/s“, „CQP 20“ …</summary>
    public static string Describe(RecordingEncoder encoder)
    {
        double? Number(params string[] names) => names.Select(n => ObsValue.Number(encoder.Settings[n])).FirstOrDefault(d => d is not null);
        var rate = (ObsValue.Text(encoder.Settings["rate_control"]) ?? "").ToUpperInvariant();
        var level = rate switch
        {
            "CQP" or "CQ" => Number("cqp", "target_quality", "qpi"),
            "CRF" => Number("crf"),
            "ICQ" or "LA_ICQ" => Number("icq_quality"),
            "CQVBR" => Number("target_quality", "cqp"),
            _ => null,
        };
        if (level is not null)
        {
            return $"{rate} {level:0}";
        }

        // Bei fester Qualität steht oft noch eine Bitrate daneben, die gar nicht gilt
        return rate is not ("CQP" or "CQ" or "CRF" or "ICQ" or "LA_ICQ" or "CQVBR" or "QVBR") && Number("bitrate") is { } bitrate ? $"{rate} {(bitrate / 1000).ToString("0.#", Translation.Culture)} Mbit/s".Trim() : rate.Length > 0 ? rate : Tr("Standard", "Default");
    }

    /// <summary>Ton eines Programms, gefunden über die exe: Titel und Fenster dürfen sich ändern.</summary>
    public static JsonObject Program(ObsApp app) => new()
    {
        ["window"] = new ObsWindow(app.Name, app.WindowClass, app.Exe).ToString(),
        ["priority"] = 2,
    };
}
