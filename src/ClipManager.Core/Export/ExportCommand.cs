using System.Globalization;
using System.Text;
using ClipManager.Core.Editing;

namespace ClipManager.Core.Export;

/// <summary>
/// Ein Objekt zum Einbrennen als fertig gezeichnetes PNG (macht die Oberfläche, genau wie in der Vorschau).
/// Liegt bei <paramref name="Area"/> im Bild (Originalauflösung), sichtbar von Start bis End (Sekunden im Original).
/// Unschärfe: Das PNG ist eine Maske (weiß = verwischen, schwarz = nicht) und BlurRadius &gt; 0.
/// Bewegtes Bild (GIF): FrameRate &gt; 0 und ImagePath ist ein Muster wie "objekt3_%04d.png" (Bilder ab 1),
/// das in Schleife läuft und beim Start des Objekts mit dem ersten Bild beginnt.
/// Bildfolge mit eigenen Zeiten (Untertitel): IsSequence, ImagePath ist eine FFmpeg-Concat-Liste (ffconcat),
/// die beim Start des Objekts beginnt. AboveZoom: wird erst nach dem Zoom draufgelegt (zoomt nicht mit).
/// </summary>
public sealed record OverlayLayer(string ImagePath, PixelRect Area, double Start, double End, int BlurRadius = 0, double FrameRate = 0, bool IsSequence = false, bool AboveZoom = false)
{
    public bool IsBlur => BlurRadius > 0;

    public bool IsAnimated => FrameRate > 0 && !IsBlur && !IsSequence;
}

/// <summary>
/// Ein eigener Sound zum Dazumischen: WAV-Datei, liegt im Clip von Start bis End (Sekunden im Original),
/// beginnt in der Datei bei Offset. Fades = tatsächliche Ein-/Ausblendzeiten.
/// </summary>
public sealed record SoundLayer(string Path, double Start, double End, double Offset, double Volume, double FadeIn, double FadeOut, bool Loop)
{
    public static SoundLayer From(OverlayItem item)
    {
        var (fadeIn, fadeOut) = item.SoundFades;
        return new SoundLayer(item.SoundPath ?? "", item.Start, item.End, item.SoundOffset, item.Volume, fadeIn, fadeOut, item.Loop);
    }
}

/// <summary>Baut die FFmpeg-Befehlszeile für einen Export.</summary>
public static class ExportCommand
{
    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <param name="ranges">Behaltene Bereiche im Original (aus <see cref="EditTimeline.KeptRanges"/>).</param>
    /// <param name="audioTracks">Tonspuren, die gemischt werden, mit Lautstärke und stummen Stellen.</param>
    public static IReadOnlyList<string> Build(
        string input,
        string output,
        IReadOnlyList<TimeRange> ranges,
        IReadOnlyList<TrackEdit> audioTracks,
        ExportPlan plan,
        VideoEncoder encoder,
        int sourceHeight,
        double sourceFps,
        IReadOnlyList<OverlayLayer>? overlays = null,
        IReadOnlyList<ZoomKey>? zooms = null,
        int sourceWidth = 0,
        IReadOnlyList<SpeedRange>? speeds = null,
        IReadOnlyList<SoundLayer>? sounds = null,
        string? premixedAudio = null)
    {
        if (ranges.Count == 0)
        {
            throw new ArgumentException("Es muss mindestens ein Bereich übrig bleiben.", nameof(ranges));
        }

        // Schnelles Springen zum ersten Bereich; danach zählen die Zeiten ab diesem Punkt.
        var offset = ranges[0].Start;
        var end = ranges[^1].End;
        var layers = VisibleLayers(overlays, offset, end);
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error", "-nostats", "-progress", "pipe:1",
            "-ss", F(offset.TotalSeconds), "-t", F((end - offset).TotalSeconds), "-i", input,
        };

