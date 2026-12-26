using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClipManager.Core.Library;

/// <summary>
/// Kleine Spiel-Icons (32×32, wie in Steams Bibliotheksliste) ohne API-Schlüssel: erst aus Steams Zwischenspeicher
/// auf dem PC (installierte Spiele), sonst über die offene Suche der Steam-Community. Genommen wird nur ein Spiel,
/// dessen Name genau passt (<see cref="ClipGames.Key"/>), damit kein falsches Icon erscheint.
/// </summary>
public static partial class SteamIcons
{
    private const int MaxBytes = 1024 * 1024;

    /// <summary>Kurznamen aus dem OBS-Skript, die bei Steam anders heißen.</summary>
    private static readonly Dictionary<string, string[]> OtherNames = new(StringComparer.Ordinal)
    {
        ["gtav"] = ["Grand Theft Auto V", "Grand Theft Auto V Legacy", "Grand Theft Auto V Enhanced"],
        ["gta5"] = ["Grand Theft Auto V", "Grand Theft Auto V Legacy", "Grand Theft Auto V Enhanced"],
        ["pubg"] = ["PUBG: BATTLEGROUNDS"],
        ["rainbowsixsiege"] = ["Tom Clancy's Rainbow Six Siege"],
        ["rainbowsixsiegex"] = ["Tom Clancy's Rainbow Six Siege"],
        ["csgo"] = ["Counter-Strike 2"],
        ["counterstrikeglobaloffensive"] = ["Counter-Strike 2"],
        ["cs2"] = ["Counter-Strike 2"],
    };

    /// <summary>Namen, unter denen das Spiel gesucht wird: der eigene zuerst.</summary>
    public static IReadOnlyList<string> NamesOf(string game) =>
        OtherNames.TryGetValue(ClipGames.Key(game), out var more) ? [game, .. more] : [game];

    // ---------- Steam auf dem PC ----------

    [GeneratedRegex("\"(path|appid|name)\"\\s+\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfValue();

    [GeneratedRegex("^[0-9a-f]{40}\\.jpg$", RegexOptions.IgnoreCase)]
    private static partial Regex HashName();

    [GeneratedRegex(@"\\(.)")]
    private static partial Regex Escaped();

    private static IEnumerable<(string Key, string Value)> Values(string vdf) =>
        VdfValue().Matches(vdf).Select(m => (m.Groups[1].Value.ToLowerInvariant(), Escaped().Replace(m.Groups[2].Value, "$1")));

    /// <summary>Installierte Steam-Spiele: Schlüssel des Namens → App-Nummer.</summary>
    public static IReadOnlyDictionary<string, string> InstalledApps(string steamFolder)
    {
        var libraries = new List<string> { steamFolder };
        var list = Path.Combine(steamFolder, "steamapps", "libraryfolders.vdf");
        if (TryRead(list) is { } text)
        {
            libraries.AddRange(Values(text).Where(v => v.Key == "path").Select(v => v.Value));
        }

        var apps = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var folder = Path.Combine(library, "steamapps");
            if (!Directory.Exists(folder))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(folder, "appmanifest_*.acf"))
            {
                if (TryRead(file) is not { } manifest)
                {
                    continue;
                }

                var values = Values(manifest).ToList();
                var id = values.FirstOrDefault(v => v.Key == "appid").Value;
                var name = values.FirstOrDefault(v => v.Key == "name").Value;
                if (!string.IsNullOrEmpty(id) && id.All(char.IsAsciiDigit) && name != null && ClipGames.Key(name) is { Length: > 0 } key)
                {
                    apps.TryAdd(key, id);
                }
            }
        }

        return apps;
    }

    /// <summary>
    /// Icon aus Steams Zwischenspeicher: früher <c>librarycache\730_icon.jpg</c>, inzwischen
    /// <c>librarycache\730\&lt;Prüfsumme&gt;.jpg</c>. Nur quadratische kleine Bilder zählen (daneben liegen Cover und Banner).
    /// </summary>
    public static byte[]? FromCache(string steamFolder, string appId)
    {
        var cache = Path.Combine(steamFolder, "appcache", "librarycache");
        var candidates = new List<string> { Path.Combine(cache, appId + "_icon.jpg"), Path.Combine(cache, appId, "icon.jpg") };
        var own = Path.Combine(cache, appId);
        if (Directory.Exists(own))
        {
            candidates.AddRange(Directory.EnumerateFiles(own, "*.jpg").Where(f => HashName().IsMatch(Path.GetFileName(f))));
        }

        foreach (var file in candidates.Where(File.Exists))
        {
            try
            {
                if (new FileInfo(file).Length <= MaxBytes && File.ReadAllBytes(file) is var bytes && IsIcon(bytes))
                {
                    return bytes;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Steam schreibt gerade daran: nächstes Bild oder die Suche im Netz.
            }
        }

        return null;
    }

    private static string? TryRead(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllText(file) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>JPEG, quadratisch und höchstens 256 Pixel breit.</summary>
    internal static bool IsIcon(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return false;
        }

        var i = 2;
        while (i + 9 <= jpeg.Length && jpeg[i] == 0xFF)
        {
            var marker = jpeg[i + 1];
            if (marker == 0xFF)
            {
                i++;
                continue;
            }

            // SOF0…SOF15 (ohne DHT, JPG, DAC): hier stehen Höhe und Breite.
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                var height = (jpeg[i + 5] << 8) | jpeg[i + 6];
                var width = (jpeg[i + 7] << 8) | jpeg[i + 8];
                return width == height && width is >= 16 and <= 256;
            }

            i += 2 + ((jpeg[i + 2] << 8) | jpeg[i + 3]);
        }

        return false;
    }

    // ---------- Suche bei Steam ----------

    /// <summary>Adresse des Icons aus der Antwort der Suche, nur bei genau gleichem Namen und nur von Steams Bild-Servern.</summary>
    public static Uri? PickIcon(string json, string game)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var key = ClipGames.Key(game);
        foreach (var app in doc.RootElement.EnumerateArray())
        {
            if (app.ValueKind == JsonValueKind.Object
                && app.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                && app.TryGetProperty("icon", out var icon) && icon.ValueKind == JsonValueKind.String
                && ClipGames.Key(name.GetString()!) == key
                && Uri.TryCreate(icon.GetString(), UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps
                && uri.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase))
            {
                return uri;
            }
        }

        return null;
    }

    /// <summary>
    /// Sucht das Icon bei Steam. null = Steam kennt kein Spiel mit diesem Namen; ohne Netz oder bei einer
    /// Fehlerantwort kommt eine Ausnahme (dann später nochmal versuchen, nicht als „gibt es nicht“ merken).
    /// </summary>
    public static async Task<byte[]?> SearchAsync(HttpClient http, string game, CancellationToken cancellationToken = default)
    {
        foreach (var name in NamesOf(game))
        {
            var json = await http.GetStringAsync("https://steamcommunity.com/actions/SearchApps/" + Uri.EscapeDataString(name), cancellationToken).ConfigureAwait(false);
            if (PickIcon(json, name) is not { } uri)
            {
                continue;
            }

            var bytes = await http.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
            if (IsIcon(bytes))
            {
                return bytes;
            }
        }

        return null;
    }
}
