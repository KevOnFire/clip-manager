namespace ClipManager.Core.Share;

/// <summary>Ein hochgeladener Clip (Einstellungen, „Deine Links“).</summary>
public sealed class SharedLink
{
    public string Url { get; set; } = string.Empty;

    /// <summary>Name des Clips, nur zur Anzeige (beim Anbieter steht er nicht).</summary>
    public string Name { get; set; } = string.Empty;

    public long Bytes { get; set; }

    /// <summary>Ab wann der Link nicht mehr geht (null = für immer).</summary>
    public DateTimeOffset? Expires { get; set; }

    public bool IsExpired(DateTimeOffset now) => Expires <= now;

    /// <summary>Nimmt abgelaufene und kaputte Einträge aus der Liste. True, wenn sich etwas geändert hat.</summary>
    public static bool RemoveExpired(List<SharedLink> links, DateTimeOffset now) =>
        links.RemoveAll(l => l == null || l.IsExpired(now) || !ClipUploader.IsLink(l.Url)) > 0;
}