        // Jedes Objekt-Bild als eigene Quelle, wiederholt über die ganze Länge (GIF: Bildfolge in Schleife).
        foreach (var layer in layers)
        {
            if (layer.IsSequence)
            {
                args.AddRange(new[] { "-f", "concat", "-safe", "0", "-i", layer.ImagePath });
                continue;
            }

            var rate = layer.IsAnimated ? layer.FrameRate : sourceFps > 1 ? sourceFps : 60;
            args.AddRange(new[]
            {
                "-framerate", F(rate), "-loop", "1", "-t", F((end - offset).TotalSeconds + 1), "-i", layer.ImagePath,
            });
        }

        // Ton mit VST-Plugins: Clippy hat ihn schon fertig gemischt (ab dem Sprungpunkt, eigene Sounds inklusive),
        // dann ist das die einzige Tonquelle.
        string? audioInput = null;
        if (premixedAudio != null && audioTracks.Count > 0)
        {
            audioInput = $"[{1 + layers.Count}:a:0]";
            audioTracks = new[] { new TrackEdit(0, true, 1, Array.Empty<TimeRange>()) };
            args.AddRange(new[] { "-i", premixedAudio });
            sounds = null;
        }

        // Eigene Sounds als weitere Quellen (nach den Objekt-Bildern). Wiederholen = Datei endlos.
        var soundLayers = VisibleSounds(sounds, offset, end);
        foreach (var sound in soundLayers)
        {
            if (sound.Loop)
            {
                args.AddRange(new[] { "-stream_loop", "-1" });
            }

            args.AddRange(new[] { "-i", sound.Path });
        }

        args.AddRange(new[]
        {
            "-filter_complex", BuildFilter(ranges, offset, audioTracks, plan, sourceHeight, sourceFps, layers, zooms, sourceWidth, speeds, soundLayers, audioInput),
            "-map", "[v]",
        });

        if (audioTracks.Count + soundLayers.Count > 0)
        {
            args.AddRange(new[] { "-map", "[a]", "-c:a", "aac", "-b:a", $"{plan.AudioKbps}k", "-ac", "2" });
        }

