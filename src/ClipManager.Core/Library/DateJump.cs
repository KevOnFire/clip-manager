using System.Text.RegularExpressions;

namespace ClipManager.Core.Library;

/// <summary>Getipptes Datum: ein Tag (From = To) oder ein ganzer Monat.</summary>
public sealed record DateRequest(DateOnly From, DateOnly To)
{
    public bool IsMonth => From != To;

    /// <summary>Mitte, um bei einem Monat ohne Clips den nächsten Tag zu finden.</summary>
    public DateOnly Middle => From.AddDays((To.DayNumber - From.DayNumber) / 2);
}

/// <summary>Wohin gesprungen wird. Exact = dort gibt es wirklich Clips, sonst ist Day der nächstliegende Tag mit Clips.</summary>
public sealed record DateTarget(DateOnly Day, int Count, bool Exact);

/// <summary>Ein Feld im Kalender. Day null = leeres Feld vor dem Ersten.</summary>
public sealed record CalendarDay(DateOnly? Day, int Count, bool IsToday, bool IsCurrent)
{
    public bool HasClips => Count > 0;

    public bool IsVisible => Day != null;

    public string Text => Day?.Day.ToString() ?? string.Empty;

    public string CountText => Count > 0 ? Count.ToString() : string.Empty;

    public string? Hint => Count > 0 ? DateJump.Clips(Count) : null;
}

/// <summary>
/// Über die Suche zu einem Datum springen: versteht „12.11.“, „12.11.2025“, „12. nov“, „2026-11-12“, „november“,
/// „gestern“ oder „samstag“ (der letzte), alles auch auf Englisch („nov 12“, „yesterday“), und sagt, zu welchem Tag mit Clips es geht.
/// </summary>
public static partial class DateJump
{
    private static readonly string[] GermanMonths =
        { "Januar", "Februar", "März", "April", "Mai", "Juni", "Juli", "August", "September", "Oktober", "November", "Dezember" };

