using System.Globalization;
using System.Text.Json;

namespace ClipManager.Core.Media;

public sealed record AudioTrackInfo(int Index, string? Title, int Channels)
{
    /// <summary>
    /// So beginnt „handler_name“ bei Clips, die Clippy geschrieben hat. Bei anderen steht dort nur, welches Programm es war,
    /// das ist kein Name für eine Spur.
    /// </summary>
    public const string NamePrefix = "Clippy: ";
}

/// <summary>Technische Infos zu einem Clip, gelesen mit ffprobe.</summary>
public sealed record MediaInfo(
    TimeSpan Duration,
    int Width,
    int Height,
    double Fps,
    IReadOnlyList<AudioTrackInfo> AudioTracks)
{
    private const double MaxPlausibleFps = 480;

    /// <summary>Wo das Bild aufhört (der Ton kann länger gehen). Null = unbekannt, z. B. aus der Datenbank der Bibliothek.</summary>
    public TimeSpan? VideoEnd { get; init; }

    /// <summary>Liest die JSON-Ausgabe von "ffprobe -print_format json -show_format -show_streams".</summary>
    public static MediaInfo? ParseFfprobeJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var duration = TimeSpan.Zero;
            if (root.TryGetProperty("format", out var format) && TryGetDouble(format, "duration", out var seconds))
            {
                duration = TimeSpan.FromSeconds(seconds);
            }

            TimeSpan? videoEnd = null;
            int width = 0, height = 0;
            double fps = 0;
            var audio = new List<AudioTrackInfo>();

            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    var type = stream.TryGetProperty("codec_type", out var t) ? t.GetString() : null;
                    if (type == "video" && width == 0 && !IsAttachedPicture(stream))
                    {
                        width = stream.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                        height = stream.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                        fps = ParseRate(stream, "avg_frame_rate");
                        if (fps <= 0)
                        {
                            fps = ParseRate(stream, "r_frame_rate");
                        }

                        // WebM aus dem Browser hat keine feste Bildrate, dann steht hier 1000 (= Zeiteinheit der Datei).
                        if (fps > MaxPlausibleFps)
                        {
                            fps = 60;
                        }

                        videoEnd = ReadVideoEnd(stream, format);

                        if (duration == TimeSpan.Zero && TryGetDouble(stream, "duration", out var streamSeconds))
                        {
                            duration = TimeSpan.FromSeconds(streamSeconds);
                        }
                    }
                    else if (type == "audio")
                    {
                        var channels = stream.TryGetProperty("channels", out var c) ? c.GetInt32() : 0;
                        string? title = null;
                        if (stream.TryGetProperty("tags", out var tags))
                        {
                            title = tags.TryGetProperty("title", out var tt) ? tt.GetString()
                                : tags.TryGetProperty("handler_name", out var handler) && handler.GetString() is { } name
                                    && name.StartsWith(AudioTrackInfo.NamePrefix, StringComparison.Ordinal) ? name[AudioTrackInfo.NamePrefix.Length..]
                                : null;
                        }

                        audio.Add(new AudioTrackInfo(audio.Count, string.IsNullOrWhiteSpace(title) ? null : title, channels));
                    }
                }
            }

            return new MediaInfo(duration, width, height, fps, audio) { VideoEnd = videoEnd };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static TimeSpan? ReadVideoEnd(JsonElement stream, JsonElement format)
    {
        var clipStart = 0.0;
        if (format.ValueKind == JsonValueKind.Object)
        {
            TryGetDouble(format, "start_time", out clipStart);
        }

        if (TryGetDouble(stream, "duration", out var length) && length > 0)
        {
            TryGetDouble(stream, "start_time", out var start);
            return TimeSpan.FromSeconds(Math.Max(0, start - clipStart + length));
        }

        // MKV: Ende des Bildes als Text „00:00:06.021000000“ (.NET liest höchstens 7 Stellen hinter dem Komma)
        if (stream.TryGetProperty("tags", out var tags) && tags.TryGetProperty("DURATION", out var tag)
            && tag.GetString() is { Length: > 0 } text
            && TimeSpan.TryParse(text.Length > 16 ? text[..16] : text, CultureInfo.InvariantCulture, out var end)
            && end > TimeSpan.Zero)
        {
            return end;
        }

        return null;
    }

    private static bool IsAttachedPicture(JsonElement stream) =>
        stream.TryGetProperty("disposition", out var d)
        && d.TryGetProperty("attached_pic", out var a)
        && a.ValueKind == JsonValueKind.Number
        && a.GetInt32() == 1;

    private static bool TryGetDouble(JsonElement element, string name, out double value)
    {
        value = 0;
        if (!element.TryGetProperty(name, out var p))
        {
            return false;
        }

        return p.ValueKind switch
        {
            JsonValueKind.Number => p.TryGetDouble(out value),
            JsonValueKind.String => double.TryParse(p.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            _ => false,
        };
    }

    private static double ParseRate(JsonElement stream, string name)
    {
        if (!stream.TryGetProperty(name, out var p) || p.GetString() is not { } text)
        {
            return 0;
        }

        var parts = text.Split('/');
        if (parts.Length == 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den)
            && den > 0)
        {
            return Math.Round(num / den, 2);
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain) ? plain : 0;
    }
}

/// <summary>Liest <see cref="MediaInfo"/> über ffprobe.</summary>
public sealed class MediaInfoReader
{
    private readonly IProcessRunner _runner;

    public MediaInfoReader(IProcessRunner runner)
    {
        _runner = runner;
    }

    public async Task<MediaInfo?> ReadAsync(string ffprobePath, string file, CancellationToken cancellationToken = default)
    {
        var result = await _runner.RunAsync(
            ffprobePath,
            new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", file },
            TimeSpan.FromSeconds(30),
            cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            Log.Error($"ffprobe für \"{file}\" fehlgeschlagen (Exit {result.ExitCode}): {result.StdErr.Trim()}");
            return null;
        }

        var info = MediaInfo.ParseFfprobeJson(result.StdOut);
        return info is { Width: > 0 } && info.Duration <= TimeSpan.Zero
            ? info with { Duration = await MeasureDurationAsync(ffprobePath, file, cancellationToken).ConfigureAwait(false) }
            : info;
    }

    /// <summary>
    /// Manche WebMs (Browser-Aufnahmen, Streams) verraten ihre Länge nicht. Dann einmal durchgehen und das Ende
    /// des letzten Bildes oder Tons nehmen (ohne es zu entpacken, geht deshalb schnell).
    /// </summary>
    private async Task<TimeSpan> MeasureDurationAsync(string ffprobePath, string file, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _runner.RunAsync(
                ffprobePath,
                new[] { "-v", "error", "-show_entries", "packet=pts_time,duration_time", "-of", "csv=p=0", file },
                TimeSpan.FromSeconds(60),
                cancellationToken).ConfigureAwait(false);
            var last = result.StdOut.Split('\n')
                .Select(line => line.Trim().Split(',')
                    .Sum(part => double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : 0))
                .DefaultIfEmpty(0)
                .Max();
            return TimeSpan.FromSeconds(Math.Max(0, last));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TimeSpan.Zero;
        }
    }
}
