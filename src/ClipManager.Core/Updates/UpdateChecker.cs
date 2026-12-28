using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ClipManager.Core.Updates;

public sealed record ReleaseInfo(
    Version Version,
    string Tag,
    string DownloadUrl,
    string? Notes,
    long SizeBytes,
    bool IsBeta = false,
    DateTimeOffset? PublishedAt = null,
    string? SetupUrl = null,
    string? Name = null);

/// <summary>
/// Fragt bei GitHub nach dem neuesten Release. Jedes Release enthält die Datei
/// <see cref="AssetName"/> mit dem kompletten Programmordner.
/// </summary>
public sealed class UpdateChecker
{
    public const string Owner = "KevOnFire";
    public const string Repository = "clip-manager";
    public const string AssetName = "ClipManager-win-x64.zip";

    /// <summary>Installer (Inno Setup). Installierte Versionen aktualisieren sich damit statt mit der ZIP.</summary>
    public const string SetupAssetName = "Clippy-Setup.exe";

    private readonly HttpClient _http;

    public UpdateChecker(HttpClient http)
    {
        _http = http;
    }

    public static string LatestReleaseUrl => $"https://api.github.com/repos/{Owner}/{Repository}/releases/latest";

    public static string ReleasesUrl => $"https://api.github.com/repos/{Owner}/{Repository}/releases?per_page=100";

    /// <summary>
    /// Release-Feed der normalen GitHub-Seite. Ausweg, wenn die API nicht antwortet: die API erlaubt ohne
    /// Anmeldung nur 60 Abfragen pro Stunde und Internet-Anschluss (bei geteilten Anschlüssen schnell weg).
    /// </summary>
    public static string FeedUrl => $"https://github.com/{Owner}/{Repository}/releases.atom";

    public static string DownloadUrlFor(string tag, string asset = AssetName) =>
        $"https://github.com/{Owner}/{Repository}/releases/download/{Uri.EscapeDataString(tag)}/{asset}";

    /// <summary>
    /// GitHub-Schlüssel (optional). Mit Schlüssel erlaubt die API 5000 statt 60 Abfragen pro Stunde,
    /// und die Release-Texte kommen vollständig (mit Kombi-Kennung).
    /// </summary>
    public string? Token { get; set; }

    /// <summary>Warum die letzte Abfrage nichts geliefert hat (für die Anzeige), sonst null.</summary>
    public string? LastError { get; private set; }

    /// <summary>Seite des Projekts auf GitHub (für den Link in den Einstellungen).</summary>
    public static string RepositoryPage => $"https://github.com/{Owner}/{Repository}";

    /// <summary>Lizenz von Clippy auf GitHub (für den Knopf in den Einstellungen).</summary>
    public static string LicensePage => $"{RepositoryPage}/blob/main/LICENSE";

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

        var json = await GetTextAsync(LatestReleaseUrl, cancellationToken).ConfigureAwait(false);
        if (json != null && ParseRelease(json) is { } release)
        {
            return release;
        }

