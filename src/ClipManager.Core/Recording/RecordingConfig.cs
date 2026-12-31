using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ClipManager.Core.Storage;

namespace ClipManager.Core.Recording;

/// <summary>
/// Einstellungen von Clippys eigener Aufnahme (ohne OBS). Liegt als <c>%AppData%\ClipManager\aufnahme.json</c>, nur Clippy schreibt sie, das
/// Aufnahme-Programm liest sie. Die Werte in den <c>settings</c> heißen genau wie in OBS, so passt alles 1:1.
/// </summary>
public sealed class RecordingConfig
{
    public const string FileName = "aufnahme.json";

    /// <summary>So viele Tonspuren kann ein Clip haben.</summary>
    public const int MaxTracks = 6;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public RecordingVideo Video { get; set; } = new();
    public RecordingEncoder Encoder { get; set; } = new();
    public RecordingAudio Audio { get; set; } = new();
    public List<RecordingSource> Sources { get; set; } = [];
    public RecordingClip Clip { get; set; } = new();
    public RecordingHotkeys Hotkeys { get; set; } = new();

    /// <summary>exe-Namen, die nie als Spiel gelten sollen.</summary>
    public List<string> NotGames { get; set; } = [];

    /// <summary>exe-Namen, die immer als Spiel gelten, auch im normalen Fenster.</summary>
    public List<string> AlwaysGames { get; set; } = [];

    /// <summary>Programme im Vollbild auch dann als Spiel nehmen, wenn Clippy sie nicht kennt.</summary>
    public bool UnknownFullscreen { get; set; } = true;

    /// <summary>Läuft OBS, ruht die eigene Aufnahme: Pro Spiel kommt nur eins von beiden an das Bild.</summary>
    public bool PauseWhenObsRuns { get; set; } = true;

    /// <summary>Auch wenn der Desktop aufgenommen wird: ohne Spiel ruht die Aufnahme.</summary>
    public bool OnlyWithGame { get; set; }

    /// <summary>Beim Kodieren teure Extras weglassen (Vorausschau, zweiter Durchgang), das entlastet die Grafikkarte.</summary>
    public bool SaveGpu { get; set; } = true;

    /// <summary>Leinwand und Clip-Größe je Monitor (Kennung), damit beim Hin- und Herwechseln jeder seine behält. Nur für Clippy, die Aufnahme liest es nicht.</summary>
    public Dictionary<string, RecordingSize> MonitorSizes { get; set; } = [];

    /// <summary>Womit in OBS aufgenommen wurde, für die Kachel „Wie in OBS“. null = nie aus OBS übernommen.</summary>
    public RecordingFromObs? FromObs { get; set; }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipManager", FileName);

