namespace ClipManager.Core.Obs;

/// <summary>
/// Die OBS-Skripte (clip-ton.lua, spiel-erfassung.lua, toene/) kommen mit Clippy im Ordner „obs“ neben der exe.
/// OBS bekommt aber einen festen Ort unter %AppData%\ClipManager\obs: Der bleibt gleich, auch wenn Clippy
/// woanders liegt, und wird bei jedem Start auf den Stand der mitgelieferten Dateien gebracht.
/// </summary>
public static class ObsScripts
{
    public const string ClipSoundFile = "0 Clippy.wav";

    public static string DefaultTarget =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipManager", "obs");

    /// <summary>Standard-Ton beim Clippen im Zielordner.</summary>
    public static string ClipSound(string target) => Path.Combine(target, "toene", ClipSoundFile);

    /// <summary>Kopiert neue oder geänderte Dateien. Gibt die Zahl der kopierten Dateien zurück.</summary>
    public static int Sync(string source, string target)
    {
        if (!Directory.Exists(source))
        {
            return 0;
        }

        var copied = 0;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(target, Path.GetRelativePath(source, file));
            var info = new FileInfo(file);
            var old = new FileInfo(dest);
            if (old.Exists && old.Length == info.Length && File.ReadAllBytes(dest).AsSpan().SequenceEqual(File.ReadAllBytes(file)))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, true);
            copied++;
        }

        return copied;
    }
}
