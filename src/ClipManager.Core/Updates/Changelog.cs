namespace ClipManager.Core.Updates;

/// <summary>Ein Eintrag im Changelog: Version, Datum und was sich geändert hat (Zeilen, "• " = Aufzählung).</summary>
public sealed record ChangelogEntry(Version Version, bool IsBeta, DateTimeOffset? Date, IReadOnlyList<string> Lines);

/// <summary>
/// Baut aus den GitHub-Releases den Changelog. Die Texte kommen aus dem Abschnitt "## Changelog"
/// der PR-Beschreibung (setzt der Workflow beim Release), ältere Releases haben nur
/// "Merge pull request #… from …" + PR-Titel, daraus wird der Titel genommen.
/// </summary>
public static class Changelog
{
    /// <summary>
    /// Was ist neu seit <paramref name="from"/> bis einschließlich <paramref name="to"/> (neueste zuerst)?
    /// Übersprungene Versionen sind mit drin. Beta-Versionen nur, wenn gewünscht – außer die installierte
    /// Version selbst ist eine Beta.
    /// </summary>
    public static IReadOnlyList<ChangelogEntry> Between(IEnumerable<ReleaseInfo> releases, Version? from, Version to, bool includeBeta)
    {
        var low = from == null ? null : UpdateChecker.Normalize(from);
        var high = UpdateChecker.Normalize(to);
        return releases
            .Where(r =>
            {
                var v = UpdateChecker.Normalize(r.Version);
                return v <= high && (low == null ? v == high : v > low) && (includeBeta || !r.IsBeta || v == high);
            })
            .OrderByDescending(r => UpdateChecker.Normalize(r.Version))
            .Select(ToEntry)
            .ToList();
    }

    /// <summary>Alle Versionen für die Liste in den Einstellungen (neueste zuerst).</summary>
    public static IReadOnlyList<ChangelogEntry> All(IEnumerable<ReleaseInfo> releases, bool includeBeta) =>
        releases
            .Where(r => includeBeta || !r.IsBeta)
            .OrderByDescending(r => UpdateChecker.Normalize(r.Version))
            .Select(ToEntry)
            .ToList();

    public static ChangelogEntry ToEntry(ReleaseInfo release) =>
        new(release.Version, release.IsBeta, release.PublishedAt, CleanNotes(release.Notes));

    /// <summary>Macht aus dem Release-Text lesbare Zeilen (ohne Merge-Zeile, Markdown-Sternchen, Leerzeilen).</summary>
    public static IReadOnlyList<string> CleanNotes(string? notes)
    {
        var lines = new List<string>();
        if (string.IsNullOrWhiteSpace(notes))
        {
            return lines;
        }

        foreach (var raw in notes.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0
                || line.StartsWith("Merge pull request #", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Merge branch ", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Co-Authored-By:", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Claude-Session:", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("🤖", StringComparison.Ordinal)
                || line.StartsWith("https://claude.ai/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            line = line.Replace("**", "").Replace("`", "");
            if (line.StartsWith("#"))
            {
                line = line.TrimStart('#').Trim();
            }
            else if (line.StartsWith("- ") || line.StartsWith("* "))
            {
                line = "• " + line[2..].Trim();
            }

            if (line.Length > 0)
            {
                lines.Add(line);
            }
        }

        return lines;
    }
}