    private static readonly string[] EnglishMonths =
        { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" };

    // Reihenfolge wie DayOfWeek
    private static readonly string[] GermanWeekdays = { "Sonntag", "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag" };

    private static readonly string[] EnglishWeekdays = { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };

    private static string[] Months => Translation.English ? EnglishMonths : GermanMonths;

    [GeneratedRegex(@"^(\d{4})-(\d{1,2})(?:-(\d{1,2}))?$")]
    private static partial Regex IsoPattern();

    [GeneratedRegex(@"^(\d{1,2})[./](\d{4})$")]
    private static partial Regex MonthYearPattern();

    [GeneratedRegex(@"^(\d{1,2})[./]\s?(\d{1,2})(?:\.|[./]\s?(\d{4}|\d{2}))?$")]
    private static partial Regex DayMonthPattern();

    [GeneratedRegex(@"^(?:(\d{1,2})(?:\.|st|nd|rd|th)?\s*)?([a-zäöü]{3,})\.?(?:,?\s+(\d{4}))?$")]
    private static partial Regex NamePattern();

    // Englisch steht der Monat oft vorne: „nov 12“, „november 12th, 2026“
    [GeneratedRegex(@"^([a-zäöü]{3,})\.?\s+(\d{1,2})(?:st|nd|rd|th)?(?:,?\s+(\d{4}))?$")]
    private static partial Regex MonthFirstPattern();

    /// <summary>
    /// Getippten Text als Datum lesen, oder null. Ohne Jahr ist immer das letzte Mal gemeint
    /// („31.12.“ am 27.12.2026 = 31.12.2025). <paramref name="slashMonthFirst"/>: „11/12“ ist der 12. November,
    /// ohne Angabe so, wie Windows das Datum schreibt (nur auf Englisch).
    /// </summary>
    public static DateRequest? Parse(string? text, DateOnly today, bool? slashMonthFirst = null)
    {
        var s = text?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(s))
        {
            return null;
        }

        if (s.Length >= 3)
        {
            if (Begins(s, "heute", "today"))
            {
                return Single(today);
            }

            if (Begins(s, "gestern", "yesterday"))
            {
                return Single(today.AddDays(-1));
            }

            if ("vorgestern".StartsWith(s, StringComparison.Ordinal))
            {
                return Single(today.AddDays(-2));
            }

            var weekday = s == "sonnabend" ? 6 : IndexOf(s, GermanWeekdays, EnglishWeekdays);
            if (weekday >= 0)
            {
                return Single(today.AddDays(-(((int)today.DayOfWeek - weekday + 7) % 7)));
            }
        }

        if (IsoPattern().Match(s) is { Success: true } iso)
        {
            return iso.Groups[3].Success ? Day(iso.Groups[1].Value, Int(iso.Groups[2]), Int(iso.Groups[3]), today) : Month(Int(iso.Groups[1]), Int(iso.Groups[2]));
        }

        if (MonthYearPattern().Match(s) is { Success: true } my)
        {
            return Month(Int(my.Groups[2]), Int(my.Groups[1]));
        }

        if (DayMonthPattern().Match(s) is { Success: true } dm)
        {
            var (day, month) = (Int(dm.Groups[1]), Int(dm.Groups[2]));
            if (s.Contains('/') && (month > 12 || (day <= 12 && (slashMonthFirst ?? WindowsWritesMonthFirst()))))
            {
                (day, month) = (month, day);
            }

            return Day(dm.Groups[3].Value, month, day, today);
        }

        if (NamePattern().Match(s) is { Success: true } name)
        {
            var month = MonthOf(name.Groups[2].Value);
            if (month == 0)
            {
                return null;
            }

            if (name.Groups[1].Success)
            {
                return Day(name.Groups[3].Value, month, Int(name.Groups[1]), today);
            }

            return Month(name.Groups[3].Success ? Int(name.Groups[3]) : month > today.Month ? today.Year - 1 : today.Year, month);
        }

        if (MonthFirstPattern().Match(s) is { Success: true } first && MonthOf(first.Groups[1].Value) is > 0 and var named)
        {
            return Day(first.Groups[3].Value, named, Int(first.Groups[2]), today);
        }

        return null;
    }

    private static bool Begins(string typed, params string[] words) => words.Any(w => w.StartsWith(typed, StringComparison.Ordinal));

    /// <summary>Stelle des Worts in der deutschen oder englischen Liste, −1 = in keiner.</summary>
    private static int IndexOf(string typed, string[] german, string[] english)
    {
        bool Fits(string word) => word.StartsWith(typed, StringComparison.OrdinalIgnoreCase);
        var index = Array.FindIndex(german, Fits);
        return index >= 0 ? index : Array.FindIndex(english, Fits);
    }

    /// <summary>1 bis 12, 0 = kein Monat.</summary>
    private static int MonthOf(string word) =>
        word.StartsWith("mrz", StringComparison.Ordinal) || word is "maerz" ? 3 : IndexOf(word, GermanMonths, EnglishMonths) + 1;

    private static bool WindowsWritesMonthFirst() =>
        Translation.English && System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern.StartsWith('M');

    /// <summary>Wie viele Clips an welchem Tag aufgenommen wurden.</summary>
    public static SortedDictionary<DateOnly, int> CountDays(IEnumerable<ClipFile> clips)
    {
        var days = new SortedDictionary<DateOnly, int>();
        foreach (var clip in clips)
        {
            var day = DayOf(clip);
            days[day] = days.GetValueOrDefault(day) + 1;
        }

        return days;
    }

    public static DateOnly DayOf(ClipFile clip) => DateOnly.FromDateTime(clip.RecordedLocal);