        return Newest(await GetFeedAsync(cancellationToken).ConfigureAwait(false), includeBeta: false);
    }

    /// <summary>Alle Releases (neueste zuerst, höchstens 100). Leer, wenn GitHub nicht erreichbar ist.</summary>
    public async Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(CancellationToken cancellationToken = default)
    {
        var json = await GetTextAsync(ReleasesUrl, cancellationToken).ConfigureAwait(false);
        var releases = json == null ? Array.Empty<ReleaseInfo>() : ParseReleases(json);
        return releases.Count > 0 ? releases : await GetFeedAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ReleaseInfo>> GetFeedAsync(CancellationToken cancellationToken)
    {
        var apiError = LastError;
        var xml = await GetTextAsync(FeedUrl, cancellationToken).ConfigureAwait(false);
        var releases = xml == null ? Array.Empty<ReleaseInfo>() : ParseFeed(xml);
        if (releases.Count > 0)
        {
            LastError = null;
        }
        else
        {
            LastError = apiError ?? LastError ?? Tr("GitHub hat keine Versionen geliefert.", "GitHub returned no versions.");
        }

        return releases;
    }

    /// <summary>Höchste Version aus der Liste (Beta nur, wenn gewünscht).</summary>
    public static ReleaseInfo? Newest(IEnumerable<ReleaseInfo> releases, bool includeBeta) =>
        releases.Where(r => includeBeta || !r.IsBeta)
            .OrderByDescending(r => Normalize(r.Version))
            .ThenBy(r => r.IsBeta) // gleiche Nummer: fertige Version vor Beta
            .FirstOrDefault();

    /// <summary>
    /// Versionen zum Auswählen („Andere Version installieren“): neueste zuerst, Beta nur wenn gewünscht,
    /// pro Versionsnummer nur ein Eintrag.
    /// </summary>
    public static IReadOnlyList<ReleaseInfo> InstallChoices(IEnumerable<ReleaseInfo> releases, bool includeBeta) =>
        releases.Where(r => includeBeta || !r.IsBeta)
            .OrderByDescending(r => Normalize(r.Version))
            .ThenBy(r => r.IsBeta)
            .GroupBy(r => Normalize(r.Version))
            .Select(g => g.First())
            .ToList();

    private async Task<string?> GetTextAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ClipManager", "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/atom+xml"));
        if (!string.IsNullOrWhiteSpace(Token) && url.StartsWith("https://api.github.com/", StringComparison.Ordinal))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token.Trim());
        }

        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LastError = DescribeStatus(response.StatusCode);
                return null;
            }

            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            LastError = Tr("Keine Verbindung zu GitHub. Bist du online?", "Can't reach GitHub. Are you online?");
            return null;
        }
    }

    public static string DescribeStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests =>
            Tr("GitHub lässt gerade keine Abfragen zu (zu viele von deinem Internet-Anschluss). In einer Stunde klappt's wieder.",
                "GitHub isn't allowing any requests right now (too many from your internet connection). It'll work again in an hour."),
        _ => Tr($"GitHub antwortet nicht richtig (Fehler {(int)status}).", $"GitHub isn't responding properly (error {(int)status})."),
    };

    /// <summary>
    /// Liest den Release-Feed (releases.atom). Der hat keine Dateigröße und kein Beta-Kennzeichen:
    /// Beta erkennt man am Tag „…-beta“, die Download-Adresse folgt immer demselben Muster.
    /// </summary>
    public static IReadOnlyList<ReleaseInfo> ParseFeed(string xml)
    {
        try
        {
            XNamespace atom = "http://www.w3.org/2005/Atom";
            var doc = XDocument.Parse(xml);
            var list = new List<ReleaseInfo>();
            foreach (var entry in doc.Descendants(atom + "entry"))
            {
                var href = entry.Elements(atom + "link").Select(l => (string?)l.Attribute("href")).FirstOrDefault(h => h != null);
                var marker = href?.IndexOf("/releases/tag/", StringComparison.Ordinal) ?? -1;
                if (href == null || marker < 0)
                {
                    continue;
                }

                var tag = Uri.UnescapeDataString(href[(marker + "/releases/tag/".Length)..]);
                if (ParseVersion(tag) is not { } version)
                {
                    continue;
                }

                var beta = tag.EndsWith("-beta", StringComparison.OrdinalIgnoreCase);
                DateTimeOffset? updated = DateTimeOffset.TryParse((string?)entry.Element(atom + "updated"), out var d) ? d : null;
                var notes = HtmlToText((string?)entry.Element(atom + "content"));
                var title = ((string?)entry.Element(atom + "title"))?.Trim();
                list.Add(new ReleaseInfo(version, tag, DownloadUrlFor(tag), notes, 0, beta, updated, DownloadUrlFor(tag, SetupAssetName), title));
            }

            return list.OrderByDescending(r => Normalize(r.Version)).ThenBy(r => r.IsBeta).ToList();
        }
        catch (System.Xml.XmlException)
        {
            return Array.Empty<ReleaseInfo>();
        }
    }

    /// <summary>Macht aus dem HTML im Feed einfachen Text (Listenpunkte als „- “, eine Zeile pro Absatz).</summary>
    public static string? HtmlToText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var text = Regex.Replace(html, @"<li[^>]*>", "\n- ", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<h[1-6][^>]*>", "\n## ", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<(br|/p|/li|/h[1-6]|/ul|/ol|p)[^>]*>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<[^>]+>", "");
        text = WebUtility.HtmlDecode(text);
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
        return string.Join("\n", lines);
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

            string? downloadUrl = null, setupUrl = null;
            long size = 0;
            foreach (var asset in assets.EnumerateArray())
            {
                if (!asset.TryGetProperty("name", out var name)
                    || !asset.TryGetProperty("browser_download_url", out var url) || url.GetString() is not { } assetUrl)
                {
                    continue;
                }

                if (name.GetString() == AssetName)
                {
                    downloadUrl = assetUrl;
                    size = asset.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
                }
                else if (name.GetString() == SetupAssetName)
                {
                    setupUrl = assetUrl;
                }
            }

            if (downloadUrl != null)
            {
                var notes = root.TryGetProperty("body", out var b) ? b.GetString() : null;
                var beta = root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True;
                DateTimeOffset? published = root.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(p.GetString(), out var date) ? date : null;
                var name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                return new ReleaseInfo(version, tag, downloadUrl, notes, size, beta, published, setupUrl, name);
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
