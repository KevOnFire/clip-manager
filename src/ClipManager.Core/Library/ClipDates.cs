using System.Text.RegularExpressions;

namespace ClipManager.Core.Library;

/// <summary>
/// Liest Datum und Uhrzeit der Aufnahme aus dem Dateinamen. Viele Programme schreiben das in den Namen,
/// während die Änderungszeit der Datei oft nicht stimmt (SteelSeries GG z.B. setzt sie beim Verwalten
/// der Clips neu, dann haben alle Clips dasselbe Datum). Erkannt werden u.a.:
/// <list type="bullet">
/// <item>OBS: „Replay 2026-11-29 21-36-09“</item>
/// <item>SteelSeries: „R.E.P.O._2026-01-29_20-50-58“</item>
/// <item>NVIDIA: „Valorant 2026.01.29 - 20.50.58.03.DVR“</item>
/// <item>AMD: „Replay_2026.01.29-20.50.58“ (auch ohne Sekunden)</item>
/// <item>Xbox Game Bar / Medal / Handy: „…20260129_205058“</item>
/// </list>
/// Die Zeit im Namen ist Ortszeit.
/// </summary>
public static partial class ClipDates
{
    // Datum mit Trennzeichen (- . _), dann Leerzeichen/_/T/„ - “, dann Uhrzeit mit Trennzeichen (- . _ :), Sekunden optional.
    [GeneratedRegex(@"(?<!\d)(\d{4})([-._])(\d{2})\2(\d{2})(?:\s*-\s*|[ _T.]{1,3}|_-_)(\d{2})([-._:])(\d{2})(?:\6(\d{2}))?(?!\d)")]
    private static partial Regex SeparatedPattern();

    // Alles am Stück: 20260129_205058, 20260129-205058 oder 20260129205058.
    [GeneratedRegex(@"(?<!\d)(\d{4})(\d{2})(\d{2})[_-]?(\d{2})(\d{2})(\d{2})(?!\d)")]
    private static partial Regex CompactPattern();

    /// <summary>Aufnahmezeit aus dem Dateinamen (Ortszeit), oder null wenn keine gültige drinsteht.</summary>
    public static DateTime? FromName(string name, DateTime? nowLocal = null)
    {
        var latest = (nowLocal ?? DateTime.Now).AddDays(2);

        foreach (Match m in SeparatedPattern().Matches(name))
        {
            if (Build(m.Groups[1].Value, m.Groups[3].Value, m.Groups[4].Value,
                    m.Groups[5].Value, m.Groups[7].Value, m.Groups[8].Success ? m.Groups[8].Value : "0", latest) is { } t)
            {
                return t;
            }
        }

        foreach (Match m in CompactPattern().Matches(name))
        {
            if (Build(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value,
                    m.Groups[4].Value, m.Groups[5].Value, m.Groups[6].Value, latest) is { } t)
            {
                return t;
            }
        }

        return null;
    }

    /// <summary>Wann der Clip aufgenommen wurde (Ortszeit): aus dem Namen, sonst die Änderungszeit der Datei.</summary>
    public static DateTime RecordedLocal(ClipFile clip) =>
        FromName(clip.Name) ?? clip.ModifiedUtc.ToLocalTime();

    private static DateTime? Build(string y, string mo, string d, string h, string mi, string s, DateTime latest)
    {
        int year = int.Parse(y), month = int.Parse(mo), day = int.Parse(d);
        int hour = int.Parse(h), minute = int.Parse(mi), second = int.Parse(s);
        if (year < 2000 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)
            || hour > 23 || minute > 59 || second > 59)
        {
            return null;
        }

        var t = new DateTime(year, month, day, hour, minute, second);
        return t > latest ? null : t;
    }
}
