using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClippyRekorder;

/// <summary>Was im Bild ist.</summary>
internal enum Picture
{
    /// <summary>Nur das erkannte Spiel. Ohne Spiel ruht die Aufnahme und kostet fast nichts.</summary>
    Game,

    /// <summary>Das Spiel, ohne Spiel der ganze Bildschirm.</summary>
    GameOrMonitor,

    Monitor,
}

/// <summary>Ein Filter auf einer Tonquelle, <paramref name="Settings"/> genau wie in OBS.</summary>
internal sealed record Filter(string Name, string Id, bool Enabled, JsonObject Settings);

/// <summary>Eine Tonquelle im Mixer. Die Einstellungen heißen und zählen genau wie in OBS, so passt alles 1:1.</summary>
/// <param name="Key">Eindeutig in Clippy, bleibt beim Umbenennen gleich.</param>
/// <param name="ObsId">Art der Quelle in OBS, z. B. <c>wasapi_input_capture</c>. Leer = der Ton des Spiels.</param>
/// <param name="Volume">Faktor, 1 = 0 dB.</param>
/// <param name="Mixers">Tonspuren als Bits, 1 = Spur 1.</param>
internal sealed record AudioSource(string Key, string Name, string ObsId, JsonObject Settings, float Volume, bool Muted, uint Mixers,
    int SyncMs, float Balance, bool Mono, IReadOnlyList<Filter> Filters)
{
    public bool IsGame => ObsId.Length == 0;
}

internal sealed record Track(string Name, int Bitrate);

internal sealed record Hotkey(string Key, bool Ctrl, bool Shift, bool Alt, bool Win);

/// <summary>
/// Einstellungen der Aufnahme aus <see cref="Files.Settings"/>. Geschrieben werden sie nur von Clippy. Fehlt etwas oder ist es kaputt,
/// gilt der Standard: Ein Tippfehler in der Datei soll nie die ganze Aufnahme verhindern.
/// </summary>
internal sealed class Settings
{
    private readonly JsonObject _root;

    private Settings(JsonObject root)
    {
        _root = root;
        var video = Part(root, "video");
        Picture = Text(video, "source", "game") switch
        {
            "monitor" => Picture.Monitor,
            "gameOrMonitor" => Picture.GameOrMonitor,
            _ => Picture.Game,
        };
        Monitor = Text(video, "monitorId", "");
        GameSettings = Part(video, "gameSettings");
        MonitorSettings = Part(video, "monitorSettings");
        BaseWidth = Number(video, "baseWidth", 0, 0, 16384);
        BaseHeight = Number(video, "baseHeight", 0, 0, 16384);
        OutputWidth = Number(video, "outputWidth", 0, 0, 16384);
        OutputHeight = Number(video, "outputHeight", 0, 0, 16384);
        FpsNum = Number(video, "fpsNum", 60, 1, 1_000_000);
        FpsDen = Number(video, "fpsDen", 1, 1, 1_000_000);
        if ((double)FpsNum / FpsDen is < 1 or > 1000)
        {
            (FpsNum, FpsDen) = (60, 1);
        }

        Scale = Text(video, "scale", "bicubic");
        Format = Text(video, "format", "NV12");
        ColorSpace = Text(video, "space", "709");
        Range = Text(video, "range", "Partial");
        SdrWhite = Number(video, "sdrWhite", 300, 80, 480);
        HdrPeak = Number(video, "hdrPeak", 1000, 400, 10000);

        var encoder = Part(root, "encoder");
        Encoder = Text(encoder, "id", "");
        EncoderSettings = Part(encoder, "settings");

        var audio = Part(root, "audio");
        SampleRate = Number(audio, "sampleRate", 48000, 8000, 192000);
        Speakers = Text(audio, "speakers", "Stereo");
        AudioEncoder = Text(audio, "encoder", "");
        Tracks = Items(audio, "tracks").Take(Native.Obs.Tracks)
            .Select((t, i) => new Track(Text(t, "name", Tr($"Spur {i + 1}", $"Track {i + 1}")), Number(t, "bitrate", 160, 32, 512))).ToList();
        if (Tracks.Count == 0)
        {
            Tracks = [new Track(Tr("Alles", "Everything"), 160)];
        }

        Sources = Items(root, "sources").Select(ReadSource).Where(s => s.Key.Length > 0).DistinctBy(s => s.Key).Take(60).ToList();

        var clip = Part(root, "clip");
        ClipSeconds = Number(clip, "seconds", 60, 5, 3600);
        ClipFolder = Text(clip, "folder", "");
        Extension = Text(clip, "extension", "mp4") is var e && e is "mp4" or "mkv" or "mov" ? e : "mp4";
        MaxMegabytes = Number(clip, "maxMegabytes", 0, 0, 65536);
        NameByGame = Flag(clip, "nameByGame", true);

        var keys = Part(root, "hotkeys");
        ClipKey = ReadKey(keys, "clip");
        PauseKey = ReadKey(keys, "pause") is { } pause && pause != ClipKey ? pause : null; // Dieselbe Taste würde bei jedem Clip auch anhalten
        NotGames = Texts(root, "notGames");
        AlwaysGames = Texts(root, "alwaysGames");
        PauseWhenObsRuns = Flag(root, "pauseWhenObsRuns", true);
        UnknownFullscreen = Flag(root, "unknownFullscreen", true);
        OnlyWithGame = Flag(root, "onlyWithGame", false);
        SaveGpu = Flag(root, "saveGpu", true);
    }