    /// <summary>null = gibt es noch nicht oder ist nicht lesbar.</summary>
    public static RecordingConfig? Load(string path)
    {
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Beim Start: Ist die Datei da, aber nicht zu verstehen, kommt sie beiseite. Sonst sähe es aus, als wäre die Aufnahme noch nie eingerichtet
    /// worden, und beim nächsten Einrichten wären Spuren und Filter endgültig weg.
    /// </summary>
    /// <returns>Wo die kaputte Datei jetzt liegt, null = alles in Ordnung (oder sie lässt sich gerade gar nicht lesen).</returns>
    public static string? PutAsideIfDamaged(string path, DateTime now)
    {
        try
        {
            if (!File.Exists(path) || IsReadable(File.ReadAllText(path)))
            {
                return null;
            }

            Log.Error("Die Einstellungen der Aufnahme sind kaputt");
            return DamagedFile.PutAside(path, now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Einstellungen der Aufnahme prüfen", ex);
            return null;
        }
    }

    private static bool IsReadable(string json)
    {
        try
        {
            return Parse(json) is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Ein <c>null</c> in der Datei zählt wie „nicht angegeben“, dann gilt der Standard.</summary>
    public static RecordingConfig? Parse(string json)
    {
        var root = JsonNode.Parse(json);
        RemoveNulls(root);
        var config = root.Deserialize<RecordingConfig>(Json);
        config?.Hotkeys.KeepApart();
        return config;
    }

    private static void RemoveNulls(JsonNode? node)
    {
        if (node is JsonObject all)
        {
            foreach (var name in all.Where(p => p.Value is null).Select(p => p.Key).ToList())
            {
                all.Remove(name);
            }

            // Die Werte für OBS selbst gehen Clippy nichts an
            foreach (var (name, value) in all)
            {
                if (!name.EndsWith("settings", StringComparison.OrdinalIgnoreCase))
                {
                    RemoveNulls(value);
                }
            }
        }
        else if (node is JsonArray list)
        {
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] is null)
                {
                    list.RemoveAt(i);
                }
            }

            foreach (var value in list)
            {
                RemoveNulls(value);
            }
        }
    }

    /// <summary>
    /// Anderen Monitor aufnehmen. Leinwand und Clip-Größe passen danach zu ihm: beim ersten Mal ausgerechnet, später wie zuletzt auf diesem Monitor.
    /// </summary>
    /// <param name="setting">Was als <see cref="RecordingVideo.MonitorId"/> gespeichert wird, leer = immer der Hauptmonitor.</param>
    /// <param name="from">Bisheriger Monitor, null = gerade nicht angeschlossen.</param>
    public void SwitchMonitor(string setting, MonitorSize? from, MonitorSize to)
    {
        var video = Video;
        var old = from?.Id ?? video.MonitorId;
        video.MonitorId = setting;
        if (old == to.Id)
        {
            return;
        }

        if (old.Length > 0)
        {
            MonitorSizes[old] = new RecordingSize(video.BaseWidth, video.BaseHeight, video.OutputWidth, video.OutputHeight);
        }

        if (MonitorSizes.TryGetValue(to.Id, out var known))
        {
            (video.BaseWidth, video.BaseHeight, video.OutputWidth, video.OutputHeight) = (known.BaseWidth, known.BaseHeight, known.OutputWidth, known.OutputHeight);
        }
        else if (from is null || (from.Width, from.Height) != (to.Width, to.Height))
        {
            var height = video.OutputHeight > 0 ? video.OutputHeight : video.BaseHeight;
            (video.BaseWidth, video.BaseHeight) = (0, 0);
            (video.OutputWidth, video.OutputHeight) = height > 0 && height < to.Height ? Obs.ObsSetupPlan.OutputSize(to.Width, to.Height, height) : (0, 0);
        }
    }

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    /// <summary>Über eine Zwischendatei, damit die Aufnahme nie eine halbe Datei liest.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + ".neu";
        File.WriteAllText(part, Serialize());
        File.Move(part, path, overwrite: true);
    }

    public RecordingConfig Copy() => Parse(Serialize())!;

    /// <summary>Was es in OBS nicht gibt, bleibt beim Übernehmen so, wie es der Nutzer hier eingestellt hatte.</summary>
    public RecordingConfig KeepFrom(RecordingConfig? before)
    {
        if (before is not null)
        {
            (NotGames, AlwaysGames) = (before.NotGames, before.AlwaysGames);
            (UnknownFullscreen, PauseWhenObsRuns, Clip.NameByGame) = (before.UnknownFullscreen, before.PauseWhenObsRuns, before.Clip.NameByGame);
            (OnlyWithGame, SaveGpu) = (before.OnlyWithGame, before.SaveGpu);
            Hotkeys.Pause = before.Hotkeys.Pause;
            Hotkeys.KeepApart();
        }

        return this;
    }

    /// <summary>Freie Kennung für eine neue Tonquelle.</summary>
    public string NewKey()
    {
        for (var i = Sources.Count + 1; ; i++)
        {
            if (Sources.All(s => s.Key != $"q{i}"))
            {
                return $"q{i}";
            }
        }
    }

