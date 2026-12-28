namespace ClipManager.Core.Share;

/// <summary>Ein hochgeladener Clip (Einstellungen, „Deine Links“).</summary>
public sealed class SharedLink
{
    public string Url { get; set; } = string.Empty;

    /// <summary>Name des Clips, nur zur Anzeige (beim Anbieter steht er nicht).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Der Clip auf dem PC, damit seine Kachel das Link-Symbol zeigt. Leer bei Links von vor dem 28.12.2026.</summary>
    public string Path { get; set; } = string.Empty;

    public long Bytes { get; set; }

    /// <summary>Ab wann der Link nicht mehr geht (null = für immer).</summary>
    public DateTimeOffset? Expires { get; set; }

    public bool IsExpired(DateTimeOffset now) => Expires <= now;

    /// <summary>Der neueste Link eines Clips (die Liste fängt mit dem neuesten an). Ältere Einträge kennen nur den Namen.</summary>
    public static SharedLink? For(IEnumerable<SharedLink> links, string path) => links.FirstOrDefault(l => l.BelongsTo(path));

    /// <summary>Clip wurde umbenannt oder ersetzt: Seine Links ziehen mit um. True, wenn sich etwas geändert hat.</summary>
    public static bool MovePath(IEnumerable<SharedLink> links, string oldPath, string newPath)
    {
        var moved = links.Where(l => l.BelongsTo(oldPath)).ToList();
        moved.ForEach(l => l.Path = newPath);
        return moved.Count > 0;
    }

    private bool BelongsTo(string path) => string.IsNullOrEmpty(Path)
        ? string.Equals(Name, System.IO.Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)
        : string.Equals(Path, path, StringComparison.OrdinalIgnoreCase);

    /// <summary>Nimmt abgelaufene und kaputte Einträge aus der Liste. True, wenn sich etwas geändert hat.</summary>
    public static bool RemoveExpired(List<SharedLink> links, DateTimeOffset now) =>
        links.RemoveAll(l => l == null || l.IsExpired(now) || !ClipUploader.IsLink(l.Url)) > 0;
}
