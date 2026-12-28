using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClipManager.Core.Updates;

/// <summary>Ein offener PR auf GitHub (= eine Beta, die man anhaken kann).</summary>
public sealed record PullRequestInfo(int Number, string Title, string HeadSha);

/// <summary>Was in einer Kombi-Beta steckt: gewünschte PRs und der Stand (Commit) jedes zusammengeführten PRs.</summary>
public sealed record KombiInfo(IReadOnlyList<int> Requested, IReadOnlyDictionary<int, string> Shas)
{
    /// <summary>Gewünscht, aber nicht drin (Konflikt).</summary>
    public IEnumerable<int> Missing => Requested.Where(n => !Shas.ContainsKey(n));
}

/// <summary>Was der Update-Knopf mit der aktuellen Beta-Auswahl tun soll.</summary>
public enum BetaPlanKind
{
    /// <summary>Diese Version installieren (oder sie ist schon drauf).</summary>
    Release,

    /// <summary>Für die Auswahl gibt es noch keine (aktuelle) Kombi: GitHub muss sie bauen.</summary>
    NeedsBuild,

    /// <summary>Die einzelne Beta ist noch nicht fertig gebaut.</summary>
    Waiting,
}

public sealed record BetaPlan(BetaPlanKind Kind, ReleaseInfo? Release, IReadOnlyList<PullRequestInfo> Prs)
{
    /// <summary>Kennung der gewünschten Kombi (PRs + Stand), damit sie nur einmal bestellt wird.</summary>
    public string Signature => BetaChoice.Signature(Prs);
}

/// <summary>
/// Beta-Auswahl per Häkchen: aus den Releases und den offenen PRs ausrechnen, welche Version zur Auswahl passt.
/// Eine angehakte Beta = deren Beta-Release. Mehrere = Kombi-Beta (baut der Workflow-Job „kombi“, Release-Name
/// „… (Kombi: PR #a + #b)“, im Text <c>&lt;!-- kombi: a b | a=sha b=sha --&gt;</c>).
/// </summary>
public static class BetaChoice
{
    private static readonly Regex SinglePr = new(@"\(PR #(\d+)\)\s*$", RegexOptions.Compiled);
    private static readonly Regex KombiMarker = new(@"<!--\s*kombi:([^|>]*)\|([^>]*?)-->", RegexOptions.Compiled);

    /// <summary>PR-Nummer einer normalen Beta („Clippy 0.150.0 Beta (PR #63)“), sonst null.</summary>
    public static int? PrNumberOf(ReleaseInfo release) =>
        release.IsBeta && release.Name != null && SinglePr.Match(release.Name) is { Success: true } m
            ? int.Parse(m.Groups[1].Value)
            : null;

    /// <summary>
    /// PR-Nummern zum Anzeigen, z. B. „#63“ oder „#63 + #64“ (aus dem Release-Namen „… (PR #63)“ bzw.
    /// „… (Kombi: PR #63 + #64)“ oder aus der Kennung im Programm „63-64“). Null, wenn keine drin sind.
    /// </summary>
    public static string? PrLabel(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var open = text.LastIndexOf('(');
        var part = open >= 0 && text.IndexOf("PR", open, StringComparison.Ordinal) > 0 ? text[open..] : text;
        var numbers = Regex.Matches(part, @"\d+").Select(m => int.Parse(m.Value)).Where(n => n > 0).Distinct().OrderBy(n => n).ToList();
        if (open >= 0 ? !part.Contains("PR", StringComparison.Ordinal) : !Regex.IsMatch(text.Trim(), @"^[\d\- +#,]+$"))
        {
            return null;
        }

        return numbers.Count == 0 ? null : string.Join(" + ", numbers.Select(n => $"#{n}"));
    }

    /// <summary>Version zum Anzeigen: „0.170.0“, „0.170.0 Beta #63“, „0.171.1 Beta #63 + #64“.</summary>
    public static string Display(ReleaseInfo release) =>
        release.Version.ToString(3) + (release.IsBeta ? " Beta" + (PrLabel(release.Name) is { } prs ? " " + prs : "") : "");

    public static bool IsKombi(ReleaseInfo release) =>
        release.IsBeta && release.Name?.Contains("(Kombi", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Liest die Kennung aus dem Text einer Kombi-Beta, null wenn keine drin ist.</summary>
    public static KombiInfo? ParseKombi(string? notes)
    {
        if (notes == null || KombiMarker.Match(notes) is not { Success: true } m)
        {
            return null;
        }

        var requested = m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => int.TryParse(t, out var n) ? n : -1).Where(n => n > 0).Distinct().OrderBy(n => n).ToList();
        var shas = new Dictionary<int, string>();
        foreach (var pair in m.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=');
            if (parts.Length == 2 && int.TryParse(parts[0], out var n))
            {
                shas[n] = parts[1].Trim();
            }
        }

        return new KombiInfo(requested, shas);
    }

