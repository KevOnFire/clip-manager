namespace ClipManager.Core.Library;

/// <summary>Ein Videoclip auf der Platte.</summary>
public sealed record ClipFile(string Path, string RootFolder, long SizeBytes, DateTime ModifiedUtc)
{
    /// <summary>Größe und Datum frisch von der Platte, falls die Datei inzwischen eine andere ist. Fehlt sie, bleibt alles, wie es war.</summary>
    public static ClipFile Reread(ClipFile clip)
    {
        try
        {
            var file = new FileInfo(clip.Path);
            return file.Exists ? clip with { SizeBytes = file.Length, ModifiedUtc = file.LastWriteTimeUtc } : clip;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return clip;
        }
    }

    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);

    /// <summary>Aufnahmezeit (Ortszeit): aus dem Dateinamen, sonst Änderungszeit. Für Anzeige und Sortierung.</summary>
    public DateTime RecordedLocal => ClipDates.RecordedLocal(this);
}
