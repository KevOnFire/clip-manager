using System.Globalization;
using ClipManager.Core.Obs;

namespace ClipManager.Core.Recording;

/// <summary>
/// Stand der eigenen Aufnahme aus <c>aufnahme-stand.txt</c>. Die ersten Zeilen sind dieselben wie beim OBS-Skript (<see cref="GameAudioStatus"/>).
/// </summary>
public sealed record RecordingStatus
{
    public const string FileName = "aufnahme-stand.txt";

    /// <summary>starting, idle, capturing, ending, paused, obs, failed oder closed.</summary>
    public string State { get; init; } = "closed";
    public string Game { get; init; } = "";

    /// <summary>Spiel da, aber OBS bekommt sein Bild nicht (Anti-Cheat, läuft als Administrator).</summary>
    public bool NoPicture { get; init; }
    public string Error { get; init; } = "";
    public string Encoder { get; init; } = "";

    /// <summary>Seit wann aufgenommen wird, null = gerade nicht.</summary>
    public DateTimeOffset? Since { get; init; }
    public int ClipSeconds { get; init; }
    public bool Saving { get; init; }
    public string LastClip { get; init; } = "";
    public string LastClipError { get; init; } = "";
    public DateTimeOffset? LastClipAt { get; init; }
    /// <summary>Läuft gerade mit Adminrechten.</summary>
    public bool IsAdmin { get; init; }
    public GameAudioStatus Audio { get; init; } = GameAudioStatus.Unknown;

    public bool IsRunning => State != "closed";

    public bool CanSave => State is "capturing" or "ending" && !Saving;

    /// <summary>So voll ist der Puffer, 0 bis 1.</summary>
    public double Fill(DateTimeOffset now) => Since is { } since && ClipSeconds > 0 ? Math.Clamp((now - since).TotalSeconds / ClipSeconds, 0, 1) : 0;

    /// <summary>Was gerade im Bild ist: das Spiel oder der Desktop.</summary>
    public string What => Game.Length > 0 ? Game : "Desktop";

    public string Headline => State switch
    {
        "starting" => Tr("Aufnahme startet …", "Recording is starting …"),
        "idle" when NoPicture => Tr($"Kein Bild von {Game}", $"No picture from {Game}"),
        "idle" when Game.Length > 0 => Tr($"{Game} startet gerade …", $"{Game} is starting …"),
        "idle" => Tr("Wartet auf ein Spiel", "Waiting for a game"),
        "capturing" => Tr($"Nimmt auf: {What}", $"Recording: {What}"),
        "ending" => Tr("Spiel ist zu", "Game is closed"),
        "paused" => Tr("Pausiert", "Paused"),
        "obs" => Tr("Pausiert, OBS läuft", "Paused, OBS is running"),
        "failed" => Tr("Aufnahme geht gerade nicht", "Can't record right now"),
        _ => Tr("Aufnahme ist aus", "Recording is off"),
    };

    public static RecordingStatus Parse(string? text, DateTimeOffset now)
    {
        var values = Toast.ToastSignal.ReadPairs(text);
        string Get(string key) => values.GetValueOrDefault(key) ?? "";
        long Number(string key) => long.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
        DateTimeOffset? Time(string key) => Number(key) is > 0 and < 100_000_000_000 and var t ? DateTimeOffset.FromUnixTimeSeconds(t) : null;

        // Abgestürzt oder hart beendet: Das Lebenszeichen ist zu alt
        if (Get("recorder").Length == 0 || now.ToUnixTimeSeconds() - Number("time") > GameAudioStatus.StaleSeconds)
        {
            return new RecordingStatus();
        }

        return new RecordingStatus
        {
            State = Get("recorder"), Game = Get("game"), NoPicture = Get("picture") == "0", Error = Get("error"), Encoder = Get("encoder"),
            Since = Time("since"), ClipSeconds = (int)Number("length"), Saving = Get("saving") == "1",
            LastClip = Get("clip"), LastClipError = Get("cliperror"), LastClipAt = Time("cliptime"),
            IsAdmin = Get("admin") == "1",
            Audio = GameAudioStatus.Parse(text, now),
        };
    }

    public static RecordingStatus Read(string path, DateTimeOffset now)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new RecordingStatus();
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return Parse(reader.ReadToEnd(), now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new RecordingStatus();
        }
    }
}
