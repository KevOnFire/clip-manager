using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using ClippyRekorder.Native;

namespace ClippyRekorder;

/// <summary>Der Replaypuffer von OBS: hält die letzten Sekunden fertig komprimiert im Speicher und schreibt sie auf Wunsch in eine Datei.</summary>
internal sealed unsafe class Buffer : IDisposable
{
    /// <summary>So heißt die Datei zuerst. Steht das Spiel fest, wird „Replay“ durch seinen Namen ersetzt.</summary>
    public const string Prefix = "Replay";

    private static readonly string[] WriteErrors = ["Could not write packet", "Could not write headers", "Failed to create process pipe", "Failed to create muxer thread"];

    private readonly nint _output;
    private readonly GCHandle _self;
    private readonly List<nint> _encoders = [];

    /// <summary>true = Clip ist geschrieben, false = ging nicht. Kommt von einem OBS-Thread.</summary>
    private readonly Action<bool> _saved;

    private Buffer(nint output, Action<bool> saved)
    {
        _output = output;
        _saved = saved;
        _self = GCHandle.Alloc(this);
        Obs.signal_handler_connect(Obs.obs_output_get_signal_handler(output), "saved", &OnSaved, GCHandle.ToIntPtr(_self));
        ObsCore.LogLine = OnLogLine;
    }

    public string EncoderId { get; private init; } = "";

    public string EncoderName => Obs.EncoderName(EncoderId);

    public bool IsActive => Obs.obs_output_active(_output);

    public string LastError => Obs.Text(Obs.obs_output_get_last_error(_output));

    /// <summary>
    /// Baut den Puffer und startet ihn. Geht der gewünschte Encoder nicht (andere Grafikkarte, keine Sitzung mehr frei), kommt der nächste dran,
    /// zuletzt der Prozessor: Lieber ein Clip mit mehr Last als keiner.
    /// </summary>
    public static Buffer Start(Settings settings, Action<bool> saved)
    {
        var problem = "";
        foreach (var (id, options) in EncoderChoice.For(settings))
        {
            var buffer = Create(id, options, settings, saved);
            if (buffer is null)
            {
                continue;
            }

            if (Obs.obs_output_start(buffer._output))
            {
                Log.Write($"Puffer läuft: {settings.ClipSeconds} s, {buffer.EncoderName}, {settings.Tracks.Count} Tonspuren");
                return buffer;
            }

            problem = buffer.LastError;
            Log.Write($"{id} startet nicht: {(problem.Length > 0 ? problem : "ohne Angabe")}");
            buffer.Dispose();
        }

        throw new RecorderException(Tr("Weder die Grafikkarte noch der Prozessor kann gerade aufnehmen. Schließ andere Aufnahme-Programme und versuch es nochmal.",
            "Neither the graphics card nor the processor can record right now. Close other recording programs and try again.")
            + (problem.Length > 0 ? $" ({problem})" : ""));
    }

    private static Buffer? Create(string encoderId, JsonObject options, Settings settings, Action<bool> saved)
    {
        var data = ObsCore.Data(options);
        var video = Obs.obs_video_encoder_create(encoderId, "Clippy Bild", data, 0);
        Obs.obs_data_release(data);
        if (video == 0)
        {
            return null;
        }

        data = ObsCore.Data(new JsonObject
        {
            // OBS wirft immer ganze Abschnitte zwischen zwei Schlüsselbildern weg. Eine Sekunde mehr, sonst ist der Clip zu kurz
            ["max_time_sec"] = settings.ClipSeconds + 1,
            ["max_size_mb"] = settings.MaxMegabytes > 0 ? settings.MaxMegabytes : EncoderChoice.HasFixedRate(options) ? 0 : 8192,
            ["directory"] = settings.ClipFolder,
            ["format"] = $"{Prefix} %CCYY-%MM-%DD %hh-%mm-%ss",
            ["extension"] = settings.Extension,
            ["allow_spaces"] = true,
        });
        var output = Obs.obs_output_create("replay_buffer", "Clippy Puffer", data, 0);
        Obs.obs_data_release(data);
        if (output == 0)
        {
            Obs.obs_encoder_release(video);
            throw new RecorderException(Tr("Der Aufnahme-Kern ist unvollständig. Installier Clippy bitte neu.",
                "The recording core is incomplete. Please reinstall Clippy."));
        }

        var buffer = new Buffer(output, saved) { EncoderId = encoderId };
        buffer._encoders.Add(video);
        Obs.obs_encoder_set_video(video, Obs.obs_get_video());
        Obs.obs_output_set_video_encoder(output, video);
        var audioId = settings.AudioEncoder.Length > 0 && Obs.EncoderTypes().Contains(settings.AudioEncoder) ? settings.AudioEncoder : "ffmpeg_aac";

        // Immer alle Spuren aus der Liste: Leere kosten kaum etwas, und so stimmen die Nummern mit den Namen in Clippy überein
        for (var i = 0; i < settings.Tracks.Count; i++)
        {
            var track = settings.Tracks[i];
            data = ObsCore.Data(new JsonObject { ["bitrate"] = track.Bitrate });

            // Der Name landet im Clip als Titel der Spur
            var audio = Obs.obs_audio_encoder_create(audioId, track.Name, data, (nuint)i, 0);
            Obs.obs_data_release(data);
            if (audio != 0)
            {
                buffer._encoders.Add(audio);
                Obs.obs_encoder_set_audio(audio, Obs.obs_get_audio());
                Obs.obs_output_set_audio_encoder(output, audio, (nuint)i);
            }
        }

        return buffer;
    }

