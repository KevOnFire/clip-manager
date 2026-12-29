namespace ClippyRekorder;

/// <summary>
/// Merkt sich die Pause über Neustarts hinweg (PC, Clippy, Update): Solange pausiert ist, liegt diese kleine Datei da.
/// Eine eigene Datei, weil <c>aufnahme.json</c> nur Clippy schreibt.
/// </summary>
internal sealed class PauseNote(string path)
{
    public bool IsSet => File.Exists(path);

    /// <returns>false = ließ sich nicht merken, dann gilt es nur bis zum nächsten Start.</returns>
    public bool Set(bool paused)
    {
        try
        {
            if (paused)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "Die Aufnahme ist pausiert und bleibt es auch nach einem Neustart.\n");
            }
            else if (IsSet)
            {
                File.Delete(path);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
