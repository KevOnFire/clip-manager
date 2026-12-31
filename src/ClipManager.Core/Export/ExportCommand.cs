using System.Globalization;
using System.Text;
using ClipManager.Core.Editing;
using ClipManager.Core.Media;

namespace ClipManager.Core.Export;

/// <summary>
/// Ein Objekt zum Einbrennen als fertig gezeichnetes PNG (macht die Oberfläche, genau wie in der Vorschau).
/// Liegt bei <paramref name="Area"/> im Bild (Originalauflösung), sichtbar von Start bis End (Sekunden im Original).
/// Unschärfe: Das PNG ist eine Maske (weiß = verwischen, schwarz = nicht) und BlurRadius &gt; 0.
/// Bewegtes Bild (GIF): FrameRate &gt; 0 und ImagePath ist ein Muster wie "objekt3_%04d.png" (Bilder ab 1),
/// das in Schleife läuft und beim Start des Objekts mit dem ersten Bild beginnt. FrameCount = Anzahl der Bilder
/// (0 = unbekannt), damit ein Export, der erst mitten im GIF anfängt, nicht unnötig viele Bilder überspringen muss.
/// </summary>
public sealed record OverlayLayer(string ImagePath, PixelRect Area, double Start, double End, int BlurRadius = 0, double FrameRate = 0, int FrameCount = 0)
{
    public bool IsBlur => BlurRadius > 0;

    public bool IsAnimated => FrameRate > 0 && !IsBlur;
}

/// <summary>
/// Ein eigener Sound zum Dazumischen: WAV-Datei, liegt im Clip von Start bis End (Sekunden im Original),
/// beginnt in der Datei bei Offset. Fades = tatsächliche Ein-/Ausblendzeiten.
/// KeepSpeed: läuft normal schnell weiter, auch wenn darunter eine Zeitlupe oder ein Zeitraffer liegt.
/// </summary>
public sealed record SoundLayer(string Path, double Start, double End, double Offset, double Volume, double FadeIn, double FadeOut, bool Loop, bool KeepSpeed = false)
{
    public static SoundLayer From(OverlayItem item)
    {
        // Mit KeepSpeed hängt die echte Länge vom Tempo ab, dann kürzt erst FreeSoundFilter die Übergänge.
        var (fadeIn, fadeOut) = item.KeepSpeed ? (item.FadeIn, item.FadeOut) : item.SoundFades;
        return new SoundLayer(item.SoundPath ?? "", item.Start, item.End, item.SoundOffset, item.Volume, fadeIn, fadeOut, item.Loop, item.KeepSpeed);
    }

