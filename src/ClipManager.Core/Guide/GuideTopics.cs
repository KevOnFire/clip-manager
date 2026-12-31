namespace ClipManager.Core.Guide;

/// <summary>Ein Thema der Anleitung.</summary>
/// <param name="Spot">„Zeig mir, wo das ist“, null = kein Knopf.</param>
/// <param name="Words">Weitere Wörter, unter denen man es findet.</param>
public sealed record GuideTopic(string Id, string Group, string Title, string Intro, IReadOnlyList<string> Steps, TourSpot? Spot, string Words);

public sealed record Shortcut(string Keys, string What);

/// <summary>Die Anleitung hinter „?“ und F1: kurze Themen, durchsuchbar.</summary>
public static class GuideTopics
{
    public const string Start = "start";
    public const string Keys = "tasten";
    public const string Clip = "clip";
    public const string Cut = "schneiden";
    public const string Export = "export";

    public static IReadOnlyList<GuideTopic> All { get; } = Create();

    public static IReadOnlyList<Shortcut> Shortcuts { get; } =
    [
        new(Tr("Leertaste", "Space"), Tr("Abspielen und anhalten", "Play and pause")),
        new("← →", Tr("1 Sekunde zurück oder vor, mit Shift 5", "1 second back or forward, 5 with Shift")),
        new(", .", Tr("Ein Bild zurück oder vor", "One frame back or forward")),
        new("I", Tr("Anfang hier setzen", "Set the start here")),
        new("O", Tr("Ende hier setzen", "Set the end here")),
        new("S", Tr("Schere", "Scissors")),
        new(Tr("Strg Z", "Ctrl Z"), Tr("Rückgängig", "Undo")),
        new(Tr("Strg C", "Ctrl C"), Tr("Bild kopieren", "Copy the picture")),
        new(Tr("Strg Shift C", "Ctrl Shift C"), Tr("Ausschnitt vom Bild kopieren", "Copy part of the picture")),
        new("F", Tr("Vollbild", "Full screen")),
        new(Tr("Strg ← →", "Ctrl ← →"), Tr("Voriger oder nächster Clip", "Previous or next clip")),
        new(Tr("Strg Mausrad", "Ctrl mouse wheel"), Tr("Zeitleiste vergrößern", "Zoom the timeline")),
        new("F1", Tr("Diese Anleitung", "This guide")),
    ];

