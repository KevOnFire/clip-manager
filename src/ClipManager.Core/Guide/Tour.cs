namespace ClipManager.Core.Guide;

/// <summary>Stelle in der Oberfläche, auf die Tour und Anleitung zeigen können.</summary>
public enum TourSpot
{
    Tile, Star, Search, Game, Dock, Open, Ends, Cut, Track, Modes, Snapshot, Export, Help,
}

/// <summary>Eine Station der Tour.</summary>
/// <param name="InEditor">Im Editor (mit dem Beispiel-Clip), sonst in der Bibliothek.</param>
/// <param name="Do">Was man dafür selbst tun soll, null = nur lesen.</param>
/// <param name="Alone">Text für „Zeig mir, wo das ist“, wenn der normale vom Beispiel-Clip handelt.</param>
public sealed record TourStep(TourSpot Spot, bool InEditor, string Title, string Text, string? Do = null, string? Alone = null);

/// <summary>Stationen der Tour durch Clippy. Wo man selbst klicken soll, geht es danach von allein weiter.</summary>
public static class Tour
{
    public static IReadOnlyList<TourStep> Steps { get; } =
    [
        new(TourSpot.Tile, false, Tr("Hier landen deine Clips", "This is where your clips land"),
            Tr("Der Clip hier ist ein Beispiel. Probier daran alles aus, deine eigenen Clips fasst die Tour nicht an.",
                "This clip is a sample. Try everything on it, the tour never touches your own clips."),
            Tr("Fahr mit der Maus über den Clip", "Move the mouse over the clip")),
        new(TourSpot.Star, false, Tr("Merk dir die besten", "Keep the best ones"),
            Tr("Der Stern macht einen Clip zum Favoriten. Unter den drei Punkten daneben kannst du ihn umbenennen, verschicken, verstecken oder löschen.",
                "The star makes a clip a favorite. With the three dots next to it you can rename, send, hide or delete it."),
            Tr("Klick auf den Stern", "Click the star")),
        new(TourSpot.Search, false, Tr("Clips wiederfinden", "Find clips again"),
            Tr("Tipp später einen Namen oder ein Datum ein, zum Beispiel „gestern“ oder „12.11.“.",
                "Later, type a name or a date here, for example “yesterday” or “Nov 12”.")),
        new(TourSpot.Game, false, Tr("Nur ein Spiel zeigen", "Show just one game"),
            Tr("Clippy erkennt am Namen, aus welchem Spiel ein Clip ist. Hier suchst du dir eins aus.",
                "Clippy can tell from the name which game a clip is from. Pick one here.")),
        new(TourSpot.Dock, false, Tr("Läuft die Aufnahme?", "Is it recording?"),
            Tr("Hier unten siehst du, was gerade aufgenommen wird und wie viel Platz noch frei ist.",
                "Down here you can see what is being recorded and how much space is left.")),
        new(TourSpot.Open, false, Tr("Jetzt schneiden wir einen", "Now let's cut one"),
            Tr("Ein Klick öffnet den Clip im Editor.", "One click opens the clip in the editor."),
            Tr("Klick auf den Clip", "Click the clip")),
        new(TourSpot.Ends, true, Tr("Anfang wegschneiden", "Trim the start"),
            Tr("Ganz vorne lädt nur das Spiel, das braucht keiner. Mit dem gelben Griff rechts kürzt du genauso das Ende.",
                "At the very start the game is just loading, nobody needs that. The yellow handle on the right trims the end the same way."),
            Tr("Zieh den gelben Griff ganz links ein Stück nach rechts", "Drag the yellow handle on the far left a bit to the right"),
            Tr("Die gelben Griffe kürzen Anfang und Ende. Mit der rechten Maustaste ziehst du eine Stelle auf, zum Beispiel für Zeitlupe.",
                "The yellow handles trim the start and the end. Drag with the right mouse button to pick a part, for example for slow motion.")),
        new(TourSpot.Cut, true, Tr("Mittendrin was rausschneiden", "Cut something out of the middle"),
            Tr("In der Mitte ist das Spiel pausiert. Mit der Schere ist die Stelle sofort weg, mit Strg+Z ist sie wieder da.",
                "In the middle the game is paused. With the scissors that part is gone right away, Ctrl+Z brings it back."),
            Tr("Drück S und zieh mit der Schere über die Pause", "Press S and drag the scissors across the pause"),
            Tr("S drücken oder „Rausschneiden“ anklicken und mit der Schere über die Stelle ziehen. Mit Strg+Z ist sie wieder da.",
                "Press S or click “Cut out” and drag the scissors across the part. Ctrl+Z brings it back.")),
        new(TourSpot.Track, true, Tr("Jede Stimme einzeln", "Every voice on its own"),
            Tr("Spiel, Mikro, Discord und Musik liegen auf eigenen Spuren. Mit dem Regler wird eine Spur leiser, ohne Haken ist sie weg. Im Beispiel hörst du nur das Spiel.",
                "Game, mic, Discord and music are on their own tracks. The slider turns a track down, without the check mark it's gone. In the sample you only hear the game."),
            Tr("Mach eine Spur aus oder leiser", "Turn a track off or down"),
            Tr("Spiel, Mikro, Discord und Musik liegen auf eigenen Spuren. Mit dem Regler wird eine Spur leiser, ohne Haken ist sie weg.",
                "Game, mic, Discord and music are on their own tracks. The slider turns a track down, without the check mark it's gone.")),
        new(TourSpot.Modes, true, Tr("Mehr Möglichkeiten", "More to play with"),
            Tr("Unter „Objekte“ legst du Text, Bilder, Unschärfe oder Sounds in den Clip. Unter „Zoom“ holst du etwas nah ran.",
                "Under “Objects” you put text, images, blur or sounds into the clip. Under “Zoom” you get close to something."),
            Tr("Klick auf „Objekte“ oder „Zoom“", "Click “Objects” or “Zoom”")),
        new(TourSpot.Snapshot, true, Tr("Bild oder GIF", "Image or GIF"),
            Tr("Die Kamera kopiert das Bild, das du gerade siehst, oder nur einen Ausschnitt. Daneben machst du aus ein paar Sekunden ein GIF.",
                "The camera copies the picture you're looking at, or just a part of it. Next to it you turn a few seconds into a GIF.")),
        new(TourSpot.Export, true, Tr("Fertig? Dann raus damit", "Done? Then share it"),
            Tr("Größe wählen, und Clippy macht den Clip klein genug für Discord. Danach reinziehen, direkt senden oder als Link teilen. Dein Original bleibt, wie es ist.",
                "Choose a size and Clippy makes the clip small enough for Discord. Then drag it in, send it directly or share it as a link. Your original stays as it is.")),
        new(TourSpot.Help, false, Tr("Falls du mal hängst", "If you ever get stuck"),
            Tr("Hinter dem Fragezeichen steht die Anleitung mit allem, was Clippy kann. Sie geht auch mit F1 auf.",
                "Behind the question mark is the guide with everything Clippy can do. F1 opens it, too.")),
    ];

    public static TourStep Of(TourSpot spot) => Steps.First(s => s.Spot == spot);

    /// <summary>
    /// Wo es weitergeht, wenn man selbst in den Editor oder zurück in die Bibliothek gewechselt ist: bei der nächsten Station, die dort ist.
    /// </summary>
    public static int NextOnPage(int index, bool inEditor)
    {
        for (var i = index; i < Steps.Count; i++)
        {
            if (Steps[i].InEditor == inEditor)
            {
                return i;
            }
        }

        return index;
    }
}