    /// <summary>
    /// Soll der Update-Knopf diese Version anbieten? Eine gewählte Beta/Kombi auch mit kleinerer Nummer
    /// (sie wurde ja bewusst angehakt), eine normale Version nur, wenn sie wirklich neuer ist: Direkt nach dem
    /// Merge eines PRs ist die letzte normale Version noch die alte, bis der main-Build fertig ist.
    /// </summary>
    public static bool ShouldOffer(ReleaseInfo release, Version current, bool currentIsBeta)
    {
        var same = UpdateChecker.Normalize(release.Version) == UpdateChecker.Normalize(current) && release.IsBeta == currentIsBeta;
        return !same && (release.IsBeta || UpdateChecker.IsNewer(release.Version, current));
    }

    public static string Signature(IEnumerable<PullRequestInfo> prs) =>
        string.Join(",", prs.OrderBy(p => p.Number).Select(p => $"{p.Number}={p.HeadSha}"));

    /// <summary>
    /// Welche Version passt zur Auswahl? <paramref name="selection"/> null = nie ausgewählt (wie früher: neueste Beta).
    /// Angehakte PRs, die nicht mehr offen sind (gemergt/geschlossen), zählen nicht mehr: gemergte stecken in der normalen Version.
    /// </summary>
    public static BetaPlan Plan(IReadOnlyList<ReleaseInfo> releases, IReadOnlyCollection<int>? selection, IReadOnlyList<PullRequestInfo> openPrs)
    {
        var none = Array.Empty<PullRequestInfo>();
        if (selection == null)
        {
            return new BetaPlan(BetaPlanKind.Release, UpdateChecker.Newest(releases, includeBeta: true), none);
        }

        var chosen = openPrs.Where(p => selection.Contains(p.Number)).OrderBy(p => p.Number).ToList();
        if (chosen.Count == 0)
        {
            return new BetaPlan(BetaPlanKind.Release, UpdateChecker.Newest(releases, includeBeta: false), none);
        }

        if (chosen.Count == 1)
        {
            var single = UpdateChecker.Newest(releases.Where(r => PrNumberOf(r) == chosen[0].Number), includeBeta: true);
            return new BetaPlan(single == null ? BetaPlanKind.Waiting : BetaPlanKind.Release, single, chosen);
        }

        var wanted = chosen.Select(p => p.Number).ToList();
        var kombi = releases
            .Where(IsKombi)
            .Select(r => (Release: r, Info: ParseKombi(r.Notes)))
            .Where(k => k.Info != null
                && k.Info.Requested.SequenceEqual(wanted)
                && chosen.All(p => !k.Info.Shas.TryGetValue(p.Number, out var sha)
                    || sha.StartsWith(p.HeadSha, StringComparison.OrdinalIgnoreCase)
                    || p.HeadSha.StartsWith(sha, StringComparison.OrdinalIgnoreCase)))
            .Select(k => k.Release)
            .OrderByDescending(r => UpdateChecker.Normalize(r.Version))
            .FirstOrDefault();
        return new BetaPlan(kombi == null ? BetaPlanKind.NeedsBuild : BetaPlanKind.Release, kombi, chosen);
    }

    /// <summary>
    /// Soll die Kombi jetzt (wieder) bestellt werden? Nicht, wenn genau diese schon bestellt ist und
    /// der Auftrag jünger als <paramref name="retryAfter"/> ist (ein Build dauert ~10 Minuten).
    /// </summary>
    public static bool ShouldRequest(string signature, string? lastSignature, DateTimeOffset? lastAt, DateTimeOffset now, TimeSpan retryAfter) =>
        signature != lastSignature || lastAt == null || now - lastAt.Value > retryAfter;

    /// <summary>Liest die Antwort von /pulls (nur PRs aus diesem Repository, nicht aus Forks).</summary>
    public static IReadOnlyList<PullRequestInfo> ParsePullRequests(string json)
    {
        var list = new List<PullRequestInfo>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return list;
            }

            var own = $"{UpdateChecker.Owner}/{UpdateChecker.Repository}";
            foreach (var pr in doc.RootElement.EnumerateArray())
            {
                if (!pr.TryGetProperty("number", out var number) || number.ValueKind != JsonValueKind.Number
                    || !pr.TryGetProperty("head", out var head) || head.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var repo = head.TryGetProperty("repo", out var r) && r.ValueKind == JsonValueKind.Object
                    && r.TryGetProperty("full_name", out var fn) ? fn.GetString() : null;
                if (!string.Equals(repo, own, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var title = pr.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                var sha = head.TryGetProperty("sha", out var s) ? s.GetString() ?? "" : "";
                list.Add(new PullRequestInfo(number.GetInt32(), title, sha));
            }
        }
        catch (JsonException)
        {
        }

        return list.OrderBy(p => p.Number).ToList();
    }
}

/// <summary>Stand eines Kombi-Builds auf GitHub.</summary>
public sealed record KombiRun(string Status, string? Conclusion, DateTimeOffset CreatedAt, string? Url)
{
    public bool Finished => Status == "completed";
    public bool Failed => Finished && Conclusion != "success";
}

/// <summary>Spricht mit der GitHub-API für die Beta-Auswahl: offene PRs, Kombi bestellen, Stand abfragen.</summary>
public sealed class GitHubBetas
{
    public const string WorkflowFile = "build.yml";