        args.AddRange(EncoderArgs(encoder, plan.VideoKbps));
        args.AddRange(new[] { "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-map_metadata", "-1", "-y", output });
        return args;
    }

    public static IEnumerable<string> EncoderArgs(VideoEncoder encoder, int videoKbps)
    {
        // Obergrenze (maxrate) und Puffer (bufsize) halten die Größe im Rahmen.
        var b = $"{videoKbps}k";
        var max = $"{(int)(videoKbps * 1.5)}k";
        var buf = $"{videoKbps * 2}k";
        return encoder switch
        {
            VideoEncoder.Nvidia => new[]
            {
                "-c:v", "h264_nvenc", "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-multipass", "fullres",
                "-b:v", b, "-maxrate", max, "-bufsize", buf, "-profile:v", "high",
            },
            VideoEncoder.Amd => new[]
            {
                "-c:v", "h264_amf", "-quality", "quality", "-rc", "vbr_peak",
                "-b:v", b, "-maxrate", max, "-bufsize", buf, "-profile:v", "high",
            },
            _ => new[]
            {
                "-c:v", "libx264", "-preset", "medium",
                "-b:v", b, "-maxrate", max, "-bufsize", buf, "-profile:v", "high",
            },
        };
    }

    public static string BuildFilter(
        IReadOnlyList<TimeRange> ranges,
        TimeSpan offset,
        IReadOnlyList<TrackEdit> audioTracks,
        ExportPlan plan,
        int sourceHeight,
        double sourceFps,
        IReadOnlyList<OverlayLayer>? overlays = null,
        IReadOnlyList<ZoomKey>? zooms = null,
        int sourceWidth = 0,
        IReadOnlyList<SpeedRange>? speeds = null,
        IReadOnlyList<SoundLayer>? sounds = null,
        string? audioInput = null)
    {
        var sb = new StringBuilder();

        // Stücke mit festem Tempo (ohne Zeitlupe/Zeitraffer genau die behaltenen Bereiche).
        var pieces = speeds is { Count: > 0 }
            ? SpeedMap.Pieces(ranges, speeds)
            : ranges.Select(r => new SpeedPiece(r, 1, false)).ToList();
        if (pieces.Count == 0)
        {
            pieces = ranges.Select(r => new SpeedPiece(r, 1, false)).ToList();
        }

        var changesSpeed = pieces.Any(p => !p.IsNormal);
        var n = pieces.Count;

        // Objekte zuerst ins ganze Video (Zeiten ab dem Sprungpunkt), danach schneiden.
        var videoSource = "[0:v]";
        var layers = overlays ?? Array.Empty<OverlayLayer>();
        videoSource = AppendOverlays(sb, layers, offset, videoSource, aboveZoom: false);

        // Zoom nach den Objekten (sie zoomen mit, wie in der Vorschau), vor dem Schneiden.
        var width = sourceWidth > 0 ? sourceWidth : (int)Math.Round(sourceHeight * 16 / 9.0);
        if (ZoomPath.Filter(zooms, offset.TotalSeconds, width, sourceHeight, sourceFps) is { } zoom)
        {
            sb.Append($"{videoSource}{zoom}[zm];");
            videoSource = "[zm]";
        }

        // Untertitel liegen über dem Zoom (bleiben gleich groß und lesbar).
        videoSource = AppendOverlays(sb, layers, offset, videoSource, aboveZoom: true);

        var processed = videoSource != "[0:v]";
        if (processed)
        {
            if (n > 1)
            {
                sb.Append($"{videoSource}split={n}");
                for (var i = 0; i < n; i++)
                {
                    sb.Append($"[vs{i}]");
                }

                sb.Append(';');
            }
        }

        // Video: Bereiche ausschneiden und aneinanderhängen
        for (var i = 0; i < n; i++)
        {
            var (s, e) = (pieces[i].Range.Start - offset, pieces[i].Range.End - offset);
            var from = processed && n > 1 ? $"[vs{i}]" : videoSource;
            sb.Append($"{from}{VideoPieceFilter(pieces[i], offset, sourceFps)}[v{i}];");
        }

        var videoOut = "vc";
        if (n > 1)
        {
            for (var i = 0; i < n; i++)
            {
                sb.Append($"[v{i}]");
            }

            sb.Append($"concat=n={n}:v=1:a=0[vc];");
        }
        else
        {
            videoOut = "v0";
        }

        // Skalieren/FPS nur wenn nötig
        var post = new List<string>();
        if (plan.Height < sourceHeight)
        {
            post.Add($"scale=-2:{plan.Height}:flags=lanczos");
        }

        if (plan.Fps < sourceFps - 0.5)
        {
            post.Add($"fps={F(plan.Fps)}");
        }
        else if (changesSpeed && sourceFps > 1)
        {
            // Zeitraffer liefert mehr Bilder pro Sekunde, Zeitlupe weniger: gleichmäßig auf die Bildrate bringen.
            post.Add($"fps={F(sourceFps)}");
        }

        sb.Append($"[{videoOut}]{(post.Count > 0 ? string.Join(',', post) : "null")}[v]");

        // Ton: pro Spur (und pro eigenem Sound) die Bereiche aneinanderhängen, dann alles mischen
        var soundList = sounds ?? Array.Empty<SoundLayer>();
        var sources = new List<(string Key, string Raw)>();
        foreach (var edit in audioTracks)
        {
            // Lautstärke und stumme Stellen zuerst, auf der ganzen Spur (Zeiten ab dem Sprungpunkt),
            // danach in Stücke schneiden.
            // audioInput: fertig gemischter Ton (mit Plugins), Lautstärke steckt schon drin.
            var raw = audioInput ?? $"[0:a:{edit.Index}]{TrackGainFilter(edit, offset)}";
            sources.Add((edit.Index.ToString(CultureInfo.InvariantCulture), raw));
        }

        if (soundList.Count > 0)
        {
            sb.Append(';');
            var firstInput = 1 + layers.Count + (audioInput != null ? 1 : 0);
            for (var k = 0; k < soundList.Count; k++)
            {
                sb.Append($"[{firstInput + k}:a:0]{SoundFilter(soundList[k], offset)}[sp{k}]");
                if (k < soundList.Count - 1)
                {
                    sb.Append(';');
                }

                sources.Add(($"x{k}", $"[sp{k}]"));
            }
        }

        if (sources.Count > 0)
        {
            sb.Append(';');
            foreach (var (key, raw) in sources)
            {
                if (n > 1)
                {
                    sb.Append($"{raw}asplit={n}");
                    for (var i = 0; i < n; i++)
                    {
                        sb.Append($"[s{key}_{i}]");
                    }

                    sb.Append(';');
                }

                for (var i = 0; i < n; i++)
                {
                    var (s, e) = (pieces[i].Range.Start - offset, pieces[i].Range.End - offset);
                    var source = n > 1 ? $"[s{key}_{i}]" : raw;
                    sb.Append($"{source}atrim=start={F(s.TotalSeconds)}:end={F(e.TotalSeconds)},asetpts=PTS-STARTPTS{AudioSpeedFilter(pieces[i])}[a{key}_{i}];");
                }

                if (n > 1)
                {
                    for (var i = 0; i < n; i++)
                    {
                        sb.Append($"[a{key}_{i}]");
                    }

                    sb.Append($"concat=n={n}:v=0:a=1[t{key}];");
                }
                else
                {
                    sb.Append($"[a{key}_0]anull[t{key}];");
                }
            }

            if (sources.Count == 1)
            {
                sb.Append($"[t{sources[0].Key}]anull[a]");
            }
            else
            {
                foreach (var (key, _) in sources)
                {
                    sb.Append($"[t{key}]");
                }

                // normalize=0: Spuren nicht leiser machen, nur zusammenlegen (wie OBS-Spur 1)
                sb.Append($"amix=inputs={sources.Count}:duration=longest:normalize=0[a]");
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Ein Stück Bild ausschneiden und aufs Tempo bringen: Zeitstempel strecken/stauchen. Flüssige Zeitlupe rechnet
    /// Zwischenbilder (Bewegung wird geschätzt), sonst werden Bilder einfach länger gezeigt.
    /// </summary>
    public static string VideoPieceFilter(SpeedPiece piece, TimeSpan offset, double sourceFps)
    {
        var s = (piece.Range.Start - offset).TotalSeconds;
        var e = (piece.Range.End - offset).TotalSeconds;
        if (piece.IsNormal)
        {
            return $"trim=start={F(s)}:end={F(e)},setpts=PTS-STARTPTS";
        }

        // Sehr kurze Stücke (Stufen im Übergang) haben zu wenige Bilder dafür: dort Bilder einfach länger zeigen.
        if (piece.Smooth && piece.Speed < 1 && sourceFps > 1 && piece.Range.Duration.TotalSeconds >= MinSmoothSeconds)
        {
            // Zwischenbilder gibt es nur zwischen zwei echten Bildern: ein paar Bilder mehr nehmen
            // und danach genau auf die Länge abschneiden, sonst fehlt am Ende ein Stück.
            var length = piece.OutputDuration.TotalSeconds;
            return $"trim=start={F(s)}:end={F4(e + 3 / sourceFps)},setpts=(PTS-STARTPTS)/{F4(piece.Speed)}"
                + $",minterpolate=fps={F(sourceFps)}:mi_mode=mci:mc_mode=aobmc:me_mode=bidir:vsbmc=1,trim=end={F4(length)}";
        }

        return $"trim=start={F(s)}:end={F(e)},setpts=(PTS-STARTPTS)/{F4(piece.Speed)}";
    }

    /// <summary>
    /// Ton-Tempo eines Stücks (mit Komma vorne, leer bei normalem Tempo): atempo ändert die Geschwindigkeit,
    /// ohne die Tonhöhe zu ändern. Ein atempo geht nur bis 0,5×, darunter mehrere hintereinander.
    /// Danach genau auf die Länge des Bildes gebracht, damit Ton und Bild über viele Stücke nicht auseinanderlaufen.
    /// </summary>
    public static string AudioSpeedFilter(SpeedPiece piece)
    {
        if (piece.IsNormal)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var factor in TempoChain(piece.Speed))
        {
            sb.Append($",atempo={F4(factor)}");
        }

        var length = F4(piece.OutputDuration.TotalSeconds);
        sb.Append($",apad=whole_dur={length},atrim=end={length}");
        return sb.ToString();
    }

    /// <summary>Zerlegt ein Tempo in atempo-Schritte zwischen 0,5 und 100 (z.B. 0,2 = 0,5 · 0,4).</summary>
    public static IReadOnlyList<double> TempoChain(double speed)
    {
        var result = new List<double>();
        var rest = speed;
        while (rest < 0.5)
        {
            result.Add(0.5);
            rest /= 0.5;
        }

        result.Add(rest);
        return result;
    }

    /// <summary>
    /// FFmpeg-Concat-Liste für eine Bildfolge mit eigenen Zeiten (Untertitel): jedes Bild so lange, wie angegeben.
    /// Das letzte Bild steht nochmal ohne Dauer drin, sonst übernimmt FFmpeg dessen Dauer nicht.
    /// </summary>
    public static string ConcatList(IReadOnlyList<(string Path, double Duration)> frames)
    {
        static string Quote(string path) => "'" + path.Replace('\\', '/').Replace("'", "'\\''") + "'";
        var sb = new StringBuilder("ffconcat version 1.0\n");
        foreach (var (path, duration) in frames)
        {
            sb.Append($"file {Quote(path)}\nduration {F4(Math.Max(0.001, duration))}\n");
        }

        if (frames.Count > 0)
        {
            sb.Append($"file {Quote(frames[^1].Path)}\n");
        }

        return sb.ToString();
    }

    /// <summary>Kürzeste Stelle (im Original), für die Zwischenbilder berechnet werden.</summary>
    public const double MinSmoothSeconds = 0.2;

    private static string F4(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>Nur Objekte, die im exportierten Bereich überhaupt vorkommen.</summary>
    public static IReadOnlyList<OverlayLayer> VisibleLayers(IReadOnlyList<OverlayLayer>? overlays, TimeSpan offset, TimeSpan end) =>
        (overlays ?? Array.Empty<OverlayLayer>())
            .Where(o => o.End > offset.TotalSeconds && o.Start < end.TotalSeconds && o.Area.Width >= 2 && o.Area.Height >= 2)
            .ToList();

    /// <summary>
    /// Legt die Objekte der Reihe nach (hinten zuerst) übers Video. Eingang k+1 ist das Bild von Objekt k.
    /// Unschärfe: Bereich ausschneiden, verwischen, mit der Maske (gedrehte Form) zurücklegen.
    /// Gibt das Etikett des Ergebnisses zurück.
    /// </summary>
    private static string AppendOverlays(StringBuilder sb, IReadOnlyList<OverlayLayer> layers, TimeSpan offset, string current, bool aboveZoom)
    {
        for (var k = 0; k < layers.Count; k++)
        {
            var layer = layers[k];
            if (layer.AboveZoom != aboveZoom)
            {
                continue;
            }

            var a = layer.Area;
            var start = Math.Max(0, layer.Start - offset.TotalSeconds);
            var end = layer.End - offset.TotalSeconds;
            var enable = $"enable='between(t,{F(start)},{F(end)})'";
            var input = $"[{k + 1}:v]";
            if (layer.IsBlur)
            {
                sb.Append($"{current}split[o{k}a][o{k}b];");
                sb.Append($"[o{k}b]crop={a.Width}:{a.Height}:{a.X}:{a.Y},boxblur=luma_radius={layer.BlurRadius}:luma_power=2:{enable}[o{k}c];");
                sb.Append($"{input}format=gray[o{k}m];");
                sb.Append($"[o{k}c][o{k}m]alphamerge[o{k}d];");
                sb.Append($"[o{k}a][o{k}d]overlay={a.X}:{a.Y}:{enable}[ol{k}];");
            }
            else if (layer.IsSequence)
            {
                // Bildfolge beginnt beim Start des Objekts (darf vor dem Sprungpunkt liegen).
                var shift = layer.Start - offset.TotalSeconds;
                sb.Append($"{input}format=rgba,setpts=PTS-STARTPTS{(shift < 0 ? "-" : "+")}{F(Math.Abs(shift))}/TB[g{k}];");
                sb.Append($"{current}[g{k}]overlay={a.X}:{a.Y}:eof_action=pass:{enable}[ol{k}];");
            }
            else if (layer.IsAnimated)
            {
                // GIF beginnt beim Start des Objekts mit dem ersten Bild (wie in der Vorschau).
                sb.Append($"{input}setpts=PTS-STARTPTS+{F(start)}/TB[g{k}];");
                sb.Append($"{current}[g{k}]overlay={a.X}:{a.Y}:{enable}[ol{k}];");
            }
            else
            {
                sb.Append($"{current}{input}overlay={a.X}:{a.Y}:{enable}[ol{k}];");
            }

            current = $"[ol{k}]";
        }

        return current;
    }

    /// <summary>Sounds, die (zum Teil) im exportierten Bereich liegen und deren Datei da ist.</summary>
    public static List<SoundLayer> VisibleSounds(IReadOnlyList<SoundLayer>? sounds, TimeSpan offset, TimeSpan end) =>
        (sounds ?? Array.Empty<SoundLayer>())
            .Where(s => !string.IsNullOrEmpty(s.Path) && s.End > offset.TotalSeconds && s.Start < end.TotalSeconds && s.End - s.Start > 0.01)
            .ToList();

    /// <summary>
    /// Bereitet einen Sound so vor, dass er wie eine Tonspur des Clips aussieht: richtiges Stück aus der Datei,
    /// Ein-/Ausblenden, Lautstärke, dann an seine Stelle geschoben (Zeiten ab dem Sprungpunkt) und mit Stille
    /// endlos verlängert. Danach wird er genau wie die Spuren geschnitten (Schnitte, Zeitlupe).
    /// </summary>
    public static string SoundFilter(SoundLayer sound, TimeSpan offset)
    {
        var length = sound.End - sound.Start;
        var parts = new List<string>
        {
            $"atrim=start={F4(sound.Offset)}:duration={F4(length)}",
            "asetpts=PTS-STARTPTS",
            $"aformat=sample_rates={Media.AudioTrackCache.SampleRate}:channel_layouts=stereo",
        };
        if (sound.FadeIn > 0)
        {
            parts.Add($"afade=t=in:st=0:d={F4(sound.FadeIn)}");
        }

        if (sound.FadeOut > 0)
        {
            parts.Add($"afade=t=out:st={F4(Math.Max(0, length - sound.FadeOut))}:d={F4(sound.FadeOut)}");
        }

        if (Math.Abs(sound.Volume - 1) > 0.001)
        {
            parts.Add($"volume={F(sound.Volume)}");
        }

        // Fängt der Sound vor dem ersten behaltenen Bereich an: den Teil davor weglassen.
        var cut = offset.TotalSeconds - sound.Start;
        if (cut > 0.0005)
        {
            parts.Add($"atrim=start={F4(cut)}");
            parts.Add("asetpts=PTS-STARTPTS");
        }

        var delayMs = (int)Math.Round((sound.Start - offset.TotalSeconds) * 1000);
        if (delayMs > 0)
        {
            parts.Add($"adelay=delays={delayMs}:all=1");
        }

        parts.Add("apad");
        return string.Join(',', parts);
    }

    /// <summary>
    /// Filter für Lautstärke und stumme Stellen einer Spur, mit Komma am Ende (oder leer).
    /// Beispiel: "volume=1.5,asetnsamples=n=64:p=0,volume=0:enable='between(t,1.994,4)',".
    /// </summary>
    private const double MuteEdge = 0.006;

    public static string TrackGainFilter(TrackEdit edit, TimeSpan offset)
    {
        var sb = new StringBuilder();
        if (Math.Abs(edit.Volume - 1) > 0.001)
        {
            sb.Append($"volume={F(edit.Volume)},");
        }

        var muted = edit.Muted
            .Select(r => (Start: (r.Start - offset).TotalSeconds, End: (r.End - offset).TotalSeconds))
            .Where(r => r.End > 0)
            .Select(r => $"between(t,{F(Math.Max(0, r.Start - MuteEdge))},{F(r.End)})")
            .ToList();

        // Stellen mit geänderter Lautstärke: Faktor 10^(dB·w/20), w steigt am Anfang über den Übergang rein
        // von 0 auf 1 und fällt am Ende über den Übergang raus wieder ab (gleiche Kurve wie DuckRange.GainAt).
        var ducks = edit.Ducked
            .Select(d => (Start: (d.Range.Start - offset).TotalSeconds, End: (d.Range.End - offset).TotalSeconds, d.Db, Fades: d.Fades))
            .Where(d => d.End > 0)
            .Select(d => $"pow(10,{F(d.Db)}*{DuckWeight(d.Start, d.End, d.Fades.In, d.Fades.Out)}/20)")
            .ToList();

        if (muted.Count > 0 || ducks.Count > 0)
        {
            // Kleine Audio-Pakete (64 Samples), damit "stumm" fast auf die Millisekunde genau greift
            // und Übergänge glatt sind, plus ein paar Millisekunden Vorlauf gegen Knacken an der Kante.
            sb.Append("asetnsamples=n=64:p=0,");
        }

        if (ducks.Count > 0)
        {
            sb.Append($"volume='{string.Join('*', ducks)}':eval=frame,");
        }

        if (muted.Count > 0)
        {
            sb.Append($"volume=0:enable='{string.Join('+', muted)}',");
        }

        return sb.ToString();
    }

    /// <summary>FFmpeg-Ausdruck für den Anteil (0–1) der Änderung bei t, siehe DuckRange.WeightAt.</summary>
    private static string DuckWeight(double start, double end, double fadeIn, double fadeOut)
    {
        var up = fadeIn > 0 ? $"(t-{F(start)})/{F(fadeIn)}" : null;
        var down = fadeOut > 0 ? $"({F(end)}-t)/{F(fadeOut)}" : null;
        return (up, down) switch
        {
            (null, null) => $"between(t,{F(start)},{F(end)})",
            (null, _) => $"between(t,{F(start)},{F(end)})*clip({down},0,1)",
            (_, null) => $"between(t,{F(start)},{F(end)})*clip({up},0,1)",
            _ => $"clip(min({up},{down}),0,1)",
        };
    }

    /// <summary>Liest "out_time_us=..." aus der -progress-Ausgabe. Gibt null bei anderen Zeilen zurück.</summary>
    public static TimeSpan? ParseProgress(string line)
    {
        const string key = "out_time_us=";
        if (!line.StartsWith(key, StringComparison.Ordinal)
            || !long.TryParse(line.AsSpan(key.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us)
            || us < 0)
        {
            return null;
        }

        return TimeSpan.FromTicks(us * 10);
    }

    /// <summary>Freier Dateiname im Export-Ordner, z.B. "Replay … (Discord).mp4", "(Discord 2)".</summary>
    public static string OutputPath(string exportFolder, string clipPath, string suffix)
    {
        var name = Path.GetFileNameWithoutExtension(clipPath);
        var candidate = Path.Combine(exportFolder, $"{name} ({suffix}).mp4");
        for (var i = 2; File.Exists(candidate); i++)
        {
            candidate = Path.Combine(exportFolder, $"{name} ({suffix} {i}).mp4");
        }

        return candidate;
    }
}