    /// <summary>Name, den es noch nicht gibt. OBS findet Quellen über ihren Namen (Kompressor mit Sidechain).</summary>
    public string FreeName(string wanted)
    {
        var name = wanted;
        for (var i = 2; Sources.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
        {
            name = $"{wanted} {i}";
        }

        return name;
    }

    /// <summary>Spur löschen: Die dahinter rutschen auf, auch bei den Quellen.</summary>
    public void RemoveTrack(int index)
    {
        if (index < 0 || index >= Audio.Tracks.Count || Audio.Tracks.Count == 1)
        {
            return;
        }

        Audio.Tracks.RemoveAt(index);
        foreach (var source in Sources)
        {
            var below = source.Mixers & ((1 << index) - 1);
            source.Mixers = below | (source.Mixers >> (index + 1)) << index;
        }
    }
}

/// <summary>Ein angeschlossener Monitor mit seiner Größe in Pixeln.</summary>
public sealed record MonitorSize(string Id, int Width, int Height);

/// <summary>Leinwand und Clip-Größe, 0 wie in <see cref="RecordingVideo"/>.</summary>
public sealed record RecordingSize(int BaseWidth, int BaseHeight, int OutputWidth, int OutputHeight);

public static class RecordingPicture
{
    /// <summary>Nur das erkannte Spiel. Ohne Spiel ruht die Aufnahme.</summary>
    public const string Game = "game";

    /// <summary>Das Spiel, ohne Spiel der ganze Bildschirm.</summary>
    public const string GameOrMonitor = "gameOrMonitor";

    public const string Monitor = "monitor";
}

public sealed class RecordingVideo
{
    /// <summary>Siehe <see cref="RecordingPicture"/>.</summary>
    public string Source { get; set; } = RecordingPicture.Game;

    /// <summary>Kennung wie in OBS, leer = Hauptmonitor.</summary>
    public string MonitorId { get; set; } = "";

    /// <summary>Weitere Werte der Spiel- und Bildschirmaufnahme wie in OBS (Mauszeiger, Overlays, Verfahren …).</summary>
    public JsonObject GameSettings { get; set; } = [];
    public JsonObject MonitorSettings { get; set; } = [];

    /// <summary>Leinwand, 0 = so groß wie der Monitor.</summary>
    public int BaseWidth { get; set; }
    public int BaseHeight { get; set; }

    /// <summary>Größe des Clips, 0 = wie die Leinwand.</summary>
    public int OutputWidth { get; set; }
    public int OutputHeight { get; set; }
    public int FpsNum { get; set; } = 60;
    public int FpsDen { get; set; } = 1;
    public string Scale { get; set; } = "bicubic";
    public string Format { get; set; } = "NV12";
    public string Space { get; set; } = "709";
    public string Range { get; set; } = "Partial";

    /// <summary>Nur bei HDR: Helligkeit von normalem Weiß und vom hellsten Weiß, in nits.</summary>
    public int SdrWhite { get; set; } = 300;
    public int HdrPeak { get; set; } = 1000;

    [JsonIgnore]
    public double Fps => (double)FpsNum / Math.Max(1, FpsDen);
}

public sealed class RecordingEncoder
{
    /// <summary>Kennung wie in OBS, leer = von selbst der beste (NVIDIA, AMD, Intel, zuletzt der Prozessor).</summary>
    public string Id { get; set; } = "";
    public JsonObject Settings { get; set; } = [];
}

public sealed class RecordingAudio
{
    public int SampleRate { get; set; } = 48000;
    public string Speakers { get; set; } = "Stereo";

    /// <summary>Leer = AAC.</summary>
    public string Encoder { get; set; } = "";
    public List<RecordingTrack> Tracks { get; set; } = [];
}

public sealed class RecordingTrack
{
    public string Name { get; set; } = "";
    public int Bitrate { get; set; } = 160;
}

/// <summary>Tonquelle im Mixer.</summary>
public sealed class RecordingSource
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Art wie in OBS (<see cref="RecordingSourceKind"/>), leer = der Ton des Spiels.</summary>
    public string ObsId { get; set; } = "";
    public JsonObject Settings { get; set; } = [];

    /// <summary>Faktor, 1 = 0 dB.</summary>
    public double Volume { get; set; } = 1;
    public bool Muted { get; set; }

    /// <summary>Tonspuren als Bits, 1 = Spur 1.</summary>
    public int Mixers { get; set; } = 1;

    /// <summary>Verzögerung in Millisekunden.</summary>
    public int Sync { get; set; }

    /// <summary>0 = links, 0,5 = Mitte, 1 = rechts.</summary>
    public double Balance { get; set; } = 0.5;
    public bool Mono { get; set; }
    public List<RecordingFilter> Filters { get; set; } = [];

    public bool IsOn(int track) => (Mixers >> track & 1) != 0;

    public void SetTrack(int track, bool on) => Mixers = on ? Mixers | 1 << track : Mixers & ~(1 << track);