    /// <summary>Anderer Ordner, das geht auch mittendrin.</summary>
    public void SetFolder(string folder)
    {
        var data = ObsCore.Data(new JsonObject { ["directory"] = folder });
        Obs.obs_output_update(_output, data);
        Obs.obs_data_release(data);
    }

    /// <summary>Fängt an zu schreiben, die Antwort kommt später.</summary>
    public void Save() => Obs.Call(Obs.obs_output_get_proc_handler(_output), "save");

    public string LastFile
    {
        get
        {
            var path = "";
            Obs.Call(Obs.obs_output_get_proc_handler(_output), "get_last_replay", (ref Obs.CallData data) => path = Obs.AnswerText(ref data, "path"));
            return OperatingSystem.IsWindows() ? path.Replace('/', '\\') : path;
        }
    }

    private void Stop()
    {
        if (!IsActive)
        {
            return;
        }

        Obs.obs_output_stop(_output);
        for (var i = 0; i < 250 && IsActive; i++)
        {
            Thread.Sleep(20);
        }

        if (IsActive)
        {
            Log.Write("Puffer hält nicht an, wird beendet");
            Obs.obs_output_force_stop(_output);
        }
    }

    /// <summary>Ein Speichervorgang, der hängt, kommt nur so wieder weg.</summary>
    public void ForceStop() => Obs.obs_output_force_stop(_output);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSaved(nint self, nint data) => (GCHandle.FromIntPtr(self).Target as Buffer)?._saved(true);

    /// <summary>Schlägt das Schreiben fehl, schickt OBS keine Meldung, es steht nur im Protokoll.</summary>
    private void OnLogLine(string text)
    {
        if (WriteErrors.Any(text.Contains))
        {
            _saved(false);
        }
    }

    public void Dispose()
    {
        ObsCore.LogLine = null;
        Stop();
        Obs.signal_handler_disconnect(Obs.obs_output_get_signal_handler(_output), "saved", &OnSaved, GCHandle.ToIntPtr(_self));
        Obs.obs_output_release(_output);
        foreach (var encoder in _encoders)
        {
            Obs.obs_encoder_release(encoder);
        }

        // OBS räumt im Hintergrund auf und wartet dabei auch auf eine Datei, die gerade geschrieben wird
        Obs.obs_wait_for_destroy_queue();
        _self.Free();
    }
}

/// <summary>Welche Encoder der Reihe nach probiert werden.</summary>
internal static class EncoderChoice
{
    private const uint Deprecated = 1 << 0, Internal = 1 << 3;

    /// <summary>Erst die Grafikkarten, zuletzt der Prozessor.</summary>
    private static readonly string[] Fallback = ["obs_nvenc_h264_tex", "h264_texture_amf", "obs_qsv11_v2", "obs_x264"];

    public static bool IsVideo(string id) => Obs.obs_get_encoder_type(id) == 1;

    public static bool IsHidden(string id) => (Obs.obs_get_encoder_caps(id) & (Deprecated | Internal)) != 0;

    public static bool IsH264(string id) => id.Length == 0 || Obs.EncoderCodec(id) is "h264" or "";

