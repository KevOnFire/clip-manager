namespace ClipManager.Core.Settings;

/// <summary>Etwas Neues in den Einstellungen.</summary>
/// <param name="Id">Kennung, dieselbe wie in der Oberfläche (<c>New="…"</c> an der Zeile). Nie für etwas anderes wiederverwenden.</param>
/// <param name="Page">Bereich links, in dem es liegt (Tag des Eintrags, z.B. "SecExport").</param>
public sealed record NewSetting(string Id, string Page);

/// <summary>
/// „NEU“-Schilder in den Einstellungen: an der neuen Einstellung und links an ihrem Bereich, jedes bis man einmal darauf gedrückt hat.
/// Kommt eine Einstellung dazu: hier eintragen und in der Oberfläche <c>New="…"</c> setzen. Einträge, die schon Wochen alt sind, können raus.
/// </summary>
public static class NewSettings
{
    public static readonly IReadOnlyList<NewSetting> All =
    [
        new("sprache", "SecGeneral"),
        new("links", "SecExport"),
        new("startbildschirm", "SecDesign"),
        new("spiellogo", "SecToast"),
    ];

    /// <summary>
    /// Beim Start: Wer Clippy zum ersten Mal benutzt, für den ist alles neu, also bekommt er keine Schilder. Wer schon länger dabei ist, bekommt sie.
    /// Ergebnis: Es wurde gerade entschieden.
    /// </summary>
    public static bool Decide(AppSettings settings)
    {
        if (settings.SeenNewSettings is not null)
        {
            return false;
        }

        var newUser = settings.LastRunVersion is null && settings.ClipFolders.Count == 0;
        settings.SeenNewSettings = newUser ? All.SelectMany(n => new[] { n.Id, PageKey(n) }).ToList() : [];
        return true;
    }

    /// <summary>Bekommt diese Einstellung ein Schild?</summary>
    public static bool IsNew(AppSettings settings, string id) => All.Any(n => n.Id == id) && !Seen(settings, id);

    /// <summary>Bekommt dieser Bereich ein Schild? Ja, solange darin etwas Neues liegt und man seitdem nicht auf den Bereich gedrückt hat.</summary>
    public static bool IsPageNew(AppSettings settings, string page) =>
        All.Any(n => n.Page == page && !Seen(settings, n.Id) && !Seen(settings, PageKey(n)));

    /// <summary>Auf die Einstellung gedrückt. Ergebnis: Das Schild war noch da.</summary>
    public static bool Press(AppSettings settings, string id) => IsNew(settings, id) && Remember(settings, [id]);

    /// <summary>Auf den Bereich gedrückt. Die Schilder an den Einstellungen darin bleiben.</summary>
    public static bool PressPage(AppSettings settings, string page) =>
        IsPageNew(settings, page) && Remember(settings, All.Where(n => n.Page == page).Select(PageKey));

    // Pro Einstellung gemerkt, damit der Bereich beim nächsten Neuen wieder ein Schild bekommt
    private static string PageKey(NewSetting setting) => $"{setting.Page}/{setting.Id}";

    private static bool Seen(AppSettings settings, string key) => settings.SeenNewSettings?.Contains(key) == true;

    private static bool Remember(AppSettings settings, IEnumerable<string> keys)
    {
        settings.SeenNewSettings = (settings.SeenNewSettings ?? []).Union(keys).ToList();
        return true;
    }
}