    /// <summary>Themen, in denen alle getippten Wörter vorkommen (auch nur der Anfang oder die Mitte eines Worts). Leer = alle.</summary>
    public static IReadOnlyList<GuideTopic> Find(string? search)
    {
        var words = (search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? All : All.Where(t => words.All(w => TextOf(t).Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>Welches Thema bei einer Suche gleich aufgeht: am liebsten eins, das so heißt. Ohne Suche „Erste Schritte“.</summary>
    public static string Best(string? search)
    {
        var found = Find(search);
        var first = (search ?? "").Trim();
        return first.Length == 0 ? Start
            : (found.FirstOrDefault(t => t.Title.StartsWith(first, StringComparison.OrdinalIgnoreCase))
                ?? found.FirstOrDefault(t => t.Title.Contains(first, StringComparison.OrdinalIgnoreCase)) ?? found.FirstOrDefault())?.Id ?? Start;
    }

    private static string TextOf(GuideTopic t) => string.Join('\n', new[] { t.Title, t.Group, t.Intro, t.Words }.Concat(t.Steps)
        .Concat(t.Id == Keys ? Shortcuts.Select(s => $"{s.Keys} {s.What}") : []));

    private static GuideTopic[] Create()
    {
        var (begin, record, library, cut, share, lookUp) = (Tr("Loslegen", "Getting started"), Tr("Clips aufnehmen", "Recording clips"),
            Tr("Bibliothek", "Library"), Tr("Schneiden", "Cutting"), Tr("Teilen", "Sharing"), Tr("Nachschlagen", "Look up"));
        return
        [
            new(Start, begin, Tr("Erste Schritte", "First steps"),
                Tr("Tour und Einrichtung kannst du hier immer wieder starten.", "You can restart the tour and the setup here at any time."), [], null,
                Tr("tour einrichtung anfang", "tour setup beginning")),
            new(Clip, record, Tr("Einen Clip machen", "Make a clip"), Tr("Clippy merkt sich beim Spielen immer die letzte Zeit.", "While you play, Clippy always remembers the last stretch of time."),
                [
                    Tr("Spiel starten. Unten in der Bibliothek steht dann „Nimmt auf“ und was gerade aufgenommen wird.", "Start a game. At the bottom of the library it then says “Recording” and what is being recorded."),
                    Tr("Nimmt Clippy selbst auf, steht oben neben der Suche, was im Bild ist. Klick darauf, um den Monitor zu wechseln oder nur das Spiel aufzunehmen.", "If Clippy records by itself, you see what's in the picture at the top next to the search. Click it to switch the monitor or record only the game."),
                    Tr("Clip-Taste drücken, sobald etwas Gutes passiert ist.", "Press the clip hotkey as soon as something good has happened."),
                    Tr("Der Clip-Ton sagt dir, dass er gespeichert ist. Er liegt dann ganz vorne in der Bibliothek.", "The clip sound tells you it's saved. It's then right at the front of the library."),
                ], TourSpot.Dock, Tr("aufnahme taste hotkey speichern monitor bildschirm desktop", "record key hotkey save monitor screen desktop")),
            new("probleme", record, Tr("Die Aufnahme klappt nicht", "Recording doesn't work"), Tr("Meistens hilft einer von diesen drei Punkten.", "Usually one of these three helps."),
                [
                    Tr("Unten in der Bibliothek nachsehen, was aufgenommen wird. Dein Spiel fehlt? Unter Einstellungen → Aufnahme bei den Spielen eintragen.", "Check at the bottom of the library what is being recorded. Your game is missing? Add it under Settings → Recording in the games section."),
                    Tr("Bild schwarz, und das Spiel läuft als Administrator? Unter Einstellungen → Aufnahme „Mit Adminrechten aufnehmen“ einschalten.", "The picture is black and the game runs as administrator? Turn on “Record with admin rights” under Settings → Recording."),
                    Tr("Eine Stimme fehlt? Im Mixer auf derselben Seite nachsehen, ob der Balken ausschlägt.", "A voice is missing? Check in the mixer on the same page whether its bar moves."),
                ], TourSpot.Dock, Tr("schwarz kein ton spiel nicht erkannt fehler admin", "black no sound audio game not recognized error admin")),
            new("suchen", library, Tr("Clips finden", "Find clips"), Tr("Bei vielen Clips hilft dir das Suchfeld oben.", "With many clips, the search field at the top helps."),
                [
                    Tr("Name eintippen, dann bleiben nur passende Clips übrig.", "Type a name and only matching clips remain."),
                    Tr("Datum eintippen („gestern“, „12.11.“), dann springt die Liste zu dem Tag. Der Kalender im Feld kann das auch.", "Type a date (“yesterday”, “Nov 12”) and the list jumps to that day. The calendar in the field can do that, too."),
                    Tr("Darunter ein Spiel oder einen Ordner auswählen, um nur diese Clips zu sehen.", "Below it, choose a game or a folder to see only those clips."),
                ], TourSpot.Search, Tr("suche datum kalender spiel filter", "search date calendar game filter")),
            new("ordnung", library, Tr("Ordnung halten", "Keep things tidy"), Tr("Favoriten, Kategorien und Verstecken merkt sich nur Clippy, die Datei bleibt, wie sie ist.", "Only Clippy remembers favorites, categories and hiding, the file stays as it is."),
                [
                    Tr("Der Stern auf dem Clip macht ihn zum Favoriten.", "The star on a clip makes it a favorite."),
                    Tr("Rechtsklick auf einen Clip: umbenennen, verstecken oder löschen. Gelöschte Clips landen im Papierkorb.", "Right-click a clip: rename, hide or delete it. Deleted clips go to the Recycle Bin."),
                    Tr("Mit dem Kästchen oben rechts wählst du viele Clips auf einmal aus und legst sie in eine Kategorie.", "With the checkbox at the top right you select many clips at once and put them into a category."),
                ], TourSpot.Star, Tr("favorit kategorie löschen verstecken umbenennen", "favorite category delete hide rename")),
            new(Cut, cut, Tr("Kürzen und rausschneiden", "Trim and cut out"), Tr("Dein Original bleibt immer, wie es ist.", "Your original always stays as it is."),
                [
                    Tr("Die gelben Griffe im Filmstreifen kürzen Anfang und Ende.", "The yellow handles in the filmstrip trim the start and the end."),
                    Tr("Mitten im Clip: S drücken und mit der Schere über die Stelle ziehen.", "In the middle of the clip: press S and drag the scissors across the part."),
                    Tr("Vertan? Strg+Z macht den letzten Schritt rückgängig.", "Made a mistake? Ctrl+Z undoes the last step."),
                ], TourSpot.Cut, Tr("schere anfang ende weg", "scissors start end remove")),
            new("ton", cut, Tr("Ton leiser oder stumm", "Turn audio down or off"), Tr("Geht für jede Spur einzeln, auch nur an einer Stelle.", "Works for each track on its own, even for just one part."),
                [
                    Tr("Ganze Spur: Regler links neben der Spur, oder den Haken rausnehmen.", "Whole track: use the slider to the left of the track, or remove its check mark."),
                    Tr("Nur eine Stelle: in der Spur darüber ziehen und „Lautstärke ändern …“ wählen.", "Just one part: drag across it in the track and choose “Change volume …”."),
                    Tr("Ganz weg? In dem Fenster „Ganz stumm schalten“ ankreuzen.", "Completely gone? Tick “Mute completely” in that window."),
                ], TourSpot.Track, Tr("leiser lauter lautstärke mikro discord musik stumm", "quieter louder volume mic discord music mute")),
            new("tempo", cut, Tr("Zeitlupe und Zeitraffer", "Slow motion and time-lapse"), Tr("Von zehnmal langsamer bis viermal schneller.", "From ten times slower to four times faster."),
                [
                    Tr("Mit der rechten Maustaste über den Filmstreifen ziehen.", "Drag across the filmstrip with the right mouse button."),
                    Tr("„Zeitlupe / Zeitraffer …“ wählen und das Tempo einstellen.", "Choose “Slow motion / time-lapse …” and set the speed."),
                    Tr("Das farbige Band unter dem Filmstreifen kannst du danach verschieben, mit Rechtsklick ändern oder löschen.", "Afterwards you can move the colored band below the filmstrip, or right-click it to change or delete it."),
                ], TourSpot.Ends, Tr("slowmo langsam schnell", "slowmo slow fast speed")),
            new("objekte", cut, Tr("Text, Bilder und Zoom", "Text, images and zoom"), Tr("Alles, was du im Clip zeigen oder verdecken willst.", "Everything you want to show or cover up in the clip."),
                [
                    Tr("Der Knopf unten links im Video öffnet Box, Kreis, Unschärfe, Text, Bild und Sound.", "The button at the bottom left of the video opens box, circle, blur, text, image and sound."),
                    Tr("Unter dem Filmstreifen auf „Objekte“ stellst du ein, wann etwas zu sehen ist.", "Under “Objects” below the filmstrip you set when something is visible."),
                    Tr("Unter „Zoom“ mit „+ Zoom hier“ nah ranholen. Auf Wunsch folgt der Zoom einem Gegner von selbst.", "Under “Zoom”, get close with “+ Zoom here”. If you like, the zoom follows an enemy by itself."),
                ], TourSpot.Modes, Tr("unschärfe sound keyframe verfolgen verpixeln", "blur sound keyframe track pixelate")),
            new("stimme", cut, Tr("Eigene Stimme aufnehmen", "Record your own voice"), Tr("Sprich einen Kommentar zum Clip ein, der Clip läuft dabei mit.", "Record a comment for the clip while the clip plays along."),
                [
                    Tr("Abspielkopf dahin setzen, wo es losgehen soll. Unter „Objekte“ auf das Mikro drücken.", "Put the playhead where it should start. Under “Objects”, press the microphone."),
                    Tr("Auf das große Mikro drücken und sprechen. Nochmal drücken, dann ist die Aufnahme fertig.", "Press the big microphone and speak. Press it again and the recording is done."),
                    Tr("In der Aufnahme über eine Stelle ziehen, um sie rauszuschneiden, stumm, leiser oder lauter zu machen.", "Drag across a part of the recording to cut it out, mute it or make it quieter or louder."),
                    Tr("„Einfügen“ drücken. Ein Klick auf den Balken öffnet die Aufnahme später wieder.", "Press “Insert”. Clicking the bar opens the recording again later."),
                ], TourSpot.Modes, Tr("mikro mikrofon sprachaufnahme kommentar erzählen voiceover sprechen", "mic microphone voice recording comment narrate voiceover speak")),
            new("bild", cut, Tr("Bild oder GIF machen", "Make an image or GIF"), Tr("Beides kannst du danach direkt in Discord einfügen.", "You can paste both straight into Discord afterwards."),
                [
                    Tr("Video an der Stelle anhalten.", "Pause the video at the right spot."),
                    Tr("Kamera drücken: ganzes Bild oder nur ein Ausschnitt.", "Press the camera: whole picture or just a part of it."),
                    Tr("Oder GIF drücken und die paar Sekunden im blauen Bereich wählen.", "Or press GIF and choose the few seconds in the blue area."),
                ], TourSpot.Snapshot, Tr("screenshot standbild foto", "screenshot still photo")),
            new(Export, share, Tr("Clip für Discord klein machen", "Make a clip small enough for Discord"), Tr("Clippy rechnet so lange, bis der Clip unter das Limit passt.", "Clippy keeps going until the clip fits the limit."),
                [
                    Tr("Im Editor auf „Exportieren“.", "In the editor, click “Export”."),
                    Tr("Größe wählen. Ohne Nitro sind es 20 MB.", "Choose a size. Without Nitro it's 20 MB."),
                    Tr("Den fertigen Clip aus dem Fenster direkt in Discord ziehen.", "Drag the finished clip from the window straight into Discord."),
                ], TourSpot.Export, Tr("größe mb nitro limit speichern", "size mb nitro limit save")),
            new("channel", share, Tr("In einen Channel senden", "Send to a channel"), Tr("Ohne Umweg über Discord.", "Without going through Discord."),
                [
                    Tr("Einmal einrichten: Einstellungen → Export → Discord-Channels.", "Set it up once: Settings → Export → Discord channels."),
                    Tr("Danach im Editor auf „Exportieren“, Größe wählen, dann „Discord“ und den Channel anklicken.", "Then click “Export” in the editor, choose a size, then “Discord” and the channel."),
                    Tr("Noch schneller: Rechtsklick auf einen Clip → „In Discord senden“.", "Even faster: right-click a clip → “Send to Discord”."),
                ], TourSpot.Export, Tr("webhook server", "webhook server")),
            new("link", share, Tr("Link zum Clip", "Link to a clip"), Tr("Für Leute ohne Discord, oder wenn der Clip groß bleiben soll.", "For people without Discord, or when the clip should stay big."),
                [
                    Tr("Im Editor auf „Exportieren“, Größe wählen, dann „Link“.", "Click “Export” in the editor, choose a size, then “Link”."),
                    Tr("Hochladen. Jeder mit dem Link kann den Clip sehen.", "Upload it. Anyone with the link can see the clip."),
                    Tr("Der Link steht danach auch am Clip in der Bibliothek.", "Afterwards the link is also on the clip in the library."),
                ], TourSpot.Export, Tr("catbox hochladen url", "catbox upload url")),
            new(Keys, lookUp, Tr("Tastenkürzel", "Keyboard shortcuts"), Tr("Gelten im Editor, F1 auch in Bibliothek und Einstellungen.", "These work in the editor, F1 in the library and settings too."), [], null, Tr("kürzel tasten", "shortcut keys")),
        ];
    }
}
