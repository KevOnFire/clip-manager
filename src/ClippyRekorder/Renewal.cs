using System.Text;

namespace ClippyRekorder;

/// <summary>
/// Nur für die Kopie unter „Programme“, die mit Adminrechten läuft: Nach einem Update holt sie sich die neue Aufnahme selbst aus Clippys
/// Ordner, ohne dass Windows wieder nachfragt. Dort kann aber jedes normale Programm hineinschreiben. Deshalb zählt nur, was nachweislich
/// aus Clippys Build kommt (<see cref="Origin"/>), sonst bekäme ein fremdes Programm so Adminrechte. Der Ablauf:
/// 1. Dateien in einen Ordner unter „Programme“ kopieren, an den normale Programme nicht herankommen,
/// 2. erst dort prüfen, damit niemand sie zwischen Prüfen und Benutzen austauscht,
/// 3. tauschen. Klappt etwas nicht, bleibt die alte.
/// Ältere Versionen nimmt sie nicht: Sonst ließe sich eine alte mit einer Sicherheitslücke zurückholen.
/// </summary>
internal static class Renewal
{
    private const string NewFolder = "neu", OldFolder = "alt";

    /// <summary>Kopie erneuern, wenn nebenan eine andere liegt.</summary>
    /// <param name="folder">Eigener Ordner.</param>
    /// <param name="sourceFile">Darin steht, wo Clippys Aufnahme liegt. Schreibt das Tray-Programm, vertraut wird ihm nicht.</param>
    /// <returns>
    /// Nebenan lag eine andere, das Programm muss zugehen. Danach startet das Tray-Programm die neue Kopie. Hat es nicht geklappt, startet es
    /// Clippys normale Aufnahme, denn die alte passt vielleicht nicht mehr zum Rest.
    /// </returns>
    public static bool Run(string folder, string sourceFile, string authority = Origin.Authority)
    {
        try
        {
            RemoveOld(folder);
            if (!File.Exists(sourceFile))
            {
                return false;
            }

            var source = File.ReadAllText(sourceFile).Trim();
            if (!Path.IsPathFullyQualified(source) || source.StartsWith(@"\\", StringComparison.Ordinal) || source.StartsWith("//", StringComparison.Ordinal)
                || !File.Exists(Path.Combine(source, FileList.Name)) || Stamp(source) == Stamp(folder))
            {
                return false;
            }

            var problem = Renew(folder, source, authority);
            Log.Write(problem is null ? "Aufnahme mit Adminrechten auf den neuen Stand gebracht" : $"Neue Aufnahme nicht übernommen: {problem}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Write($"Neue Aufnahme nicht übernommen: {ex.Message}");
            return true;
        }
        finally
        {
            TryDelete(Path.Combine(folder, NewFolder));
        }
    }

    private static string? Renew(string folder, string source, string authority)
    {
        // Einmal lesen und nur noch damit arbeiten
        var bytes = File.ReadAllBytes(Path.Combine(source, FileList.Name));
        var proof = File.ReadAllText(Path.Combine(source, FileList.ProofName));
        if (Origin.Problem(bytes, proof, authority) is { } problem)
        {
            return problem;
        }

        if (FileList.Parse(Encoding.UTF8.GetString(bytes)) is not { } list)
        {
            return "Dateiliste ist kaputt";
        }

        if (FileList.Read(folder) is { } own && list.Build < own.Build)
        {
            return $"Sie ist älter (Build {list.Build}, hier ist {own.Build})";
        }

        var fresh = Path.Combine(folder, NewFolder);
        TryDelete(fresh);
        foreach (var (path, hash) in list.Hashes)
        {
            var copy = Path.Combine(fresh, path);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(Path.Combine(source, path), copy);
            if (FileList.HashOf(copy) != hash)
            {
                return $"{path} ist nicht die Datei aus dem Build";
            }
        }

        File.WriteAllBytes(Path.Combine(fresh, FileList.Name), bytes);
        File.WriteAllText(Path.Combine(fresh, FileList.ProofName), proof);
        Swap(folder, fresh, list);
        return null;
    }

    /// <summary>
    /// Benutzte Dateien lassen sich unter Windows nicht überschreiben, aber umbenennen, auch dieses Programm selbst. Der Stand geht zuerst
    /// weg und kommt zuletzt: Bricht es mittendrin ab, gilt die Kopie als unfertig.
    /// </summary>
    private static void Swap(string folder, string fresh, FileList list)
    {
        var old = Path.Combine(folder, OldFolder, Guid.NewGuid().ToString("N"));
        var undo = new Stack<(string From, string To)>();
        try
        {
            Move(Path.Combine(folder, FileList.StampName), Path.Combine(old, FileList.StampName));

            // Auch was es nicht mehr gibt: OBS lädt sonst weiter ein Modul von früher
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList())
            {
                var path = Path.GetRelativePath(folder, file).Replace('\\', '/');
                if (!path.StartsWith(NewFolder + "/", StringComparison.OrdinalIgnoreCase) && !path.StartsWith(OldFolder + "/", StringComparison.OrdinalIgnoreCase))
                {
                    Move(file, Path.Combine(old, path));
                }
            }

            foreach (var path in list.Hashes.Keys.Append(FileList.Name).Append(FileList.ProofName).OrderBy(p => p == FileList.StampName))
            {
                Move(Path.Combine(fresh, path), Path.Combine(folder, path));
            }
        }
        catch
        {
            while (undo.TryPop(out var step))
            {
                File.Move(step.To, step.From);
            }

            throw;
        }

        void Move(string from, string to)
        {
            if (!File.Exists(from))
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to);
            undo.Push((from, to));
        }
    }

    /// <summary>Beim nächsten Start benutzt die alten Dateien niemand mehr.</summary>
    private static void RemoveOld(string folder) => TryDelete(Path.Combine(folder, OldFolder));

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Beim nächsten Mal
        }
    }

    private static string Stamp(string folder)
    {
        var file = Path.Combine(folder, FileList.StampName);
        return File.Exists(file) ? File.ReadAllText(file).Trim() : "";
    }
}
