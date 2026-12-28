namespace ClipManager.Core.Storage;

/// <summary>
/// Eine eigene Datei von Clippy ist nicht mehr lesbar. Sie bekommt einen anderen Namen und wird nie gelöscht, so kann Clippy neu anfangen,
/// und wer will, kann später noch etwas daraus retten.
/// </summary>
public static class DamagedFile
{
    /// <summary>„library.db“ wird zu „library (kaputt 2026-12-28 13.45.00).db“.</summary>
    /// <param name="sidecars">Endungen von Dateien, die nur zusammen mit dieser einen Sinn ergeben, z. B. „-journal“.</param>
    /// <returns>Der neue Pfad.</returns>
    public static string PutAside(string path, DateTime now, params string[] sidecars)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var stem = $"{Path.GetFileNameWithoutExtension(path)} ({Tr("kaputt", "damaged")} {now:yyyy-MM-dd HH.mm.ss}";
        string NameFor(int number) => Path.Combine(folder, stem + (number == 1 ? ")" : $", {number})") + Path.GetExtension(path));

        var number = 1;
        while (File.Exists(NameFor(number)))
        {
            number++;
        }

        var aside = NameFor(number);
        File.Move(path, aside);
        foreach (var sidecar in sidecars)
        {
            if (File.Exists(path + sidecar))
            {
                File.Move(path + sidecar, aside + sidecar);
            }
        }

        return aside;
    }
}
