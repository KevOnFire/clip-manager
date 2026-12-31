namespace ClipManager.Core.Recording;

/// <summary>Was auf dem Aufnahme-Knopf oben in der Bibliothek steht.</summary>
/// <param name="Title">Spiel, „Desktop“ oder was gerade los ist.</param>
/// <param name="Monitor">„Monitor 2“ hinter dem Desktop, sonst leer.</param>
/// <param name="Game">Name fürs Spiel-Icon, leer = keins.</param>
public sealed record RecordingLabel(string Title, string Monitor, string Game, bool IsRecording, bool IsProblem)
{
    /// <param name="monitor">Nummer des gewählten Monitors wie in Windows, null = nicht angeschlossen.</param>
    public static RecordingLabel Of(RecordingStatus status, string source, string? monitor)
    {
        if (status.State != "capturing")
        {
            return new RecordingLabel(status.Headline, "", "", false, status.State == "failed" || status.NoPicture);
        }

        // Bei „Ganzer Desktop“ ist immer der Monitor im Bild, auch wenn ein Spiel erkannt ist
        if (source != RecordingPicture.Monitor && status.Game.Length > 0)
        {
            return new RecordingLabel(status.Game, "", status.Game, true, false);
        }

        return monitor is null
            ? new RecordingLabel(Tr("Monitor nicht angeschlossen", "Monitor not connected"), "", "", false, true)
            : new RecordingLabel("Desktop", $"Monitor {monitor}", "", true, false);
    }
}
