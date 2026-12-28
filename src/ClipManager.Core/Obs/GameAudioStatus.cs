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

/// <summary>Kommt vom Mikro Ton in OBS an?</summary>
public enum MicState
{
    /// <summary>Das geladene Skript kann das (noch) nicht sagen.</summary>
    Unknown,
    /// <summary>OBS nimmt gerade nicht auf und der Replaypuffer ist aus, dann lässt es sich nicht sagen.</summary>
    Idle,
    /// <summary>In OBS ist gar kein Mikro eingerichtet.</summary>
    None,
    /// <summary>Es kommt Ton an.</summary>
    Ok,
    /// <summary>Seit mindestens 10 Sekunden kommt nichts an.</summary>
    Silent,
}

/// <summary>
/// Liest die kleine Datei, die das OBS-Skript <c>spiel-erfassung.lua</c> schreibt
/// (<c>%AppData%\ClipManager\obs-spiel.txt</c>). Format: Zeilen <c>schluessel=wert</c>:
/// <c>state</c> (capturing / idle / closed), <c>exe</c>, <c>title</c>, <c>time</c> (Unix-Sekunden, Herzschlag), <c>signal</c> (1 = kann die Clip-Einblendung auslösen),
/// <c>start</c> (1 = kann „Recording: Spiel“ auslösen), <c>mic</c> (idle / ok / silent / none / unknown).
/// </summary>
public sealed record GameAudioStatus(GameAudioState State, string Executable = "", string Title = "")
{
    public const string FileName = "obs-spiel.txt";

    /// <summary>Ab so vielen Sekunden ohne Herzschlag gilt OBS als geschlossen (Skript schreibt alle 5 s).</summary>
    public const int StaleSeconds = 20;

    /// <summary>
    /// Das laufende Skript kann dem Mini-Programm „Clip gespeichert“ melden (Zeile <c>signal=1</c>). Ältere Fassungen,
    /// die OBS noch geladen hat, können das nicht: OBS einmal neu starten.
    /// </summary>
    public bool CanSignal { get; init; }

    /// <summary>Kann auch „Recording: Spiel“ melden (Zeile <c>start=1</c>).</summary>
    public bool CanSignalStart { get; init; }

    public MicState Mic { get; init; }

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
        var signal = values.TryGetValue("signal", out var s) && s == "1";
        var start = values.GetValueOrDefault("start") == "1";
        var mic = values.GetValueOrDefault("mic") switch
        {
            "idle" => MicState.Idle,
            "ok" => MicState.Ok,
            "silent" => MicState.Silent,
            "none" => MicState.None,
            _ => MicState.Unknown,
        };
        return state.Equals("capturing", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(exe)
            ? new GameAudioStatus(GameAudioState.Capturing, exe, title ?? "") { CanSignal = signal, CanSignalStart = start, Mic = mic }
            : new GameAudioStatus(GameAudioState.NotCapturing) { CanSignal = signal, CanSignalStart = start, Mic = mic };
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
        GameAudioState.Capturing when IsClippy => Tr("Game-Audio: Clippy (nicht das Spiel!)", "Game audio: Clippy (not the game!)"),
        GameAudioState.Capturing => $"Game-Audio: {DisplayName}",
        GameAudioState.NotCapturing => Tr("Nimmt kein Game-Audio auf", "Not capturing any game audio"),
        GameAudioState.ObsClosed => Tr("OBS ist zu", "OBS is closed"),
        _ => "",
    };

    /// <summary>Tooltip mit Fenstertitel.</summary>
    public string Tooltip => State switch
    {
        GameAudioState.Capturing => Tr($"OBS nimmt gerade Bild und Ton von {Executable} auf", $"OBS is capturing video and audio from {Executable}") +
            (string.IsNullOrEmpty(Title) ? "" : "\n" + Tr($"Fenster: {Title}", $"Window: {Title}")),
        GameAudioState.NotCapturing => Tr("Die Spielaufnahme in OBS hängt gerade an keinem Programm, Spur 2 (Spiel) bleibt still.",
            "The game capture in OBS isn't attached to any program right now, track 2 (game) stays silent."),
        GameAudioState.ObsClosed => Tr("OBS läuft gerade nicht (oder das Skript spiel-erfassung.lua ist nicht geladen).",
            "OBS isn't running (or the script spiel-erfassung.lua isn't loaded)."),
        _ => "",
    };
}
