<p align="center">
  <img src="docs/clippy-logo.png" alt="Clippy Logo" width="200" />
</p>

<h1 align="center">Clippy</h1>

<p align="center">
  OBS-Clips anschauen, nach Spiel sortieren, schneiden und passend für Discord exportieren.<br />
  Windows-Programm, komplett auf Deutsch.
</p>

<p align="center">
  <a href="https://github.com/KevOnFire/clip-manager/releases/latest/download/Clippy-Setup.exe"><b>Clippy herunterladen</b></a>
  · <a href="https://github.com/KevOnFire/clip-manager/releases">Alle Versionen</a>
  · <a href="#erste-schritte">Erste Schritte</a>
</p>

https://github.com/user-attachments/assets/8d4500fe-e0c5-4a80-b141-20b9b651ac55

Clippy nimmt deine Clips selbst auf oder überlässt das [OBS](https://obsproject.com) mit seinem Replaypuffer. Danach kümmert es sich um den Rest. Deine Originale bleiben dabei unberührt, außer du willst sie ausdrücklich ersetzen.

## Was Clippy kann

### Clips finden

- **Bibliothek:** Clips aus einem oder mehreren Ordnern als Kacheln, mit Vorschau beim Drüberfahren
- **Nach Spiel filtern:** Clippy erkennt das Spiel am Dateinamen und zeigt auf Wunsch nur dessen Clips, siehe [Spiele-Erkennung](#spiele-erkennung)
- **Ordnung halten:** Favoriten, eigene Kategorien, Suche, Sortierung, „NEU“ an frischen Clips, Clips verstecken oder viele auf einmal auswählen
- **Umbenennen, kopieren, löschen:** Gelöschtes landet im Papierkorb

### Schneiden und bearbeiten

- **Schneiden:** Anfang und Ende kürzen, Stellen in der Mitte rausschneiden. Schnitte merkt sich Clippy von selbst
- **Tonspuren einzeln:** Spiel, Mikro, Discord und Musik getrennt an/aus, lauter, leiser oder nur an einer Stelle stumm
- **Zeitlupe und Zeitraffer:** einzelne Stellen von 0,1× bis 4×, mit weichem Übergang
- **Zoom:** fest auf eine Stelle, von Hand über mehrere Punkte oder automatisch, dann verfolgt eine KI auf deinem PC das markierte Objekt
- **Objekte im Video:** Text, Boxen, Kreise, Unschärfe, Bilder, GIFs und eigene Sounds
- **VST3-Plugins:** Effekte wie Hall oder EQ auf Tonspuren (in den Einstellungen einschaltbar)
- **Gleichzeitige Clips:** Hast du im selben Moment noch einen Clip gespeichert, zeigt ihn die Zeitleiste und du springst direkt rüber

### Teilen

- **Export für Discord:** Clippy rechnet den Clip passend für dein Limit (ohne Nitro, Nitro Basic oder Nitro) und passt die Auflösung an. Schnell über die Grafikkarte (NVIDIA oder AMD), sonst über den Prozessor
- **Direkt in Discord senden:** Channel einmal per Webhook einrichten, danach reichen ein paar Klicks. Oder den fertigen Clip reinziehen oder kopieren
- **Link erstellen:** Clip auf Knopfdruck hochladen (Catbox) und den Link überall verschicken, mit Ablauf nach 1 Stunde bis 3 Tagen oder für immer
- **Bilder und GIFs:** das aktuelle Bild mit Strg+C kopieren oder aus einer kurzen Stelle ein GIF machen, das in Discord passt
- **Discord-Sounds:** aus einer Stelle in einer Tonspur einen kurzen Sound fürs Soundboard machen, gleich in passender Länge und Lautstärke
- **Speichern:** in voller Qualität als Kopie, unter neuem Namen oder anstelle des Originals

### Rund ums Aufnehmen

- **Aufnehmen ohne OBS:** Ein kleines Programm neben der Uhr erkennt dein Spiel, nimmt es auf und speichert per Taste die letzten Sekunden. Clippy selbst muss dafür nicht offen sein, ins Internet geht dabei nichts
- **Aus OBS übernehmen:** Qualität, Auflösung, Clip-Taste, Tonspuren, Lautstärken und Filter kommen 1:1 mit. Dein OBS-Profil bleibt, wie es ist, und du kannst jederzeit zurück
- **Mixer mit Pegeln:** siehst du sofort, ob Mikro, Spiel und Discord ankommen, dazu dieselben Filter wie in OBS (Limiter, Rauschunterdrückung, Kompressor …)
- **Oder mit OBS:** Ein Assistent stellt Qualität, Tonspuren, Clip-Taste und Autostart ein. Deine bisherigen OBS-Einstellungen bleiben erhalten
- **Game-Audio-Anzeige:** zeigt unten in der Bibliothek, welches Programm gerade aufgenommen wird
- **Einblendungen auf dem Monitor:** wenn ein Clip gespeichert wurde, wenn ein Spiel aufgenommen wird („Recording: Valorant“) und wenn dein Mikro länger nichts aufnimmt. Viele Designs, für den Clip auch eigene GIFs. Alle drei sind am Anfang aus

### Aussehen

- Eigener Farbverlauf, eigene Akzentfarbe und animierte Startbildschirme mit eigenen Farben

## Spiele-Erkennung

Nimmt Clippy selbst auf, oder mit dem mitgelieferten OBS-Skript, heißen neue Clips gleich nach dem Spiel:

`Replay 2026-12-11 20-15-03.mp4` wird zu `Valorant 2026-12-11 20-15-03.mp4`

- **Welche Spiele?** Das Skript nimmt das Programm, das OBS per Spielaufnahme erfasst. Bekannte Spiele haben einen festen Namen, bei allen anderen kommt er aus dem Fenstertitel.
- **In der Bibliothek:** Oben unter **Alle Spiele** wählst du ein Spiel aus oder suchst danach. Tippst du ins Suchfeld ein Datum („12.11.“, „gestern“) oder nimmst den Kalender darin, springt die Liste zu den Clips von diesem Tag.
- **Ältere Clips:** Auch Dateinamen von SteelSeries und NVIDIA werden erkannt, wenn das Spiel vor dem Datum steht.
- **Nicht oder falsch erkannt?** Rechtsklick auf den Clip → **Spiel zuordnen**. Die Datei selbst bleibt, wie sie ist.

Das Skript trägt der OBS-Assistent mit ein. Wer OBS selbst eingerichtet hat, fügt es in OBS unter **Werkzeuge → Skripte** hinzu: In Clippy öffnet **Einstellungen → Aufnahme → Skript-Ordner öffnen** den Ordner, die Datei heißt `spiel-erfassung.lua`.

## Programm herunterladen

1. [**Clippy-Setup.exe**](https://github.com/KevOnFire/clip-manager/releases/latest/download/Clippy-Setup.exe) herunterladen und starten.
2. Windows fragt beim ersten Mal evtl. nach („Der Computer wurde durch Windows geschützt“): **Weitere Informationen → Trotzdem ausführen**.
3. Im Assistenten wählen: nur für dich oder für alle Benutzer, Zielordner, Desktop-Symbol und Startmenü-Eintrag.

Du brauchst ein 64-Bit-Windows. FFmpeg ist schon dabei.

**Updates** installierst du direkt im Programm: Unten erscheint **Update auf …**. Wer Neues früher testen will, schaltet unter **Einstellungen → Programm** die Beta-Versionen ein. Dort kommst du auch zu älteren Versionen zurück.

**Entfernen** geht wie bei jedem Programm über Windows-Einstellungen → Apps. Deine Clips bleiben dabei immer liegen.

<details>
<summary>Ohne Installer</summary>

[`ClipManager-win-x64.zip`](https://github.com/KevOnFire/clip-manager/releases/latest/download/ClipManager-win-x64.zip) herunterladen, entpacken (nicht nach „Programme“) und `ClipManager.exe` starten. Der Ordner `ffmpeg` muss daneben liegen bleiben.

Die Datei heißt aus technischen Gründen weiter `ClipManager.exe`, damit der Update-Knopf in älteren Versionen funktioniert.

</details>

## Erste Schritte

1. **Aufnahme einrichten:** Beim ersten Start **Clippy selbst aufnehmen lassen …** oder **OBS mit Clippy einrichten …** wählen (später unter **Einstellungen → Aufnahme**). Hast du OBS schon eingerichtet, übernimmt Clippy deine Einstellungen von dort.
2. **Clip-Ordner hinzufügen**, falls der Assistent das nicht schon gemacht hat.
3. **Clip anklicken, schneiden, exportieren.**

Wer OBS lieber selbst einstellt: Aufnahmeformat **Hybrid MP4** oder **MKV**, Replaypuffer mit Hotkey und getrennte Tonspuren, z. B. 1 = alles gemischt, 2 = Spiel, 3 = Mikro, 4 = Discord, 5 = Musik. Nur dann lässt sich in Clippy jede Spur einzeln bearbeiten.

## Tastenkürzel im Editor

| Taste | Was passiert |
| --- | --- |
| Leertaste oder K | Abspielen / Pause |
| ← / → | 1 Sekunde zurück / vor (mit Shift 5 Sekunden) |
| , / . | ein Bild zurück / vor |
| Pos1 / Ende | zum Anfang / Ende des Schnitts |
| I / O | Anfang / Ende hier setzen |
| S | Schere: Stelle in der Zeitleiste ziehen oder Anfang und Ende anklicken, der Teil ist dann weg |
| Entf | Teil unter dem Abspielkopf rausschneiden oder wieder reinnehmen |
| Strg + Z | rückgängig |
| Strg + C | aktuelles Bild kopieren |
| Strg + ← / → | vorheriger / nächster Clip |
| Strg + Mausrad | Zeitleiste vergrößern |
| F | Vollbild (Esc beendet es) |

## Lizenz

**Original von [Kev (KevOnFire)](https://github.com/KevOnFire/clip-manager).** Clippy ist kostenlos und steht unter der [PolyForm Noncommercial License 1.0.0](LICENSE):

- **Erlaubt:** benutzen, weitergeben, umbauen und eigene Versionen (Forks) veröffentlichen, solange damit kein Geld verdient wird. Lizenz und Hinweis auf das Original müssen drinbleiben.
- **Verboten:** Clippy oder eine eigene Version davon verkaufen oder in etwas Bezahltes einbauen.
- **Deine Clips gehören dir:** Videos und Streams, die du mit Clippy machst, darfst du zu Geld machen.

Ausgenommen sind das Aufnahme-Programm (`src/ClippyRekorder`) und die OBS-Skripte (`obs/*.lua`), die wegen OBS unter der GPL stehen, sowie Logo, Name und fremde Bibliotheken. Alles dazu: [lizenzen/HINWEISE.md](lizenzen/HINWEISE.md).

## Credits

Credits to Yippie for the Logo and the Name.

"Sneaky Snitch" Kevin MacLeod (incompetech.com), Licensed under Creative Commons: By Attribution 4.0 License, http://creativecommons.org/licenses/by/4.0/

KI fürs Verfolgen: VitTrack (OpenCV Zoo) und SAM 2.1 (Meta, ONNX-Fassung von square-zero-labs), Apache License 2.0.

Aufnahme ohne OBS: Kern von [OBS Studio](https://obsproject.com) (GPL 2), Vorlage für Teile davon von [BobKabo](https://github.com/BobKabo/clip-manager) (GPL 2). Dieses Aufnahme-Programm (`src/ClippyRekorder`) steht deshalb unter der GPL 2, siehe [LICENSE](src/ClippyRekorder/LICENSE).

Fonts "Pacifico" (The Pacifico Project Authors) and "Anton" (The Anton Project Authors), SIL Open Font License 1.1, https://openfontlicense.org

## Für Entwickler

Ausführliche Übergabe für Agents und Entwickler: [CLAUDE.md](CLAUDE.md).

- C# / .NET 10, WPF mit [WPF-UI](https://github.com/lepoco/wpfui), NAudio für den Ton, FFmpeg als externes Programm.
- `src/ClipManager.Core`: Logik ohne Oberfläche (läuft auch unter Linux, hat Tests).
- `src/ClipManager`: WPF-Oberfläche (nur Windows).
- `src/ClippyMini`: kleines Tray-Programm für die Einblendungen, startet auch die Aufnahme.
- `src/ClippyRekorder`: Aufnahme ohne OBS, eigenes Programm unter der GPL 2.
- `obs`: Skripte und Töne für OBS.
- `installer`: Inno-Setup-Skript für `Clippy-Setup.exe`.
- Tests: `dotnet test tests/ClipManager.Core.Tests`
