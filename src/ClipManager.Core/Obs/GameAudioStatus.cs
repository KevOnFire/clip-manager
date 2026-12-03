using System.Globalization;

namespace ClipManager.Core.Obs;

/// <summary>Was die OBS-Anzeige oben zeigt.</summary>
public enum GameAudioState
{
    /// <summary>Keine Statusdatei: OBS-Skript nicht eingerichtet → nichts anzeigen.</summary>
    Unknown,
    /// <summary>OBS ist zu (Skript hat "closed" geschrieben oder meldet sich nicht mehr).</summary>
    ObsClosed,
    /// <summary>Spielaufnahme hängt an keinem Programm (oder "Audio erfassen" ist aus).</summary>
    NotCapturing,
    /// <summary>Spielaufnahme nimmt Ton von <see cref="GameAudioStatus.Executable"/> auf.</summary>
    Capturing,
}

/// <summary>
/// Liest die kleine Datei, die das OBS-Skript <c>spiel-erfassung.lua</c> schreibt
/// (<c>%AppData%\ClipManager\obs-spiel.txt</c>). Format: Zeilen <c>schluessel=wert</c>:
/// <c>state</c> (capturing / idle / closed), <c>exe</c>, <c>title</c>, <c>time</c> (Unix-Sekunden, Herzschlag).
/// </summary>
public sealed record GameAudioStatus(GameAudioState State, string Executable = "", string Title = "")
{
    public const string FileName = "obs-spiel.txt";

    /// <summary>Ab so vielen Sekunden ohne Herzschlag gilt OBS als geschlossen (Skript schreibt alle 5 s).</summary>
    public const int StaleSeconds = 20;

    public static GameAudioStatus Unknown { get; } = new(GameAudioState.Unknown);

    public static GameAudioStatus Parse(string? text, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Unknown;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var eq = line.IndexOf('=');
            if (eq > 0)
            {
                values[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }

        if (!values.TryGetValue("state", out var state))
        {
            return Unknown;
        }

        if (state.Equals("closed", StringComparison.OrdinalIgnoreCase))
        {
            return new GameAudioStatus(GameAudioState.ObsClosed);
        }

        // OBS abgestürzt oder hart beendet: Herzschlag zu alt
        if (values.TryGetValue("time", out var t) &&
            long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unix) &&
            now.ToUnixTimeSeconds() - unix > StaleSeconds)
        {
            return new GameAudioStatus(GameAudioState.ObsClosed);
        }

        values.TryGetValue("exe", out var exe);
        values.TryGetValue("title", out var title);
        return state.Equals("capturing", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(exe)
            ? new GameAudioStatus(GameAudioState.Capturing, exe, title ?? "")
            : new GameAudioStatus(GameAudioState.NotCapturing);
    }

    /// <summary>Datei lesen (fehlt sie → <see cref="Unknown"/>). Wirft nie.</summary>
    public static GameAudioStatus Read(string path, DateTimeOffset now)
    {
        try
        {
            if (!File.Exists(path))
            {
                return Unknown;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return Parse(reader.ReadToEnd(), now);
        }
        catch (IOException)
        {
            return Unknown;
        }
        catch (UnauthorizedAccessException)
        {
            return Unknown;
        }
    }

    /// <summary>Anzeigename: "ClipManager.exe" → "ClipManager".</summary>
    public string DisplayName => Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        ? Executable[..^4]
        : Executable;

    /// <summary>OBS hat sich Clippy selbst geschnappt statt des Spiels (Anzeige rot).</summary>
    public bool IsClippy => State == GameAudioState.Capturing &&
        Executable.Equals("ClipManager.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>Text für die Kopfleiste.</summary>
    public string Text => State switch
    {
        GameAudioState.Capturing when IsClippy => "Game-Audio: Clippy (nicht das Spiel!)",
        GameAudioState.Capturing => $"Game-Audio: {DisplayName}",
        GameAudioState.NotCapturing => "Nimmt kein Game-Audio auf",
        GameAudioState.ObsClosed => "OBS ist zu",
        _ => "",
    };

    /// <summary>Tooltip mit Fenstertitel.</summary>
    public string Tooltip => State switch
    {
        GameAudioState.Capturing => $"OBS nimmt gerade Bild und Ton von {Executable} auf" +
            (string.IsNullOrEmpty(Title) ? "" : $"\nFenster: {Title}"),
        GameAudioState.NotCapturing => "Die Spielaufnahme in OBS hängt gerade an keinem Programm, Spur 2 (Spiel) bleibt still.",
        GameAudioState.ObsClosed => "OBS läuft gerade nicht (oder das Skript spiel-erfassung.lua ist nicht geladen).",
        _ => "",
    };
}