    /// <summary>Zeitrechnung neben den Tempo-Stellen her, null wenn der Sound ganz normal mitläuft.</summary>
    public SoundTiming? FreeTiming(IReadOnlyList<SpeedRange>? speeds)
    {
        var item = new OverlayItem { Kind = OverlayKind.Sound, Start = Start, End = End, KeepSpeed = KeepSpeed };
        return speeds != null && SoundTiming.IsFree(item, speeds) ? new SoundTiming(item, speeds) : null;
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
        string? premixedAudio = null,
        SeparateAudio? separate = null)
    {
        if (ranges.Count == 0)
        {
            throw new ArgumentException(Tr("Es muss mindestens ein Bereich übrig bleiben.", "At least one part has to remain."), nameof(ranges));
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
        args.AddRange(OverlayInputArgs(layers, offset, (end - offset).TotalSeconds, sourceFps));

        // Spur 1 bleibt sie selbst: dann gibt es keinen gemeinsamen Mix, nur die einzelnen Spuren.
        var allSounds = sounds;
        if (separate is { MixFirst: false })
        {
            (audioTracks, sounds, premixedAudio) = (Array.Empty<TrackEdit>(), null, null);
        }

        // Ton mit VST-Plugins: Clippy hat ihn schon fertig gemischt (ab dem Sprungpunkt, eigene Sounds inklusive).
        // Dazu kommen nur noch Sounds, die ihr Tempo behalten: der fertige Mix wird ja noch langsamer/schneller gemacht.
        string? audioInput = null;
        if (premixedAudio != null && audioTracks.Count > 0)
        {
            audioInput = $"[{1 + layers.Count}:a:0]";
            audioTracks = new[] { new TrackEdit(0, true, 1, Array.Empty<TimeRange>()) };
            args.AddRange(new[] { "-i", premixedAudio });
            sounds = sounds?.Where(s => s.FreeTiming(speeds) != null).ToList();
        }

        // Eigene Sounds als weitere Quellen (nach den Objekt-Bildern). Wiederholen = Datei endlos.
        var soundLayers = VisibleSounds(sounds, offset, end);
        AddSoundInputs(args, soundLayers);

        var filter = BuildFilter(ranges, offset, audioTracks, plan, sourceHeight, sourceFps, layers, zooms, sourceWidth, speeds, soundLayers, audioInput);
        var hasMix = audioTracks.Count + soundLayers.Count > 0;
        IReadOnlyList<SoundLayer> stemSounds = Array.Empty<SoundLayer>();
        if (separate != null)
        {
            // Die einzelnen Spuren: Plugin-WAVs und eigene Sounds nochmal als eigene Quellen hinten dran.
            var next = 1 + layers.Count + (audioInput != null ? 1 : 0) + soundLayers.Count;
            var premixInput = next;
            foreach (var stem in separate.Stems.Where(s => s.Premixed != null))
            {
                args.AddRange(new[] { "-i", stem.Premixed! });
                next++;
            }

            stemSounds = separate.SoundTrack ? VisibleSounds(allSounds, offset, end) : stemSounds;
            AddSoundInputs(args, stemSounds);
            filter += ";" + StemFilter(ranges, offset, separate, speeds, premixInput, stemSounds, next);
        }

        args.AddRange(new[]
        {
            "-filter_complex", filter,
            "-map", "[v]",
        });

        var titles = new List<string?>();
        if (hasMix)
        {
            args.AddRange(new[] { "-map", "[a]" });
            titles.Add(separate?.MixTitle);
        }

        if (separate != null)
        {
            for (var i = 0; i < separate.Stems.Count; i++)
            {
                args.AddRange(new[] { "-map", $"[stem{i}]" });
                titles.Add(separate.Stems[i].Title);
            }

            if (stemSounds.Count > 0)
            {
                args.AddRange(new[] { "-map", "[stemx]" });
                titles.Add(Tr("Eigene Sounds", "Own sounds"));
            }
        }

        if (titles.Count > 0)
        {
            args.AddRange(new[] { "-c:a", "aac", "-b:a", $"{plan.AudioKbps}k", "-ac", "2" });
        }

        args.AddRange(EncoderArgs(encoder, plan.VideoKbps));
        args.AddRange(KeyframeArgs(encoder));
        args.AddRange(new[] { "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-map_metadata", "-1" });
        for (var i = 0; i < titles.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(titles[i]))
            {
                // Einen Titel schreibt FFmpeg bei Tonspuren in MP4 nicht mit, diesen Namen schon
                args.AddRange(new[] { $"-metadata:s:a:{i}", $"handler_name={AudioTrackInfo.NamePrefix}{titles[i]}" });
            }

            if (titles.Count > 1)
            {
                // Andere Programme sollen Spur 1 nehmen
                args.AddRange(new[] { $"-disposition:a:{i}", i == 0 ? "default" : "0" });
            }
        }

        args.AddRange(new[] { "-y", output });
        return args;
    }

    /// <summary>Sekunden zwischen zwei Schlüsselbildern.</summary>
    public const int KeyframeSeconds = 1;