    public Picture Picture { get; }

    /// <summary>Kennung des Monitors wie in OBS, leer = Hauptmonitor.</summary>
    public string Monitor { get; }
    public JsonObject GameSettings { get; }
    public JsonObject MonitorSettings { get; }

    /// <summary>0 = so groß wie der Monitor.</summary>
    public int BaseWidth { get; }
    public int BaseHeight { get; }

    /// <summary>0 = wie die Arbeitsfläche.</summary>
    public int OutputWidth { get; }
    public int OutputHeight { get; }
    public int FpsNum { get; }
    public int FpsDen { get; }
    public string Scale { get; }
    public string Format { get; }
    public string ColorSpace { get; }
    public string Range { get; }

    /// <summary>Helligkeit von normalem Weiß und das hellste Weiß bei HDR, in nits.</summary>
    public int SdrWhite { get; }
    public int HdrPeak { get; }
    public string Encoder { get; }
    public JsonObject EncoderSettings { get; }
    public int SampleRate { get; }
    public string Speakers { get; }
    public string AudioEncoder { get; }
    public IReadOnlyList<Track> Tracks { get; }
    public IReadOnlyList<AudioSource> Sources { get; }
    public int ClipSeconds { get; }
    public string ClipFolder { get; }
    public string Extension { get; }

    /// <summary>Speicher für den Puffer, 0 = so viel wie nötig.</summary>
    public int MaxMegabytes { get; }
    public bool NameByGame { get; }
    public Hotkey? ClipKey { get; }
    public Hotkey? PauseKey { get; }

    /// <summary>exe-Namen, die der Nutzer als „kein Spiel“ eingetragen hat.</summary>
    public IReadOnlyCollection<string> NotGames { get; }

    /// <summary>exe-Namen, die immer als Spiel gelten, auch im normalen Fenster.</summary>
    public IReadOnlyCollection<string> AlwaysGames { get; }

    /// <summary>Zwei Aufnahmen gleichzeitig vertragen sich nicht, pro Spiel kommt nur eine an das Bild.</summary>
    public bool PauseWhenObsRuns { get; }

    /// <summary>Auch Programme als Spiel nehmen, die nur dadurch auffallen, dass sie den ganzen Bildschirm füllen.</summary>
    public bool UnknownFullscreen { get; }

    /// <summary>Auch wenn der Desktop aufgenommen wird: ohne Spiel ruhen, das spart fast alles.</summary>
    public bool OnlyWithGame { get; }

    /// <summary>Beim Kodieren die teuren Extras weglassen, siehe <see cref="EncoderChoice"/>.</summary>
    public bool SaveGpu { get; }