    /// <summary>
    /// Seite zum Erstellen des Schlüssels, schon ausgefüllt: Name, kein Ablauf, nur „Actions: schreiben“.
    /// Das Repository wählt man dort selbst aus (geht nicht per Adresse).
    /// </summary>
    public static string NewTokenPage =>
        "https://github.com/settings/personal-access-tokens/new?name=Clippy+Betas"
        + "&description=Clippy+darf+Kombi-Betas+bauen+lassen&expires_in=none&actions=write";

    private static string Api => $"https://api.github.com/repos/{UpdateChecker.Owner}/{UpdateChecker.Repository}";

    private readonly HttpClient _http;

    public GitHubBetas(HttpClient http, string? token)
    {
        _http = http;
        Token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
    }

    public string? Token { get; }

    /// <summary>Warum der letzte Aufruf nicht geklappt hat (für die Anzeige), sonst null.</summary>
    public string? LastError { get; private set; }

    public async Task<IReadOnlyList<PullRequestInfo>?> GetOpenPullRequestsAsync(CancellationToken cancellationToken = default)
    {
        var json = await SendAsync(HttpMethod.Get, $"{Api}/pulls?state=open&per_page=100", null, cancellationToken).ConfigureAwait(false);
        return json == null ? null : BetaChoice.ParsePullRequests(json);
    }

    /// <summary>Prüft, ob der Schlüssel gilt und Builds in diesem Repository sehen darf.</summary>
    public async Task<bool> CheckTokenAsync(CancellationToken cancellationToken = default) =>
        Token != null && await SendAsync(HttpMethod.Get, $"{Api}/actions/workflows/{WorkflowFile}", null, cancellationToken).ConfigureAwait(false) != null;

    /// <summary>Bestellt bei GitHub eine Kombi-Beta aus diesen PRs (Workflow „Build“ mit Eingabe prs).</summary>
    public async Task<bool> RequestKombiAsync(IEnumerable<int> prs, CancellationToken cancellationToken = default)
    {
        if (Token == null)
        {
            LastError = Tr("Kein GitHub-Schlüssel eingetragen.", "No GitHub key entered.");
            return false;
        }

        var body = JsonSerializer.Serialize(new
        {
            @ref = "main",
            inputs = new { prs = string.Join(" ", prs.OrderBy(n => n)) },
        });
        return await SendAsync(HttpMethod.Post, $"{Api}/actions/workflows/{WorkflowFile}/dispatches", body, cancellationToken).ConfigureAwait(false) != null;
    }

    /// <summary>Neuester Kombi-Lauf, der nach <paramref name="since"/> gestartet wurde (null = noch keiner).</summary>
    public async Task<KombiRun?> GetKombiRunAsync(DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        var json = await SendAsync(HttpMethod.Get, $"{Api}/actions/workflows/{WorkflowFile}/runs?event=workflow_dispatch&per_page=10", null, cancellationToken).ConfigureAwait(false);
        return json == null ? null : ParseRuns(json, since);
    }

    public static KombiRun? ParseRuns(string json, DateTimeOffset since)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("workflow_runs", out var runs) || runs.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            KombiRun? newest = null;
            foreach (var run in runs.EnumerateArray())
            {
                if (!run.TryGetProperty("created_at", out var c) || !DateTimeOffset.TryParse(c.GetString(), out var created)
                    || created < since - TimeSpan.FromMinutes(1))
                {
                    continue;
                }

                var status = run.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "";
                var conclusion = run.TryGetProperty("conclusion", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                var url = run.TryGetProperty("html_url", out var u) ? u.GetString() : null;
                if (newest == null || created > newest.CreatedAt)
                {
                    newest = new KombiRun(status, conclusion, created, url);
                }
            }

            return newest;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<string?> SendAsync(HttpMethod method, string url, string? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ClipManager", "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        if (Token != null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        }

        if (body != null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LastError = Describe(response.StatusCode, Token != null);
                return null;
            }

            LastError = null;
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            LastError = Tr("Keine Verbindung zu GitHub. Bist du online?", "Can't reach GitHub. Are you online?");
            return null;
        }
    }

    public static string Describe(HttpStatusCode status, bool withToken) => status switch
    {
        HttpStatusCode.Unauthorized => Tr("GitHub kennt den Schlüssel nicht (falsch kopiert oder gelöscht?).",
            "GitHub doesn't know the key (copied wrong or deleted?)."),
        HttpStatusCode.Forbidden or HttpStatusCode.NotFound when withToken =>
            Tr("Der Schlüssel darf das nicht. Beim Erstellen „clip-manager“ auswählen und bei „Actions“ Lesen und Schreiben erlauben.",
                "The key isn't allowed to do that. When creating it, select “clip-manager” and allow read and write for “Actions”."),
        HttpStatusCode.UnprocessableEntity => Tr("GitHub hat den Auftrag nicht angenommen (Workflow noch nicht auf main?).",
            "GitHub didn't accept the job (workflow not on main yet?)."),
        _ => UpdateChecker.DescribeStatus(status),
    };
}