    /// <summary>
    /// Ziel für ein getipptes Datum. Bei einem Monat der Tag, der in der Liste zuerst kommt. Ohne Clips an dem Tag
    /// der nächstliegende (bei Gleichstand der neuere). Null nur, wenn es gar keine Clips gibt.
    /// </summary>
    public static DateTarget? Find(DateRequest request, SortedDictionary<DateOnly, int> days, bool oldestFirst = false)
    {
        if (days.Count == 0)
        {
            return null;
        }

        var inside = days.Keys.Where(d => d >= request.From && d <= request.To).ToList();
        if (inside.Count > 0)
        {
            return new DateTarget(oldestFirst ? inside[0] : inside[^1], inside.Sum(d => days[d]), true);
        }

        var nearest = days.Keys.OrderBy(d => Math.Abs(d.DayNumber - request.Middle.DayNumber)).ThenByDescending(d => d).First();
        return new DateTarget(nearest, days[nearest], false);
    }

    /// <summary>Kalenderblatt, Montag zuerst, mit leeren Feldern vor dem Ersten.</summary>
    public static IReadOnlyList<CalendarDay> MonthGrid(DateOnly month, IReadOnlyDictionary<DateOnly, int> days, DateOnly today, DateOnly? current)
    {
        var first = new DateOnly(month.Year, month.Month, 1);
        var cells = Enumerable.Repeat(new CalendarDay(null, 0, false, false), ((int)first.DayOfWeek + 6) % 7).ToList();
        for (var day = first; day.Month == first.Month; day = day.AddDays(1))
        {
            cells.Add(new CalendarDay(day, days.GetValueOrDefault(day), day == today, day == current));
        }

        return cells;
    }

    /// <summary>„Do, 12. November 2026“ bzw. „Thu, November 12, 2026“, das Jahr nur wenn gewünscht.</summary>
    public static string DayText(DateOnly day, bool withYear) => Tr(
        $"{GermanWeekdays[(int)day.DayOfWeek][..2]}, {day.Day}. {GermanMonths[day.Month - 1]}{(withYear ? $" {day.Year}" : string.Empty)}",
        $"{EnglishWeekdays[(int)day.DayOfWeek][..3]}, {EnglishMonths[day.Month - 1]} {day.Day}{(withYear ? $", {day.Year}" : string.Empty)}");

    public static string MonthText(DateOnly month) => $"{Months[month.Month - 1]} {month.Year}";

    public static string Title(DateRequest request) => request.IsMonth ? MonthText(request.From) : DayText(request.From, withYear: true);

    /// <summary>Zweite Zeile im Vorschlag: „3 Clips“ oder wohin es stattdessen geht.</summary>
    public static string Hint(DateTarget? target, DateOnly today) => target switch
    {
        null => Tr("Keine Clips", "No clips"),
        { Exact: true } => Clips(target.Count),
        _ => Tr($"Keine Clips. Am nächsten dran: {DayText(target.Day, target.Day.Year != today.Year)} ({target.Count})",
            $"No clips. Closest: {DayText(target.Day, target.Day.Year != today.Year)} ({target.Count})"),
    };

    public static string Clips(int count) => count == 1 ? Tr("1 Clip", "1 clip") : Tr($"{count} Clips", $"{count} clips");

    private static int Int(Group g) => int.Parse(g.Value);

    private static DateRequest Single(DateOnly day) => new(day, day);

    private static DateRequest? Day(string year, int month, int day, DateOnly today)
    {
        if (year.Length > 0)
        {
            var y = int.Parse(year);
            return Valid(year.Length == 2 ? 2000 + y : y, month, day) is { } exact ? Single(exact) : null;
        }

        // Ohne Jahr das letzte Mal; der 29.2. liegt bis zu acht Jahre zurück.
        for (var y = today.Year; y > today.Year - 9; y--)
        {
            if (Valid(y, month, day) is { } found && found <= today)
            {
                return Single(found);
            }
        }

        return null;
    }

    private static DateRequest? Month(int year, int month) =>
        Valid(year, month, 1) is { } first ? new DateRequest(first, first.AddDays(DateTime.DaysInMonth(year, month) - 1)) : null;

    private static DateOnly? Valid(int year, int month, int day) =>
        year is >= 1900 and <= 2999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new DateOnly(year, month, day) : null;
}