    /// <summary>
    /// Jede Sekunde ein echtes Schlüsselbild (IDR). Ohne diese Angaben setzte NVENC nur das allererste, der Windows-Player
    /// konnte dann nirgends einsteigen: nach dem Ersetzen stand das Bild 3–4 s als dunkle Fläche mit Resten da, und jeder
    /// Sprung in der Zeitleiste rechnete ab dem Anfang des Clips (Kev, 31.12.2026).
    /// </summary>
    private static IEnumerable<string> KeyframeArgs(VideoEncoder encoder)
    {
        yield return "-force_key_frames";
        yield return $"expr:gte(t,n_forced*{KeyframeSeconds})";
        yield return encoder == VideoEncoder.Amd ? "-forced_idr" : "-forced-idr";
        yield return "1";
    }

    private static void AddSoundInputs(List<string> args, IReadOnlyList<SoundLayer> sounds)
    {
        foreach (var sound in sounds)
        {
            if (sound.Loop)
            {
                args.AddRange(new[] { "-stream_loop", "-1" });
            }

            args.AddRange(new[] { "-i", sound.Path });
        }
    }

    /// <summary>
    /// Die einzelnen Tonspuren neben dem Mix, genauso geschnitten und im selben Tempo: "[stem0]", "[stem1]" …, eigene Sounds
    /// zusammen in "[stemx]". <paramref name="premixInput"/> / <paramref name="soundInput"/> = Nummer der ersten Quelle.
    /// </summary>
    private static string StemFilter(
        IReadOnlyList<TimeRange> ranges, TimeSpan offset, SeparateAudio separate, IReadOnlyList<SpeedRange>? speeds, int premixInput, IReadOnlyList<SoundLayer> sounds, int soundInput)
    {
        var sb = new StringBuilder();
        var pieces = PiecesOf(ranges, speeds);
        for (var i = 0; i < separate.Stems.Count; i++)
        {
            var stem = separate.Stems[i];
            var raw = stem.Silent ? TrackSource(new TrackEdit(stem.Edit.Index, true, 0, Array.Empty<TimeRange>()), offset)
                : stem.Premixed != null ? $"[{premixInput++}:a:0]{TrackGainFilter(stem.Edit, offset)}"
                : TrackSource(stem.Edit, offset);
            AppendAudioPieces(sb, $"m{i}", raw, pieces, offset);
            sb.Append($"[tm{i}]anull[stem{i}];");
        }

        if (sounds.Count > 0)
        {
            AppendMix(sb, new List<(string, string)>(), sounds, "mx", soundInput, ranges, pieces, offset, speeds, "stemx");
        }

        return sb.ToString().TrimEnd(';');
    }

