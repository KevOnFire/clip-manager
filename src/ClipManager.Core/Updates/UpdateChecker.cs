using System.Net.Http.Headers;
using System.Text.Json;

namespace ClipManager.Core.Updates;

public sealed record ReleaseInfo(
    Version Version,
    string Tag,
    string DownloadUrl,
    string? Notes,
    long SizeBytes,
    bool IsBeta = false,
    DateTimeOffset? PublishedAt = null);

/// <summary>
/// Fragt bei GitHub nach dem neuesten Release. Jedes Release enthält die Datei
/// <see cref="AssetName"/> mit dem kompletten Programmordner.
/// </summary>
public sealed class UpdateChecker
{
    public const string Owner = "KevOnFire";
    public const string Repository = "clip-manager";
    public const string AssetName = "ClipManager-win-x64.zip";

    private readonly HttpClient _http;

    public UpdateChecker(HttpClient http)
    {
        _http = http;
    }

    public static string LatestReleaseUrl => $"https://api.github.com/repos/{Owner}/{Repository}/releases/latest";

    public static string ReleasesUrl => $"https://api.github.com/repos/{Owner}/{Repository}/releases?per_page=100";

    /// <summary>Seite des Projekts auf GitHub (für den Link in den Einstellungen).</summary>
    public static string RepositoryPage => $"https://github.com/{Owner}/{Repository}";

    /// <summary>
    /// Gibt das neueste Release zurück oder null, wenn es keins gibt oder GitHub nicht erreichbar ist.
    /// Mit <paramref name="includeBeta"/> zählen auch Beta-Versionen (Vorabversionen aus offenen PRs).
    /// </summary>
    public async Task<ReleaseInfo?> GetLatestAsync(bool includeBeta = false, CancellationToken cancellationToken = default)
    {
        if (includeBeta)
        {
            return Newest(await GetReleasesAsync(cancellationToken).ConfigureAwait(false), includeBeta: true);
        }

        var json = await GetJsonAsync(LatestReleaseUrl, cancellationToken).ConfigureAwait(false);
        return json == null ? null : ParseRelease(json);
    }

    /// <summary>Alle Releases (neueste zuerst, höchstens 100). Leer, wenn GitHub nicht erreichbar ist.</summary>
    public async Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(CancellationToken cancellationToken = default)
    {
        var json = await GetJsonAsync(ReleasesUrl, cancellationToken).ConfigureAwait(false);
        return json == null ? Array.Empty<ReleaseInfo>() : ParseReleases(json);
    }

    /// <summary>Höchste Version aus der Liste (Beta nur, wenn gewünscht).</summary>
    public static ReleaseInfo? Newest(IEnumerable<ReleaseInfo> releases, bool includeBeta) =>
        releases.Where(r => includeBeta || !r.IsBeta)
            .OrderByDescending(r => Normalize(r.Version))
            .ThenBy(r => r.IsBeta) // gleiche Nummer: fertige Version vor Beta
            .FirstOrDefault();

    private async Task<string?> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ClipManager", "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Liest die Antwort von /releases (Liste).</summary>
    public static IReadOnlyList<ReleaseInfo> ParseReleases(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<ReleaseInfo>();
            }

            return doc.RootElement.EnumerateArray()
                .Select(Parse)
                .OfType<ReleaseInfo>()
                .OrderByDescending(r => Normalize(r.Version))
                .ToList();
        }
        catch (JsonException)
        {
            return Array.Empty<ReleaseInfo>();
        }
    }

    public static ReleaseInfo? ParseRelease(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Parse(doc.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ReleaseInfo? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        {
            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            if (tag == null || ParseVersion(tag) is not { } version)
            {
                return null;
            }

            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.TryGetProperty("name", out var name) && name.GetString() == AssetName
                    && asset.TryGetProperty("browser_download_url", out var url) && url.GetString() is { } downloadUrl)
                {
                    var notes = root.TryGetProperty("body", out var b) ? b.GetString() : null;
                    var size = asset.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
                    var beta = root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True;
                    DateTimeOffset? published = root.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String
                        && DateTimeOffset.TryParse(p.GetString(), out var date) ? date : null;
                    return new ReleaseInfo(version, tag, downloadUrl, notes, size, beta, published);
                }
            }

            return null;
        }
    }

    /// <summary>Liest "v0.12.0" oder "0.12" als Version.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var cleaned = text.Trim().TrimStart('v', 'V');
        var plus = cleaned.IndexOfAny(new[] { '+', '-' });
        if (plus >= 0)
        {
            cleaned = cleaned[..plus];
        }

        return Version.TryParse(cleaned, out var v) ? Normalize(v) : null;
    }

    public static bool IsNewer(Version available, Version current) => Normalize(available) > Normalize(current);

    // Version(0,12) und Version(0,12,0) sollen gleich sein.
    public static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
}