    /// <summary>Bei fester Bitrate weiß OBS selbst, wie viel Speicher der Puffer höchstens braucht. Sonst muss es eine Grenze geben.</summary>
    public static bool HasFixedRate(JsonObject options) =>
        Rate(options) is "CBR" or "VBR" or "ABR" or "" && options["bitrate"] is not null;

    private static string Rate(JsonObject options) => options["rate_control"]?.ToString().ToUpperInvariant() ?? "";

    public static IEnumerable<(string Id, JsonObject Options)> For(Settings settings)
    {
        var there = Obs.EncoderTypes().ToHashSet();
        if (there.Contains(settings.Encoder))
        {
            var options = WithKeyframes(settings.EncoderSettings);
            yield return (settings.Encoder, settings.SaveGpu ? Lighter(settings.Encoder, options) : options);
        }
        else if (settings.Encoder.Length > 0)
        {
            Log.Write($"Encoder {settings.Encoder} gibt es auf diesem PC nicht");
        }

        // Beim Ausweichen passen nur die Werte, die jeder kennt
        var bitrate = settings.EncoderSettings["bitrate"] is JsonValue v && v.TryGetValue(out int b) && b > 0 ? b : 12000;
        foreach (var id in Fallback.Where(id => id != settings.Encoder && there.Contains(id)))
        {
            var options = new JsonObject { ["rate_control"] = "VBR", ["bitrate"] = bitrate, ["max_bitrate"] = bitrate * 5 / 4, ["keyint_sec"] = 1 };
            yield return (id, settings.SaveGpu ? Lighter(id, options) : options);
        }
    }

    /// <summary>
    /// Dasselbe mit weniger Arbeit für die Grafikkarte: ohne Vorausschau und zweiten Durchgang (die rechnen beide neben dem eigentlichen
    /// Video-Chip) und mit einer schnelleren Stufe. Bitrate und Qualitätsstufe bleiben, wie sie eingestellt sind.
    /// </summary>
    public static JsonObject Lighter(string encoder, JsonObject options)
    {
        var copy = (JsonObject)options.DeepClone();
        string Value(string name) => copy[name] is JsonValue v && v.TryGetValue(out string? s) ? s : "";
        if (encoder.Contains("nvenc", StringComparison.OrdinalIgnoreCase))
        {
            (copy["lookahead"], copy["multipass"]) = (false, "disabled");

            // „Adaptive Quantisierung“ vergleicht in OBS auch Bilder miteinander, das rechnet neben dem Video-Chip. Der Teil fürs einzelne Bild bleibt
            var extra = Value("opts");
            if (!extra.Contains("enableTemporalAQ", StringComparison.Ordinal))
            {
                copy["opts"] = $"{extra} enableTemporalAQ=0".Trim();
            }

            if (Value("tune") == "uhq")
            {
                copy["tune"] = "hq";
            }

            foreach (var name in new[] { "preset", "preset2" })
            {
                // p1 = schnell bis p7 = gründlich. Ohne Angabe nimmt OBS p5
                if (Value(name) is not ("p1" or "p2") && (name == "preset" || copy.ContainsKey(name)))
                {
                    copy[name] = "p3";
                }
            }
        }
        else if (encoder.Contains("amf", StringComparison.OrdinalIgnoreCase))
        {
            copy["pre_analysis"] = false;
            if (Value("preset") is "" or "quality" or "highQuality")
            {
                copy["preset"] = "balanced";
            }
        }
        else if (encoder.Contains("qsv", StringComparison.OrdinalIgnoreCase) && Value("target_usage") is ("" or "TU1" or "TU2" or "TU3" or "TU4"))
        {
            copy["target_usage"] = "TU5";
        }

        return copy;
    }

    /// <summary>
    /// Ohne Angabe (0 = automatisch) macht OBS alle paar Sekunden ein Schlüsselbild, dann wird der Clip um diese Zeit ungenau und lässt sich
    /// schlechter schneiden. Wer selbst etwas eingestellt hat, behält das.
    /// </summary>
    private static JsonObject WithKeyframes(JsonObject options)
    {
        var copy = (JsonObject)options.DeepClone();
        if (copy["keyint_sec"] is not JsonValue v || !v.TryGetValue(out double seconds) || seconds <= 0)
        {
            copy["keyint_sec"] = 1;
        }

        return copy;
    }
}