    /// <summary>Stücke mit festem Tempo (ohne Zeitlupe/Zeitraffer genau die behaltenen Bereiche).</summary>
    private static IReadOnlyList<SpeedPiece> PiecesOf(IReadOnlyList<TimeRange> ranges, IReadOnlyList<SpeedRange>? speeds)
    {
        var pieces = speeds is { Count: > 0 } ? SpeedMap.Pieces(ranges, speeds) : Array.Empty<SpeedPiece>();
        return pieces.Count > 0 ? pieces : ranges.Select(r => new SpeedPiece(r, 1, false)).ToList();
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
        string? audioInput = null,
        string? afterEffects = null,
        string? colorSpace = null)
    {
        var sb = new StringBuilder();

        var pieces = PiecesOf(ranges, speeds);
        var changesSpeed = pieces.Any(p => !p.IsNormal);
        var n = pieces.Count;

        // Objekte zuerst ins ganze Video (Zeiten ab dem Sprungpunkt), danach schneiden.
        var videoSource = "[0:v]";
        if (VideoColor.Filter(colorSpace) is { } color)
        {
            sb.Append($"{videoSource}{color}[src];");
            videoSource = "[src]";
        }

        var layers = overlays ?? Array.Empty<OverlayLayer>();
        if (layers.Count > 0)
        {
            videoSource = AppendOverlays(sb, layers, offset, videoSource, colorSpace: colorSpace);
        }

        // Zoom nach den Objekten (sie zoomen mit, wie in der Vorschau), vor dem Schneiden.
        var width = sourceWidth > 0 ? sourceWidth : (int)Math.Round(sourceHeight * 16 / 9.0);
        if (ZoomPath.Filter(zooms, offset.TotalSeconds, width, sourceHeight, sourceFps) is { } zoom)
        {
            // Vorher auf gleichmäßige Bilder bringen. "zoompan" zählt nur Bilder (bei schwankender Bildrate liefe das Bild
            // dem Ton davon) und meldet das Ende des Videos sonst in der falschen Zeiteinheit: Kam danach noch ein "fps="
            // (Discord mit weniger Bildern, Zeitlupe, GIF), wurde das letzte Bild stundenlang wiederholt und der Export
            // wurde nie fertig. Danach wieder feine Zeiten ("settb"): "zoompan" rechnet nur in ganzen Bildern, die
            // Übergänge einer Zeitlupe würden dadurch zu kurz und das Bild liefe dem Ton davon. "start_time=0": Kommt das
            // erste Bild erst etwas nach dem Sprungpunkt (Lücke bei schwankender Bildrate), steht es so lange da.
            // "setpts": Beginnt der Clip zwischen zwei Bildern, lägen sonst alle gleich knapp neben der Kante zum nächsten
            // Platz. Mit gerundeten Zeiten (MKV) fiele dann mal eins doppelt an und mal eins weg, das ruckelt.
            var even = F(sourceFps > 1 ? sourceFps : 60);
            sb.Append($"{videoSource}settb=AVTB,setpts='PTS-STARTPTS+round(STARTPTS*TB*{even})/{even}/TB',fps={even}:start_time=0,{zoom},settb=AVTB[zm];");
            videoSource = "[zm]";
        }

        // Noch vor dem Schneiden (z.B. GIF: gleich klein rechnen, dann laufen Schnitte und Zeitlupe auf wenigen Pixeln).
        if (!string.IsNullOrEmpty(afterEffects))
        {
            sb.Append($"{videoSource}{afterEffects}[fx];");
            videoSource = "[fx]";
        }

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
            post.Add(EvenFps(plan.Fps));
        }
        else if (changesSpeed && sourceFps > 1)
        {
            // Zeitraffer liefert mehr Bilder pro Sekunde, Zeitlupe weniger: gleichmäßig auf die Bildrate bringen.
            post.Add(EvenFps(sourceFps));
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
            var raw = audioInput ?? TrackSource(edit, offset);
            sources.Add((edit.Index.ToString(CultureInfo.InvariantCulture), raw));
        }