    [JsonIgnore]
    public double Decibel
    {
        get => Volume <= 0.00001 ? double.NegativeInfinity : 20 * Math.Log10(Volume);
        set => Volume = double.IsNegativeInfinity(value) || value <= -100 ? 0 : Math.Pow(10, value / 20);
    }

    /// <summary>Programm, dessen Ton aufgenommen wird („Discord.exe“), sonst leer.</summary>
    [JsonIgnore]
    public string Program => ObsId == RecordingSourceKind.Program ? ObsWindow.Parse(ObsValue.Text(Settings["window"])).Exe : "";
}

public static class RecordingSourceKind
{
    public const string Game = "";
    public const string Microphone = "wasapi_input_capture";
    public const string Speakers = "wasapi_output_capture";
    public const string Program = "wasapi_process_output_capture";
}

public sealed class RecordingFilter
{
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public JsonObject Settings { get; set; } = [];
}

public sealed class RecordingClip
{
    public int Seconds { get; set; } = 60;
    public string Folder { get; set; } = "";
    public string Extension { get; set; } = "mp4";

    /// <summary>Arbeitsspeicher für den Puffer, 0 = so viel wie nötig.</summary>
    public int MaxMegabytes { get; set; }
    public bool NameByGame { get; set; } = true;
}

public sealed class RecordingHotkeys
{
    public RecordingHotkey? Clip { get; set; }
    public RecordingHotkey? Pause { get; set; }

    /// <summary>Liegt beides auf derselben Taste, würde jeder Clip die Aufnahme auch anhalten. Der Clip geht vor, die Pause verliert ihre Taste.</summary>
    public void KeepApart()
    {
        if (Pause is not null && Pause.SameKeysAs(Clip))
        {
            Pause = null;
        }
    }
}

public sealed class RecordingHotkey
{
    /// <summary>Name in OBS, z. B. „OBS_KEY_F9“.</summary>
    public string Key { get; set; } = "";
    public bool Ctrl { get; set; }
    public bool Shift { get; set; }
    public bool Alt { get; set; }
    public bool Win { get; set; }

    /// <summary>So steht die Taste auf der Tastatur („Ü“), null = aus dem Namen.</summary>
    public string? Label { get; set; }

    /// <summary>Muss man dafür dasselbe drücken? Wie die Taste beschriftet ist, spielt keine Rolle.</summary>
    public bool SameKeysAs(RecordingHotkey? other) =>
        other is not null && Key.Length > 0 && Key == other.Key && Ctrl == other.Ctrl && Shift == other.Shift && Alt == other.Alt && Win == other.Win;

    [JsonIgnore]
    public string Text => (Win ? "Windows + " : "") + Obs.ObsHotkeys.Describe(Label ?? Obs.ObsHotkeys.LabelOf(Key), Ctrl, Shift, Alt);
}

public sealed class RecordingFromObs
{
    public string Profile { get; set; } = "";
    public string Scenes { get; set; } = "";
    public RecordingEncoder Encoder { get; set; } = new();
}

/// <summary>So schreibt OBS ein Fenster auf: „Titel:Klasse:Programm.exe“, mit #3A für Doppelpunkte darin.</summary>
public readonly record struct ObsWindow(string Title, string Class, string Exe)
{
    public static ObsWindow Parse(string? text)
    {
        var parts = (text ?? "").Split(':').Select(p => p.Replace("#3A", ":").Replace("#22", "#")).ToArray();
        return parts.Length >= 3 ? new ObsWindow(parts[0], parts[1], parts[2]) : new ObsWindow("", "", "");
    }

    public override string ToString() => string.Join(':', new[] { Title, Class, Exe }.Select(p => p.Replace("#", "#22").Replace(":", "#3A")));
}

/// <summary>
/// Werte aus den OBS-Einstellungen lesen, egal ob sie aus einer Datei kommen oder gerade erst gesetzt wurden (dann stehen Zahlen anders im Speicher).
/// </summary>
public static class ObsValue
{
    public static double? Number(JsonNode? node)
    {
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        return double.TryParse(value.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;
    }

    public static bool? Flag(JsonNode? node) => node?.GetValueKind() switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

    public static string? Text(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;
}
