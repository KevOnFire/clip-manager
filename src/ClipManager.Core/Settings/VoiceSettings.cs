namespace ClipManager.Core.Settings;

/// <summary>Zuletzt gewählte Einstellungen für Sprachaufnahmen im Editor.</summary>
public sealed class VoiceSettings
{
    /// <summary>Gerät von Windows, „default“ = Standard-Mikrofon.</summary>
    public string Mic { get; set; } = "default";

    /// <summary>Vor der Aufnahme 3, 2, 1 zählen.</summary>
    public bool Countdown { get; set; } = true;

    /// <summary>Beim Sprechen den Ton vom Clip hören. Nur mit Kopfhörern, sonst ist er mit in der Aufnahme.</summary>
    public bool HearClip { get; set; }

    /// <summary>Clip-Ton leiser, solange die Aufnahme läuft (Vorgabe für neue Aufnahmen).</summary>
    public bool DuckClip { get; set; }
}