        if (sources.Count + soundList.Count > 0)
        {
            sb.Append(';');
            AppendMix(sb, sources, soundList, "x", 1 + layers.Count + (audioInput != null ? 1 : 0), ranges, pieces, offset, speeds, "a");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Spuren und eigene Sounds schneiden, aufs Tempo bringen und zu "[<paramref name="output"/>]" zusammenlegen.
    /// Sounds kommen aus den Quellen ab <paramref name="firstInput"/>, <paramref name="soundKey"/> hält ihre Namen auseinander.
    /// </summary>
    private static void AppendMix(
        StringBuilder sb,
        List<(string Key, string Raw)> sources,
        IReadOnlyList<SoundLayer> sounds,
        string soundKey,
        int firstInput,
        IReadOnlyList<TimeRange> ranges,
        IReadOnlyList<SpeedPiece> pieces,
        TimeSpan offset,
        IReadOnlyList<SpeedRange>? speeds,
        string output)
    {
        var finished = new List<string>(); // schon geschnitten und an ihrem Platz (Sounds, die ihr Tempo behalten)
        for (var k = 0; k < sounds.Count; k++)
        {
            var input = $"[{firstInput + k}:a:0]";
            var key = $"{soundKey}{k}";
            if (sounds[k].FreeTiming(speeds) is { } timing)
            {
                sb.Append($"{FreeSoundFilter(sounds[k], timing, ranges, pieces, input, key)};");
                finished.Add(key);
            }
            else
            {
                sb.Append($"{input}{SoundFilter(sounds[k], offset)}[p{key}];");
                sources.Add((key, $"[p{key}]"));
            }
        }

        foreach (var (key, raw) in sources)
        {
            AppendAudioPieces(sb, key, raw, pieces, offset);
        }

        var keys = sources.Select(s => s.Key).Concat(finished).ToList();
        if (keys.Count == 1)
        {
            sb.Append($"[t{keys[0]}]anull[{output}]");
            return;
        }

        foreach (var key in keys)
        {
            sb.Append($"[t{key}]");
        }

        // normalize=0: Spuren nicht leiser machen, nur zusammenlegen (wie OBS-Spur 1)
        sb.Append($"amix=inputs={keys.Count}:duration=longest:normalize=0[{output}]");
    }

    /// <summary>
    /// Nur der Ton einer Spur aus den behaltenen Bereichen (mit Zeitlupe/Zeitraffer), ohne Bild. Ergebnis heißt "[a]".
    /// <paramref name="premixed"/>: Eingang 0 ist schon der fertige Ton (mit Plugins) und beginnt bei <paramref name="offset"/>.
    /// </summary>
    public static string TrackFilter(
        IReadOnlyList<TimeRange> ranges, TimeSpan offset, TrackEdit track, IReadOnlyList<SpeedRange>? speeds, bool premixed)
    {
        var sb = new StringBuilder();
        var pieces = PiecesOf(ranges, speeds);
        AppendAudioPieces(sb, "s", premixed ? "[0:a:0]" : TrackSource(track, offset), pieces, offset);
        return sb.Append("[ts]anull[a]").ToString();
    }

    /// <summary>Eine Tonspur mit Lautstärke und stummen Stellen, noch nicht geschnitten.</summary>
    private static string TrackSource(TrackEdit edit, TimeSpan offset) =>
        $"[0:a:{edit.Index}]{AudioTrackCache.FillStart},{TrackGainFilter(edit, offset)}";

    /// <summary>Eine Tonquelle in die Stücke schneiden, aufs Tempo bringen und wieder aneinanderhängen: Ergebnis "[t&lt;key&gt;]".</summary>
    private static void AppendAudioPieces(StringBuilder sb, string key, string raw, IReadOnlyList<SpeedPiece> pieces, TimeSpan offset)
    {
        var n = pieces.Count;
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

    /// <summary>Kürzeste Stelle (im Original), für die Zwischenbilder berechnet werden.</summary>
    public const double MinSmoothSeconds = 0.2;

    private static string F4(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    internal static string F6(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>Nur Objekte, die im exportierten Bereich überhaupt vorkommen.</summary>
    public static IReadOnlyList<OverlayLayer> VisibleLayers(IReadOnlyList<OverlayLayer>? overlays, TimeSpan offset, TimeSpan end) =>
        (overlays ?? Array.Empty<OverlayLayer>())
            .Where(o => o.End > offset.TotalSeconds && o.Start < end.TotalSeconds && o.Area.Width >= 2 && o.Area.Height >= 2)
            .ToList();

    /// <summary>
    /// Quellen für die Objekt-Bilder (je ein "-i", Reihenfolge wie <paramref name="layers"/>), jede so lang wie der Export
    /// (<paramref name="length"/> Sekunden ab dem Sprungpunkt) plus Reserve. Ein GIF, das schon vor dem Sprungpunkt
    /// läuft, wird um die Bilder verlängert, die <see cref="AppendOverlays"/> vorne wegwirft.
    /// </summary>
    public static IEnumerable<string> OverlayInputArgs(IReadOnlyList<OverlayLayer> layers, TimeSpan offset, double length, double sourceFps)
    {
        foreach (var layer in layers)
        {
            var rate = layer.IsAnimated ? layer.FrameRate : sourceFps > 1 ? sourceFps : 60;
            var skipped = layer.IsAnimated ? GifSkip(layer, offset).Frames / rate : 0;
            foreach (var arg in new[] { "-framerate", F(rate), "-loop", "1", "-t", F(length + 1 + skipped), "-i", layer.ImagePath })
            {
                yield return arg;
            }
        }
    }

    /// <summary>
    /// Auf <paramref name="fps"/> Bilder pro Sekunde bringen, ohne dass es ruckelt. Nach Schnitten, Zoom oder aus MKV sind
    /// die Bildzeiten gerundet. Aus 60 Bildern werden 30: jedes zweite läge genau auf der Kante zwischen zwei Plätzen, und
    /// mal käme das Bild davor, mal das danach (Abstände 1, 2, 3 statt immer 2). Eine Tausendstelsekunde weiter ist es
    /// immer dieselbe Seite. "settb" vorher, sonst ginge die Tausendstel bei groben Zeiten verloren.
    /// <paramref name="visible"/>: genau das Bild, das zu dem Zeitpunkt zu sehen ist (GIF), sonst das nächstgelegene.
    /// </summary>
    internal static string EvenFps(double fps, bool visible = false) =>
        visible ? $"settb=AVTB,setpts=PTS-0.001/TB,fps={F(fps)}:round=up" : $"settb=AVTB,setpts=PTS+0.001/TB,fps={F(fps)}";

    /// <summary>
    /// Läuft ein GIF schon vor dem Sprungpunkt: so viele Bilder vorne weglassen (Frames, bei bekannter Länge nur
    /// innerhalb einer Runde) und den Rest so verschieben (Shift, Sekunden), dass beim Sprungpunkt dasselbe Bild zu sehen
    /// ist wie in der Vorschau (<see cref="Media.GifAnimation.FrameAt"/>). Sonst (0, 0).
    /// </summary>
    internal static (long Frames, double Shift) GifSkip(OverlayLayer layer, TimeSpan offset)
    {
        var late = offset.TotalSeconds - layer.Start;
        if (!layer.IsAnimated || late <= 0)
        {
            return (0, 0);
        }

        var exact = late * layer.FrameRate;
        var frames = (long)Math.Floor(exact + 1e-6);
        var shift = Math.Max(0, exact - frames) / layer.FrameRate;
        if (layer.FrameCount > 0)
        {
            frames %= layer.FrameCount;
        }

        return (frames, shift);
    }

    /// <summary>
    /// Legt die Objekte der Reihe nach (hinten zuerst) übers Video. Eingang <paramref name="firstInput"/>+k ist das Bild
    /// von Objekt k. Unschärfe: Bereich ausschneiden, verwischen, mit der Maske (gedrehte Form) zurücklegen.
    /// Zeiten zählen ab <paramref name="offset"/> (dem Sprungpunkt im Original). Gibt das Etikett des Ergebnisses zurück.
    /// <paramref name="fullColor"/>: mit voller Farbauflösung (4:4:4) drüberlegen, dann sind bunte Kanten scharf
    /// (Standbild). Videos haben sowieso nur die halbe. <paramref name="colorSpace"/>: Farbraum des Videos, dann werden
    /// die Objekt-Farben ausdrücklich damit umgerechnet (ältere FFmpeg-Versionen nehmen sonst immer BT.601).
    /// </summary>
    internal static string AppendOverlays(
        StringBuilder sb,
        IReadOnlyList<OverlayLayer> layers,
        TimeSpan offset,
        string source = "[0:v]",
        int firstInput = 1,
        bool fullColor = false,
        string? colorSpace = null)
    {
        var current = source;
        var pixels = fullColor ? ":format=yuv444" : "";
        var convert = VideoColor.ScaleMatrix(colorSpace) is { } matrix
            ? $"scale=out_color_matrix={matrix}:out_range=tv,format={(fullColor ? "yuva444p" : "yuva420p")}"
            : null;
        for (var k = 0; k < layers.Count; k++)
        {
            var layer = layers[k];
            var a = layer.Area;
            var start = Math.Max(0, layer.Start - offset.TotalSeconds);
            var end = layer.End - offset.TotalSeconds;
            var enable = $"enable='between(t,{F(start)},{F(end)})'";
            var input = $"[{k + firstInput}:v]";
            if (layer.IsBlur)
            {
                sb.Append($"{current}split[o{k}a][o{k}b];");
                sb.Append($"[o{k}b]crop={a.Width}:{a.Height}:{a.X}:{a.Y},boxblur=luma_radius={layer.BlurRadius}:luma_power=2:{enable}[o{k}c];");
                sb.Append($"{input}format=gray[o{k}m];");
                sb.Append($"[o{k}c][o{k}m]alphamerge[o{k}d];");
                sb.Append($"[o{k}a][o{k}d]overlay={a.X}:{a.Y}{pixels}:{enable}[ol{k}];");
            }
            else if (layer.IsAnimated)
            {
                // GIF beginnt beim Start des Objekts mit dem ersten Bild (wie in der Vorschau). Lief es vor dem
                // Sprungpunkt schon: vorne Bilder weglassen, sonst finge es hier wieder beim ersten Bild an.
                // Feine Zeiten ("settb"): Einzelbilder zählen sonst in ganzen Bildern, und die Verschiebung um einen
                // Bruchteil davon fiele weg (das GIF liefe bis zu ein Bild voraus).
                var (skip, shift) = GifSkip(layer, offset);
                var after = convert != null ? "," + convert : "";
                if (skip > 0 || shift > 0)
                {
                    sb.Append($"{input}settb=AVTB,trim=start_frame={skip},setpts='max(0,PTS-STARTPTS-{F6(shift)}/TB)'{after}[g{k}];");
                }
                else
                {
                    sb.Append($"{input}settb=AVTB,setpts=PTS-STARTPTS+{F(start)}/TB{after}[g{k}];");
                }

                sb.Append($"{current}[g{k}]overlay={a.X}:{a.Y}{pixels}:{enable}[ol{k}];");
            }
            else
            {
                if (convert != null)
                {
                    sb.Append($"{input}{convert}[p{k}];");
                    input = $"[p{k}]";
                }

                sb.Append($"{current}{input}overlay={a.X}:{a.Y}{pixels}:{enable}[ol{k}];");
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
        var parts = new List<string> { SoundBody(sound, sound.End - sound.Start, sound.FadeIn, sound.FadeOut) };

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
            // Zeiten danach neu zählen: kam davor ein atrim (Sound mitten aus der Datei), stimmten sie nicht. Die Stille ging
            // verloren und der Sound lief am Anfang, oder FFmpeg brach ganz ab
            parts.Add($"adelay=delays={delayMs}:all=1");
            parts.Add("asetpts=N/SR/TB");
        }

        parts.Add("apad");
        return string.Join(',', parts);
    }

    /// <summary>Das richtige Stück aus der Datei mit Ein-/Ausblenden und Lautstärke, Zeiten ab 0.</summary>
    private static string SoundBody(SoundLayer sound, double length, double fadeIn, double fadeOut)
    {
        var parts = new List<string>
        {
            $"atrim=start={F4(sound.Offset)}:duration={F4(length)}",
            "asetpts=PTS-STARTPTS",
            $"aformat=sample_rates={Media.AudioTrackCache.SampleRate}:channel_layouts=stereo",
        };
        if (fadeIn > 0)
        {
            parts.Add($"afade=t=in:st=0:d={F4(fadeIn)}");
        }

        if (fadeOut > 0)
        {
            parts.Add($"afade=t=out:st={F4(Math.Max(0, length - fadeOut))}:d={F4(fadeOut)}");
        }

        if (Math.Abs(sound.Volume - 1) > 0.001)
        {
            parts.Add($"volume={F(sound.Volume)}");
        }

        return string.Join(',', parts);
    }

    /// <summary>
    /// Ein Sound, der sein Tempo behält: erst komplett in seiner echten Länge fertig machen (Ein-/Ausblenden, Lautstärke),
    /// dann pro behaltenem Bereich das passende Stück an die Stelle im fertigen Clip schieben. Rausgeschnittenes fällt weg
    /// wie bei allen anderen Sounds. Ergebnis [t<paramref name="key"/>], so lang wie der fertige Clip.
    /// </summary>
    internal static string FreeSoundFilter(
        SoundLayer sound,
        SoundTiming timing,
        IReadOnlyList<TimeRange> ranges,
        IReadOnlyList<SpeedPiece> pieces,
        string input,
        string key)
    {
        var length = timing.Total;
        var (fadeIn, fadeOut) = OverlayItem.FadesWithin(sound.FadeIn, sound.FadeOut, length);
        var parts = new List<(double From, double Length, double At)>();
        foreach (var range in ranges)
        {
            var start = Math.Max(range.Start.TotalSeconds, sound.Start);
            var end = Math.Min(range.End.TotalSeconds, sound.End);
            var from = timing.ElapsedAt(start);
            var duration = timing.ElapsedAt(end) - from;
            if (end > start && duration > 0.0005)
            {
                parts.Add((from, duration, SpeedMap.ToOutput(pieces, TimeSpan.FromSeconds(start)).TotalSeconds));
            }
        }

        var fill = $"apad,atrim=end={F4(SpeedMap.OutputDuration(pieces).TotalSeconds)}[t{key}]";
        var sb = new StringBuilder($"{input}{SoundBody(sound, length, fadeIn, fadeOut)}");
        if (parts.Count == 0)
        {
            return sb.Append($",volume=0,{fill}").ToString(); // liegt komplett in etwas Rausgeschnittenem
        }

        if (parts.Count > 1)
        {
            sb.Append($",asplit={parts.Count}");
            for (var i = 0; i < parts.Count; i++)
            {
                sb.Append($"[f{key}_{i}]");
            }

            sb.Append(';');
        }
        else
        {
            sb.Append(',');
        }

        for (var i = 0; i < parts.Count; i++)
        {
            var (from, duration, at) = parts[i];
            var delay = (int)Math.Round(at * 1000);
            sb.Append(parts.Count > 1 ? $"[f{key}_{i}]" : "");
            sb.Append($"atrim=start={F4(from)}:duration={F4(duration)},asetpts=PTS-STARTPTS");
            sb.Append(delay > 0 ? $",adelay=delays={delay}:all=1,asetpts=N/SR/TB" : "");
            sb.Append(parts.Count > 1 ? $"[g{key}_{i}];" : ",");
        }

        if (parts.Count > 1)
        {
            for (var i = 0; i < parts.Count; i++)
            {
                sb.Append($"[g{key}_{i}]");
            }

            sb.Append($"amix=inputs={parts.Count}:duration=longest:normalize=0,");
        }

        return sb.Append(fill).ToString();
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

    /// <summary>
    /// Freier Dateiname im Export-Ordner, z.B. "Replay … (Discord).mp4", "(Discord 2)".
    /// <paramref name="extension"/> mit Punkt, z.B. ".gif" oder ".png".
    /// </summary>
    public static string OutputPath(string exportFolder, string clipPath, string suffix, string extension = ".mp4")
    {
        var name = Path.GetFileNameWithoutExtension(clipPath);
        var candidate = Path.Combine(exportFolder, $"{name} ({suffix}){extension}");
        for (var i = 2; File.Exists(candidate); i++)
        {
            candidate = Path.Combine(exportFolder, $"{name} ({suffix} {i}){extension}");
        }

        return candidate;
    }

    /// <summary>Freier Dateiname ohne Zusatz, z.B. "Replay ….gif", dann "Replay … (2).gif".</summary>
    public static string FreePath(string folder, string name, string extension)
    {
        var candidate = Path.Combine(folder, name + extension);
        for (var i = 2; File.Exists(candidate); i++)
        {
            candidate = Path.Combine(folder, $"{name} ({i}){extension}");
        }

        return candidate;
    }
}