    /// <summary>null = Datei fehlt oder ist gerade nicht lesbar.</summary>
    public static Settings? Load()
    {
        try
        {
            return Parse(File.ReadAllText(Files.Settings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Write($"Einstellungen nicht gelesen: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Für den Test-Clip im Einrichtungs-Assistenten: ohne Spiel den Desktop. Gilt nur im Speicher und steht nie in der Datei, sonst bliebe
    /// der Desktop nach einem Absturz für immer an.
    /// </summary>
    public Settings ForTest()
    {
        var root = (JsonObject)_root.DeepClone();
        root["onlyWithGame"] = false;
        if (Picture == Picture.Game)
        {
            if (root["video"] is not JsonObject)
            {
                root["video"] = new JsonObject();
            }

            root["video"]!["source"] = "gameOrMonitor";
        }

        return new Settings(root);
    }

    public static Settings? Parse(string json) => JsonNode.Parse(json) is JsonObject root ? new Settings(root) : null;

    /// <summary>Ton-Grundwerte kann OBS nicht im Lauf wechseln, dafür startet das Programm neu.</summary>
    public bool NeedsRestart(Settings old) => SampleRate != old.SampleRate || Speakers != old.Speakers;

    /// <summary>
    /// Betrifft den Puffer selbst, er muss dafür neu anfangen. Alles andere geht während der Aufnahme. Ein neuer Spurname gilt erst ab dem
    /// nächsten Puffer, dafür soll niemand seine letzten Sekunden verlieren.
    /// </summary>
    public bool NeedsNewBuffer(Settings old) => !Same(old, "video") || !Same(old, "encoder")
        || AudioEncoder != old.AudioEncoder || !Tracks.Select(t => t.Bitrate).SequenceEqual(old.Tracks.Select(t => t.Bitrate))
        || ClipSeconds != old.ClipSeconds || MaxMegabytes != old.MaxMegabytes || Extension != old.Extension
        || SaveGpu != old.SaveGpu;

    private bool Same(Settings old, string part) => JsonNode.DeepEquals(_root[part], old._root[part]);

    private static AudioSource ReadSource(JsonObject source) => new(
        Text(source, "key", ""), Text(source, "name", Tr("Ton", "Audio")), Text(source, "obsId", ""), Part(source, "settings"),
        (float)Math.Clamp(Real(source, "volume", 1), 0, 20), Flag(source, "muted", false), (uint)Number(source, "mixers", 1, 0, 63),
        Number(source, "sync", 0, -20000, 20000), (float)Math.Clamp(Real(source, "balance", 0.5), 0, 1), Flag(source, "mono", false),
        Items(source, "filters").Select(f => new Filter(Text(f, "name", "Filter"), Text(f, "id", ""), Flag(f, "enabled", true), Part(f, "settings")))
            .Where(f => f.Id.Length > 0).ToList());

    private static Hotkey? ReadKey(JsonObject keys, string name) => Part(keys, name) is var k && Text(k, "key", "") is { Length: > 0 } key
        ? new Hotkey(key, Flag(k, "ctrl", false), Flag(k, "shift", false), Flag(k, "alt", false), Flag(k, "win", false)) : null;

    private static JsonObject Part(JsonObject parent, string name) => parent[name] as JsonObject ?? [];

    private static IEnumerable<JsonObject> Items(JsonObject parent, string name) => (parent[name] as JsonArray)?.OfType<JsonObject>() ?? [];

    private static List<string> Texts(JsonObject parent, string name) =>
        (parent[name] as JsonArray)?.OfType<JsonValue>().Select(v => v.TryGetValue(out string? s) ? s : "").Where(s => s.Length > 0).ToList() ?? [];

    private static string Text(JsonObject parent, string name, string otherwise) =>
        parent[name] is JsonValue v && v.TryGetValue(out string? s) ? s : otherwise;

    private static bool Flag(JsonObject parent, string name, bool otherwise) =>
        parent[name] is JsonValue v && v.TryGetValue(out bool b) ? b : otherwise;

    private static double Real(JsonObject parent, string name, double otherwise) =>
        parent[name] is JsonValue v && v.TryGetValue(out double d) && double.IsFinite(d) ? d : otherwise;

    private static int Number(JsonObject parent, string name, int otherwise, int min, int max) =>
        (int)Math.Clamp(Real(parent, name, otherwise), min, max);
}
