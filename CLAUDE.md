# Clippy (früher Clip Manager) – Übergabe für Agents

Diese Datei ist der Einstieg für jeden Agent (oder Menschen), der hier weiterarbeitet.
Sie beschreibt Ziel, Entscheidungen, Aufbau, Build und den Fahrplan. Bitte aktuell halten,
wenn sich etwas Wichtiges ändert (Status-Tabelle, neue Entscheidungen).

## Ziel

Windows-Programm für OBS-Clips: Clips aus einem oder mehreren Ordnern als Kacheln anzeigen,
anklicken, schneiden (Anfang/Ende, Stellen in der Mitte), Audiospuren einzeln bearbeiten
(auch einzelne Stellen stummschalten) und so exportieren, dass der Clip unter das
Discord-Upload-Limit passt. Favoriten, Löschen, Kopie, Umbenennen.
Erst für den Besitzer (Kev), später für andere ("für jedermann": beliebige Längen,
Auflösungen mindestens bis 1440p, beliebige Spuranzahl).

Aufnehmen macht OBS (Replay-Puffer), nicht dieses Programm.

## Über den Nutzer

- Kev schreibt Deutsch, locker. Antworten auf Deutsch, kurz, ohne Fachchinesisch.
- Kev programmiert nicht selbst. Er testet die fertige .exe und mergt PRs per Klick.
- Alle Texte in der Oberfläche sind Deutsch. Code-Kommentare auch Deutsch.

## Feste Entscheidungen

| Thema | Entscheidung | Warum |
| --- | --- | --- |
| Sprache/UI | C# / .NET 8, WPF mit [WPF-UI](https://github.com/lepoco/wpfui) **3.0.5** (dunkles Fluent-Design) | Ausgereift für Windows, Video + mehrere Spuren stabiler als Web-Technik (Electron/Tauri), Rust-UI zu unreif |
| Video/Audio | FFmpeg + ffprobe als externe Programme (Ordner `ffmpeg/` neben der exe) | Schnell, jedes Format, GPU-Encoder |
| GPU | NVIDIA NVENC und AMD AMF, Fallback CPU (libx264) | Kev hat NVIDIA |
| Daten | SQLite (`Microsoft.Data.Sqlite`) für Favoriten und Clip-Infos, JSON für Einstellungen | |
| Originale | Werden nur auf ausdrücklichen Wunsch ersetzt ("Original ersetzen" im Export-/Speichern-Dialog, altes Original → Papierkorb). Sonst: Schnitte werden nur gemerkt, Export erzeugt neue Datei | Sicherheit; Kev wollte Ersetzen/Kopie/Speichern unter (23.11.2026) |
| Discord-Limits | Stufen Ohne Nitro / Nitro Basic / Nitro, Standard 20 / 50 / 500 MB, in den Einstellungen änderbar | Kev hat 20 MB ohne Nitro bestätigt (23.11.2026). Alte Einstellungen mit 10 MB werden beim Start auf 20 umgestellt (`SettingsStore.Migrate`) |
| Export-Format | H.264 + AAC in MP4 | Spielt in Discord überall direkt ab |
| Export-Ablage | Export landet erst in `%TEMP%\ClipManager\Export` (für Reinziehen/Kopieren), wird erst per Knopf gespeichert | Kev wollte keine doppelten Dateien |
| Updates | GitHub Releases, Update-Knopf im Programm | Kev soll nichts manuell runterladen |
| Beta + Changelog | Jeder PR-Build (aus diesem Repo) wird eine Vorabversion `v0.N.0-beta` „Clippy 0.N.0 Beta (PR #x)“ (ältere Beta desselben PRs wird ersetzt, Betas gemergter/geschlossener PRs räumt der main-Lauf weg). Wer in den Einstellungen „Beta-Versionen bekommen“ (`BetaUpdates`) an hat, bekommt sie per Update-Knopf. Kev testet so vor dem Merge; Merge = Version für alle. Release-Text = Abschnitt `## Changelog` der PR-Beschreibung (sonst PR-Titel). Nach einem Update zeigt das Programm einmal „Was ist neu“ mit allen Versionen seit `LastRunVersion` (auch übersprungene, `Core/Updates/Changelog`), in den Einstellungen jederzeit über „Changelog“. GitHub-Link bei den Credits | Kev (28.11.2026) |
| Lautstärke ändern (Stellen) | In einer Spur Bereich ziehen → „Lautstärke ändern …“ öffnet `Editor/VolumeDialog` (dB −40…+12, Übergang am Anfang/Ende je 0–3 s, Standard 0,3 s). Gespeichert als `DuckRange(Range, Db, FadeIn, FadeOut)` in `TrackEdit.Ducked` (JSON `[Start, Ende, dB, rein, raus]`, alte 3er-Einträge bekommen 0,3 s). Übergänge passen sie nicht in den Bereich, werden anteilig gekürzt. Verlauf linear in dB. Export per `volume`-Ausdruck mit `eval=frame` nach `asetnsamples=64`, Vorschau rechnet dieselbe Kurve pro Sample. Blau = leiser, orange = lauter | Kev (24.11.2026): alle Werte selbst einstellen, nicht nur feste Stufen |
| Name/Icon | Programm heißt **Clippy** (seit 24.11.2026), Icon `src/ClipManager/Assets/clippy.ico/.png` (von Kev). Die exe heißt bewusst weiter `ClipManager.exe`, Ordner/Namespaces auch | Alte Versionen prüfen beim Update auf `ClipManager.exe` im ZIP; Umbenennen der exe würde den Update-Knopf kaputt machen |
| Editor | Läuft im Hauptfenster (`EditorView`, UserControl) statt eigenem Fenster; Vollbild per F/Doppelklick/Knopf, Esc beendet | Kev wollte kein 2. Fenster (24.11.2026) |
| Vorschau im Editor | Bild: WPF `MediaElement` (stumm), mit Farbkorrektur-Shader `Editor/Shaders/VideoLevels.fx` (16–235 → 0–255, wird im Workflow mit `fxc` übersetzt, in den Einstellungen abschaltbar). Beim Abspielen gibt der Ton den Takt vor, das Bild wird nachgezogen (Windows-Player meldet nach Sprüngen alte Positionen). Ton: Spuren per FFmpeg als WAV in den Cache, mit NAudio gemischt (`TrackPlayer`), Video ist der Takt, Ton wird bei >150 ms Abweichung nachgezogen (nicht in den ersten 800 ms nach Start/Sprung). Die NAudio-Ausgabe läuft durchgehend (Pause = Stille), gesprungen wird im Mixer: Stop()+Play() direkt hintereinander ließ bei NAudio zwei Abspiel-Threads laufen (Ton doppelt) | Hört genau, was exportiert wird. Bis die WAVs fertig sind, spielt MediaElement Spur 1. Beim Öffnen startet der Clip erst von selbst, wenn die WAVs da sind (unten „Lade Audio …“-Balken nach 250 ms, Stand aus `AudioTrackCache.ProgressOf` = Größe der `.part.wav`); selbst starten geht vorher (Kev, 10.12.2026) |
| Gleichzeitige Clips | Blaues Symbol oben im Filmstreifen an der Stelle, an der ein anderer Clip gespeichert wurde (Variante A, kein blauer Bereich). Zeit aus dem OBS-Dateinamen „Replay JJJJ-MM-TT hh-mm-ss“ = Ende des Clips, Start = Ende − Länge; sonst Änderungszeit (`Core/Library/ClipOverlap`). Alle Clips inkl. versteckter. Maus drüber = Name/Uhrzeit, Klick öffnet den anderen Clip direkt an derselben Spielstelle (`SamePlaceIn`, `EditorView.StartAt`), Vollbild bleibt | Kev (30.11.2026), Konzept https://claude.ai/artifact/7mRCwp6ivqx4c3Q1cocgYH |
| Zeichen-Werkzeuge (Objekte im Video) | Stift-Knopf unten links im Video öffnet schmal nach oben Box, Kreis, Unschärfe, Text, Stift, Bild. Objekte: `OverlayItem` (Core/Editing) in `ClipEditState.Overlays`, Ort/Größe als Anteil des Bildes (0..1), Zeiten in Sekunden im Original, Drehung um die Mitte, Z = Ebene (Liste in `EditTimeline` hinten→vorne). Vorschau: `OverlayVisuals` über dem Video (`VideoFrame` liegt genau aufs Bild), Unschärfe-Vorschau per `VisualBrush` des Players (ganzes Bild, `TileMode.FlipXY` = gespiegelt über den Rand hinaus, sonst blieb der Bildrand scharf) + `BlurEffect`; Unschärfe wahlweise Kreis (`Round`, Vorschau per `Clip`, Export-Maske als Ellipse). Schloss „Seitenverhältnis“ (`LockAspect`) wirkt beim Größe-Ändern wie Shift. Export: dieselben Bausteine werden per `RenderTargetBitmap` als PNG in Originalauflösung gezeichnet (`OverlayVisuals.RenderLayers`), FFmpeg legt sie per `overlay` mit `enable=between(t,…)` drüber; Unschärfe = `crop`+`boxblur`+`alphamerge` mit Masken-PNG. Alles vor `trim/concat`. Unter dem Filmstreifen Umschalter Ton/Objekte (`ShowObjectLanes`), Objekte als Balken in Reihen (`OverlayLayout.AssignLanes`), links Ebenen-Liste (oben = vorne, ziehen). Rechtsklick-Ziehen auf dem Filmstreifen = Bereich + Menü. Eigene Farben per Farbkreis (`ColorWheel`), gemerkt in `CustomColors`. Eingefügte Bilder werden nach `%AppData%\ClipManager\Objekt-Bilder` kopiert. GIFs: `Core/Media/GifFrames` zerlegt sie per FFmpeg in PNGs (`<gif>.frames/`, max. 30 fps, 300 Bilder, 720 px), Vorschau wählt das Bild nach Videozeit (`GifAnimation.FrameAt`), Export rendert jedes Einzelbild und spielt die Folge per `-loop 1` + `setpts` ab Objekt-Start. Rechtsklick auf Balken oder Objekt im Video = Menü (löschen, doppeln, vor/zurück, zum Anfang). Balken rasten beim Ziehen an Rändern anderer Objekte, Anfang/Ende und Abspielkopf ein (`OverlaySnap`, 8 px, Alt = frei) | Kev (26.11.2026), Vorschau https://claude.ai/artifact/BDhDDmLmDQeWXouVuB2LU6 |
| Bibliothek-Design | Variante „C2.1 Neon-Glas“ (Kev, 10.12.2026, Vorschau https://claude.ai/artifact/A5uvREi3bLp1rGYnzHCJn2): oben Glas-Leiste mit Logo, Reitern Alle/Favoriten/Geschnitten/Ungeschnitten/Versteckt (mit Anzahl, `LibraryQuery.Count`), Suche, Auswählen, Aktualisieren, Ordner hinzufügen, Einstellungen. Darunter Kategorien als Chips (Rechtsklick = umbenennen/löschen), Ordner, Sortierung. Kacheln: Bild füllt die Kachel, Name/Infos/Stern/⋮ auf Glasstreifen unten. Drüberfahren wie vorher: stumme Vorschau im Bild (Kev wollte dabei keine Knöpfe), Rand leuchtet, dünner Fortschrittsbalken. Geschnittene Clips: Vorschaubild vom geschnittenen Anfang (`ClipPreview.ThumbnailAt`, eigenes Bild je Stelle in `ThumbnailCache.PathFor(clip, at)`), Hover-Vorschau startet dort und springt über rausgeschnittene Teile (`ClipPreview.JumpFrom`, Balken zählt nur Behaltenes); Schnitte für alle Clips per `LibraryDb.GetEdits`, nach Änderung im Editor wird das Bild beim Zurückkommen neu geholt (Kev, 10.12.2026). Unten Dock: Seiten + Game-Audio, Speicher, Update, Version (`StatusPanel` wird vom Hauptfenster in `LibraryView.StatusHost` umgehängt, in den Einstellungen in die Leiste oben). Akzent = `AppSettings.AccentColor` (Standard „auto“ = kräftigste Farbe des eigenen Farbverlaufs, ohne Verlauf die Windows-Farbe; sonst „windows“ oder #RRGGBB, wählbar unter Einstellungen → Design → Akzentfarbe). Knöpfe, Schalter, Haken, Regler, Abzeichen sind immer einfarbig: `Palette.Main` = bunteste Farbe des Verlaufs (bei „auto“) bzw. die eigene/Windows-Farbe, und zwar genau in ihrer Helligkeit (`AccentColors.ShadesOf`: gleicher Farbton/Sättigung, Hover etwas heller; Kev 10.12.: dunkles Rot wurde vorher immer knallrot). Nur Ränder/Ringe (`AccentFrameBrush`, `AccentLineBrush`: Leucht-Ringe der Kacheln, aktive Reiter/Chips, Glas-Leisten) bekommen bei „auto“ einen Verlauf (links→rechts) aus allen Verlaufsfarben, dafür aufgehellt (`AccentColors.GlowOf`, mind. L 0,42, damit sie auf Dunkel sichtbar bleiben; Kev, 10.12.2026: Verlauf auf Knöpfen war zu viel). Dock unten dunkel (`GlassDockBrush`) + Schatten, damit es lesbar ist und absticht. Auswahl der Akzentfarben in `AppSettings.AccentChoices` (null = `AccentColors.Choices`), „+ Farbe“ = Farbkreis, neue Farbe bleibt gespeichert, Rechtsklick = entfernen, „Standardfarben“ setzt zurück. `App.ApplyAccent` (aus `MainWindow.ApplyTheme`, nur wenn sich die Farben ändern = `Palette.Signature`) hängt dafür ein eigenes `ResourceDictionary` mit allen Akzent-Pinseln von WPF-UI (`AccentButtonBackground`, `ToggleSwitchFillOn`, `CheckBoxCheckBackgroundFillChecked`, `SliderThumbBackground` … plus `AccentFillColorDefaultBrush`, `AccentSoftBrush`, `AccentLineBrush`, Schrift weiß/schwarz nach `Palette.DarkText`) als letztes in die App-Ressourcen. Grund: Die Pinsel in WPF-UIs `Dark.xaml` holen sich die Farbe nur einmal, beim Wechsel blieben Knöpfe sonst in der alten Farbe (Kev, 10.12.2026). Farben (Verlauf und eigene Akzentfarbe) werden per Farbkreis (`Editor/ColorWheel`) gewählt, live, gespeichert beim Schließen. Glas-Pinsel und -Stile app-weit in `Views/GlassStyles.xaml`. Animationen (`Views/Motion`, nur wenn Windows-Animationen an): Kachel wächst beim Drüberfahren (1,025) + Rand blendet ein, neue Kacheln gestaffelt einblenden (`ClipTileViewModel.EnterDelayMs`, nur Clips, die vorher nicht auf der Seite waren), Seitenwechsel Bibliothek/Editor/Einstellungen blendet ein (währenddessen `BitmapCache`, damit es mit vielen Kacheln nicht ruckelt), in den Einstellungen erscheinen Überschrift und Karten nacheinander (`SettingsView.AnimateSection`), Knöpfe/Reiter/Chips mit weichem Hover. Leucht-Ringe der Kacheln sind eingeklappt, solange sie nicht leuchten (Unschärfe-Effekt kostet). Zweite Zeile der Kachel kurz: „10.12. 01:12 · 1080p60 · 187 MB“ (`ClipLabels.TileLine`, Spuren im Tooltip), damit die Größe nicht abgeschnitten wird. Tempo: Zurück aus Editor/Einstellungen baut die Seite nur neu, wenn sich etwas geändert hat (`LibraryView.ShowAgainAsync` + `TryReusePage` frischt sonst nur Stern/Schere/NEU auf), Vorschaubilder bleiben entpackt im Speicher (`Views/ThumbnailImages`, ~240, im Hintergrund entpackt), Ton-Vorschau wird beim Schließen im Hintergrund beendet | Kev fand das alte „Menü“ nicht poliert genug; Pink kam von der Windows-Akzentfarbe (Kev, 10.12.2026) |
| Taskleiste | Automatisch ausgeblendete Taskleiste, Hauptfenster maximiert: (1) Fenster-Eigenschaft `NonRudeHWND` = 1 vor dem ersten Anzeigen (`NativeScreen.MarkNeverFullscreen`, wie Firefox): Windows hält Clippy nie für ein Vollbild-Spiel. (2) `WM_GETMINMAXINFO` (`NativeScreen.FitMaximized`): maximierte Größe = Arbeitsbereich + Rahmen, an der Taskleisten-Kante nur bis 2 px vor den Rand (`TaskbarGap.Maximized`, Größe für andere Monitore per `TaskbarGap.MaxSizeFor` vorab umgerechnet, Windows rechnet ptMaxSize vom Hauptmonitor um). (3) `WM_WINDOWPOSCHANGING` kürzt zusätzlich. WPF-UI rückt den Inhalt maximiert rundum um den Rahmen ein, `MainWindow.FixMaximizedPadding` setzt den Abstand von `ClientAreaBorder` auf den echten Überhang über den Arbeitsbereich (sonst leerer Streifen unten). Kanten: `ABM_GETAUTOHIDEBAREX`, Ausweg `ABM_GETSTATE` + `ABM_GETTASKBARPOS`, Log-Eintrag „Taskleiste automatisch ausgeblendet an: …“. Vollbild (eigenes Fenster) lässt per `TaskbarGap.Fit` 2 px frei | Sonst kommt die Taskleiste beim Drüberfahren nicht (Kev, 10.12.2026; nur `WM_WINDOWPOSCHANGING` reichte bei Kev nicht). Windows zählt ein Fenster als Vollbild, wenn sein Inhalt den ganzen Bildschirm bedeckt (Raymond Chen, 22.05.2025) |
| OBS-Einrichtung | Kein eigenes OBS-Plugin (C++, bricht bei OBS-Updates). Stattdessen Assistent `ObsSetup/ObsSetupWindow` (Einstellungen → OBS, oder Knopf im leeren Zustand der Bibliothek): 4 Schritte (OBS finden/zu machen, Qualität + Kodierer + Länge + FPS + Ordner, Ton, Clip-Taste + Autostart + Tray). Schreibt bei geschlossenem OBS per `Core/Obs/ObsConfigWriter` ein eigenes Profil „Clippy“ (basic.ini: Erweitert, Hybrid MP4, RecTracks, Replaypuffer, Dateiname `%CCYY-%MM-%DD %hh-%mm-%ss` mit Präfix „Replay“, Hotkey `OBSBasic.SaveReplayBuffer` – im Assistenten per Aufnahme-Feld: klicken, Taste/Kombi oder Maus-Seitentaste drücken, mit Linksklick übernehmen, Rechtsklick/Esc abbrechen (`Core/Obs/ObsHotkeys`); recordEncoder.json) und Szenensammlung „Clippy“ (Spielaufnahme any_fullscreen + capture_audio, Mikro `wasapi_input_capture`, Discord/Spotify `wasapi_process_output_capture` mit Priorität exe, kein Desktop-Audio, Skripte unter `modules.scripts-tool`), stellt `user.ini`/`global.ini` [Basic] darauf um. Vorher Sicherung nach `%AppData%\ClipManager\OBS-Sicherung`. Spuren lückenlos (1 Alles, 2 Spiel, dann Mikro/Discord/„Spotify & Browser“ nur wenn gewählt; Spotify + alle installierten Browser aus Registry `Clients\StartMenuInternet` je eine Anwendungs-Audioaufnahme auf derselben Spur, Kev 10.12.), Namen + an/aus gehen per `ObsSetupPlan.ApplyToClippy` in Clippys `TrackNames`/`TrackEnabledByDefault`. Qualität „Mittel“ = Kevs NVENC-Einstellung (VBR 10/12 Mbit, Keyframe 1 s, P5, Tuning hq, zwei Durchgänge qres, high, Lookahead, AQ, B-Frames 2); Spart Platz 6/8, Hoch 20/25 Mbit. NVENC-ID ab OBS 31 `obs_nvenc_h264_tex`, davor `jim_nvenc`. Autostart = Verknüpfung „OBS Studio (Clippy).lnk“ im Autostart-Ordner (Arbeitsordner = bin\64bit, `--startreplaybuffer`, Tray: `--minimize-to-tray`), Tray = user.ini `SysTrayWhenStarted`/`SysTrayMinimizeToTray` (nur bei geschlossenem OBS änderbar). Skripte + Töne liegen im Repo `obs/`, kommen per csproj in den Programmordner und werden beim Start nach `%AppData%\ClipManager\obs` kopiert (`ObsScripts.Sync`, fester Ort für OBS). `clip-ton.lua` startet den Replaypuffer beim Laden von OBS (`auto_replay`, abschaltbar), Standard-Ton `toene/0 Clippy.wav` (von Kev). Runde 3 (Kev 10.12.): Monitor (Quelle „Bildschirm“ = `monitor_capture`, ID per EnumDisplayDevices) + Auflösung (Leinwand = Monitor, Ausgabe wählbar bis Monitorhöhe); Admin ohne Nachfrage = Windows-Aufgabe `Clippy\OBS Studio` (`ObsTask`, einmal per UAC angelegt, Start per `schtasks /Run`); Edge wird nie als Browser genommen; Clip-Taste zeigt das echte Zeichen (Ü statt Semikolon, `MapVirtualKey`). Gewählte Einrichtung in `AppSettings.ObsSetup`, Einstellungen → OBS zeigt alle Punkte des Assistenten (`ObsSetupPlan.Summary`, 18 Zeilen), gelesen aus den OBS-Dateien (`ObsConfigReader`: Profil per Ordner „Clippy“ oder `Name=Clippy`, recordEncoder.json, Szenensammlung), Namen/Start-Optionen aus `AppSettings.ObsSetup`, Start-Schalter + Clip-Ton dort änderbar, nur solange OBS zu ist (Prüfung alle 2 s). „Aus OBS einlesen …“ (Kev 11.12.: hat schon eigenes Profil + Szene): Profil und Szenensammlung aus Listen wählen (vorausgewählt = was OBS gerade benutzt, `ObsConfigReader.CurrentSelection`), `ObsConfigReader.Import` liest sie (auch einfacher Modus, CQP, Spuren aus `RecTracks`/`TrackNName`, Mikro aus `AuxAudioDevice1..4`), gemerkt per `ObsSetupOptions.ProfileDir`/`SceneCollectionFile` (null = Clippys Profil). Spur-Namen + Clip-Ordner gehen in Clippy, OBS selbst bleibt unverändert; erst Start-Schalter/Clip-Ton tragen `clip-ton.lua` in die eigene Szenensammlung ein (vorher Kopie `….json.vor-clippy`) | Kev (10.12.2026), Plan https://claude.ai/artifact/77Vu6bzmFZBsVUySjLXiaA |
| Installer | `installer/Clippy.iss` (Inno Setup 7.1.1, im Workflow von den GitHub-Releases von jrsoftware/issrc), ergibt `Clippy-Setup.exe`, hängt an jedem Release/Beta neben der ZIP. Assistent dunkel (`WizardStyle=modern dark`), duzt, Bilder `installer/seite-*.png`/`logo-*.png` (aus `installer/bilder-erzeugen.py`). Erst „Für wen“: Nur für mich (Standard, `%LocalAppData%\Programs\Clippy`, keine Adminrechte) oder für alle (Programme), dann Ordner, Haken Desktop-Symbol + Startmenü, am Ende „Clippy jetzt starten“. Deinstallieren fragt, ob `%AppData%\ClipManager` + `%LocalAppData%\ClipManager` mit weg sollen (Standard Nein, Clips nie). `AppId` 7CFDA170-… nie ändern. Update-Knopf: installiert = `unins000.exe` im Programmordner (`AppUpdater.IsInstalled`) → lädt `Clippy-Setup.exe` und startet es per `UpdateScript.BuildSetup` mit `/SILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /UPDATE` (gleicher Ordner/Rechte, Verknüpfungen werden bei `/UPDATE` nicht angefasst, Clippy startet danach selbst; unter Programme fragt Windows einmal nach Admin). Ohne Installation weiter ZIP + robocopy. Workflow-Schritt „Installer testen“ (`installer/installer-testen.ps1`) klickt alles einmal durch und lädt Bildschirmfotos als Artifact „Installer-Bilder“ hoch (Tasten gehen nur an das Setup-Fenster, wenn es wirklich vorne ist, sonst landeten sie in der Runner-Konsole: Build #157 hing; Schritt hat `timeout-minutes: 10`) | Kev (10.12.2026), Vorschau https://claude.ai/artifact/VJLSLURX2ffx9ipzA583CY |
| Clip-Datum | Datum/Uhrzeit der Aufnahme kommt aus dem Dateinamen (`Core/Library/ClipDates`, `ClipFile.RecordedLocal`): OBS „Replay 2026-11-29 21-36-09“, SteelSeries „Spiel__2026-01-29__20-50-58“ (ein oder zwei _), NVIDIA „2026.01.29 - 20.50.58“, AMD, „20260129_205058“. Ohne gültiges Datum im Namen = Änderungszeit. Gilt für Kachel-Anzeige, Sortierung und gleichzeitige Clips; „NEU“ bleibt bei der Änderungszeit | SteelSeries setzt die Änderungszeit aller Clips gleich (Kev, 11.12.2026) |
| Game-Audio-Anzeige | Oben in der Kopfleiste (links neben Speicherplatz): grüner Punkt + Programm, das OBS gerade per Spielaufnahme („Beliebige Vollbildanwendung“ + „Audio erfassen“) erfasst, grauer Punkt „Nimmt kein Game-Audio auf“ / „OBS ist zu“, rot wenn es Clippy selbst ist. Quelle: OBS-Skript `obs/spiel-erfassung.lua` (fragt jede Sekunde `get_hooked` der `game_capture`-Quellen ab) schreibt `%AppData%\ClipManager\obs-spiel.txt` (`state`/`exe`/`title`/`time`, alle 5 s Lebenszeichen), Clippy liest alle 2 s (`Core/Obs/GameAudioStatus`). Ohne Datei unsichtbar | Kev (03.12.2026): vorher wurde manchmal Clippy statt des Spiels erfasst |
| Clips nach Spiel benennen | Dasselbe Skript `obs/spiel-erfassung.lua` benennt nach `REPLAY_BUFFER_SAVED` den Clip um: „Replay 2026-12-11 20-15-03.mp4“ → „Valorant 2026-12-11 20-15-03.mp4“ (Datum/Uhrzeit bleiben, sonst bricht „gleichzeitige Clips“/`ClipDates`). Spiel = gerade erfasst oder zuletzt erfasst innerhalb der Replaypuffer-Länge, sonst bleibt der Name. Name: Tabelle `KNOWN_GAMES` (exe → Name), sonst Fenstertitel aufgeräumt (bis „ - “, ohne Versionsnummern/Klammern), sonst exe ohne „-Win64-Shipping“; max. 40 Bytes, Warnliste (Clippy) nie. Umbenennen per `MoveFileExW` (Unicode), Datei gesperrt → alle 0,5 s bis 20 s nochmal, Name belegt → „(2)“. Schalter „Clips nach Spiel benennen“ im Skript (Standard an). Kein Umbenennen per OBS-Dateinamenformat, weil OBS das Format beim Start des Puffers festlegt. Suchen in der Bibliothek findet sie über den Dateinamen. Lua-Teil lokal testbar mit `luajit` (Skript gibt am Ende die Namensfunktionen zurück) | Kev (11.12.2026) |

Falls MediaElement bei manchen Formaten (MKV, HEVC) nicht reicht: LibVLC/mpv nur fürs Bild.

## Aufbau

```
src/ClipManager.Core/     Logik ohne Oberfläche (net8.0, läuft auch unter Linux, hat Tests)
  Settings/               AppSettings, SettingsStore (JSON), DiscordTier, WindowBounds (Fenstergröße merken), ThemeSettings (Farbverlauf-Design), AccentColors (Akzentfarbe + Abstufungen)
  Screen/                 TaskbarGap (2 px frei an der Kante einer automatisch ausgeblendeten Taskleiste)
  Editing/                EditTimeline (Anfang/Ende, Schnitte, entfernte Teile, Spuren, Rückgängig), TrackEdit, RangeSet, ClipEditState (JSON), TimeText
  Library/                ClipPreview (Vorschaubild/Hover ab geschnittenem Anfang), ClipScanner, ClipFile, LibraryDb (SQLite, inkl. eigene Kategorien), LibraryQuery (Filter/Sort/Seiten, Seitengröße aus Spalten, Auswahlbereich), ClipFileOps (Kopie/Umbenennen)
  Media/                  FfmpegLocator, FfmpegProbe (Version + GPU-Test), MediaInfo (ffprobe), ThumbnailCache, FilmstripCache (Zeitleiste), AudioTrackCache + Waveform (Spuren als WAV), ProcessRunner
  Export/                 ExportPlanner (Bitrate/Auflösung aus Limit), ExportCommand (FFmpeg-Filtergraph), Exporter (Lauf, Fortschritt, Größen-Check + Wiederholung)
  Obs/                    GameAudioStatus, IniFile (OBS-INI ohne Verluste ändern), ObsSetupPlan (Spuren, Qualitätsstufen, Encoder-IDs, Browser), ObsHotkeys (WPF-Taste → OBS-Tastenname), ObsConfigWriter (Profil/Szenen schreiben, Tray), ObsConfigReader (Einrichtung aus OBS zurücklesen), ObsScripts (Skripte an festen Ort kopieren)
  Updates/                UpdateChecker (GitHub-API), UpdateScript (cmd zum Ersetzen + Neustart)
  Storage/                DiskUsage (freier Speicher der Laufwerke mit Clip-Ordnern, Anzeige oben + Warnung ab DiskWarningPercent, Standard 95 %),
                          CacheFolder (Zwischenspeicher: Ort wählbar, Umzug der Dateien, Größe, Leeren, Tonspuren auf AudioCacheMaxGb begrenzt, Standard 5 GB)
src/ClipManager/          WPF-Oberfläche (net8.0-windows)
  App.xaml(.cs)           Start, globale Dienste (Settings, Db, Thumbnails). Lädt in StartAsync Schritt für Schritt und zeigt dabei den SplashWindow
  SplashWindow            Startbildschirm (Variante A „Karte“, von Kev gewählt 25.11.2026): Logo ploppt rein, Name/Infos gleiten nach, Ladebalken mit echten
                          Schritten (Einstellungen, FFmpeg, GPU max. 1,5 s, Clips max. 5 s), mind. ~1,7 s sichtbar, blendet dann ins Hauptfenster über.
                          Vorschau: https://claude.ai/artifact/U5jHWWLmax7AYHAMGJDDAB
  MainWindow              Glas-Leiste oben nur in den Einstellungen (gleiches Design wie in der Bibliothek: Logo, „Einstellungen“, rechts Status und ganz rechts die runden Knöpfe Bibliothek + Zahnrad wie in der Bibliothek); in der Bibliothek und im Editor ausgeblendet, Logo in der Titelleiste nur im Editor,
                          Status (Game-Audio, Speicher, Update, Version) sitzt in der Bibliothek unten im Dock; Vollbild
                          Vollbild = eigenes randloses schwarzes `Window` (Owner = Hauptfenster), der `EditorView` wandert hinein und beim Verlassen zurück,
                          das Fenster wird geschlossen. Grund: OBS „Beliebige Vollbildanwendung“ hängt sich an jedes bildschirmgroße Fenster und lässt erst los,
                          wenn es zu ist (sonst fehlte danach der Spielton, 30.11.2026; 1 px größer half nicht). Größe per SetWindowPos genau auf den Monitor
                          (`NativeScreen`). Player hat deshalb `UnloadedBehavior="Manual"` (Umhängen darf das Video nicht schließen, `EditorView.Close` schließt es)
  Views/LibraryView       Glas-Design (siehe „Bibliothek-Design“): Reiter, Kategorie-Chips, Kacheln mit Glasstreifen, Dock unten.
                          Kacheln, Seiten, Filter (Favoriten/geschnitten/ungeschnitten), Menü, Ordner-Überwachung,
                          Hover-Vorschau (stummes MediaElement in der Kachel), eigener Name im Programm (Tabelle display_names),
                          Klick öffnet Editor im Hauptfenster. Auswahlmodus: Kategorie zuweisen, Verstecken, Massen-Löschen (Papierkorb).
                          Verstecken (Rechtsklick oder Auswahl): nur gemerkt in Tabelle `hidden`, Datei bleibt liegen; normal ausgeblendet,
                          Filter „Versteckt“ (`LibraryFilter.HiddenOnly`) zeigt nur diese, „Wieder anzeigen“ = alter Platz in der Liste
                          Auswahlrahmen liegt genau auf dem Kachelrand, Inhalt per `Views/RoundClip` rund abgeschnitten.
                          Kacheln per `Views/SpreadWrapPanel`: freier Platz rechts geht stufenlos in die Abstände (`LibraryQuery.SpreadColumns`), 18 px rechts frei für die Bildlaufleiste
                          Neue Clips (gespeichert nach `NewClipsSince`, noch nie im Editor geöffnet, Tabelle `seen`): „NEU“ + kurzes Aufleuchten
                          Zurück aus dem Editor: Seite mit dem zuletzt offenen Clip (`FocusClip` + `LibraryQuery.PageOf`), Kachel leuchtet kurz (`IsFlashing`)
  Editor/EditorView       Editor als Seite im Hauptfenster: Player, Vollbild, Tastenkürzel (kommen über MainWindow.PreviewKeyDown),
                          speichert Schnitte automatisch in der DB. Oben „Löschen“ (Datei freigeben → Papierkorb → nächster Clip, sonst vorheriger, sonst Bibliothek),
                          Spuren einklappbar (`TracksCollapsed` in settings.json): nur Filmstreifen + links An/Aus-Knöpfe pro Spur (Kev: bleiben links), mit Animation,
                          unten „Speichern unter …“ und „Original überschreiben“ (Schnellspeichern) mit Text statt nur Icons
                          Vollbild: Spul-Leiste `Editor/SeekBar` zeigt Schnitte (gelbe Striche Anfang/Ende, abgeschnitten dunkel, rausgeschnitten rot)
                          Abspielleiste: links Zeit + Bildnummer + Ergebnis, Mitte Bild zurück / Play / Bild vor, rechts Optionen; Einzelbild auch per Komma/Punkt (`FrameStep`, landet 0,1 Bild hinter Bildanfang), angehalten zeigt die Zeit „Bild N“
                          Pfeile links/rechts im Video (Clip wechseln, Stil `VideoNavButton`, Viereck mit runden Ecken in Design-Farben `VideoNavBrush`),
                          blenden bei Maus über dem Video samt schwarzen Rändern ein; oben keine Pfeile mehr
  Editor/TimelineControl  Selbst gezeichnete Zeitleiste (Filmstreifen, Griffe, Schnitte, Abspielkopf, Spur-Zeilen).
                          Zwei Ebenen: alles außer Abspielkopf als zwischengespeichertes Bild (`BitmapCache`), Abspielkopf extra –
                          Position ändern zeichnet nur den Abspielkopf (sonst ruckelte das Video bei Ultrawide/maximiert)
                          Bedienung: in Spur ziehen = Auswahl → Menü (stumm / Lautstärke ändern / rausschneiden), Ränder von stummen und
                          rausgeschnittenen Stellen ziehbar, Klick auf so eine Stelle = Menü (wieder laut / reinnehmen)
                          Zoom: Strg + Mausrad zoomt an der Mausstelle (`Core/Editing/TimelineZoom`, max. 0,5 s sichtbar), reingezoomt
                          verschiebt Mausrad / mittlere Maustaste / dünner Rollbalken über dem Filmstreifen den Ausschnitt, beim Ziehen über
                          den Rand wird mitgescrollt, beim Abspielen umgeblättert. Filmstreifen-Bilder werden dann gekachelt statt gestreckt,
                          Wellenform nur für den sichtbaren Teil (Spitzen: 400 pro Sekunde). Neuer Clip = Zoom zurück (Kevs Kollegen, 10.12.2026)
  Editor/ExportWindow     Export-/Speichern-Dialog (auch "Schnellspeichern": exportiert volle Qualität und ersetzt das Original ohne Nachfrage): Ziel (Discord-Stufe / volle Qualität), Fortschritt, Rausziehen, Kopieren, Original ersetzen / Kopie / Speichern unter
  Editor/EditorView.Overlays.cs  Zeichen-Werkzeuge: Objekte einfügen/ziehen/drehen, Eigenschaften-Leiste, Ebenen-Liste, Stift, Rechtsklick-Menü
  Editor/OverlayVisuals   Zeichnet Objekte für Vorschau und Export (PNG), ColorWheel = Farbkreis
  Editor/TrackPlayer      NAudio: Spuren gemischt abspielen (an/aus, Lautstärke, stumme Stellen)
  Editor/TrackRowViewModel  Spur-Kopf (Farbstreifen, Name, Haken, Lautstärke); Namen und Farben global in settings.json
                          (TrackNames, TrackColors; Standardfarben in AppSettings.Palette)
  ObsSetup/               ObsInstall (OBS finden, Version, starten/schließen, Autostart-Verknüpfung, Mikros per NAudio, Discord/Spotify erkennen), ObsSetupWindow (Assistent)
  Views/SettingsView      Glas-Design: links Bereiche (Allgemein, Export, Tonspuren, Design, OBS, Programm) als Glas-Tafel (`GlassNavItem`, gewählt = Akzent + Strich), rechts nur der gewählte Bereich (blendet ein), Karten = `GlassCard`; Logo im Hintergrund wie in der Bibliothek.
                          Inhalt: Ordner (+ Unterordner an/aus), Player-Farben, Discord, Export-Ordner, Tonspuren (Name, Farbe, standardmäßig an, +/–), Design (Farbverlauf + Akzentfarbe), Updates, FFmpeg/GPU, Credits ganz unten ("Credits to Yippie for the Logo and the Name", Wortlaut von Kev)
  SingleInstance          Clippy läuft nur einmal: zweiter Start holt das offene Fenster nach vorne (Mutex + EventWaitHandle) und beendet sich
  AppUpdater, ShellFiles, Dialogs, FolderPicker
installer/                      Inno-Setup-Skript (Clippy.iss), Assistent-Bilder, Test-Skript für den Workflow
tests/ClipManager.Core.Tests/   xUnit-Tests für Core
.github/workflows/build.yml     Windows-Build, Tests, FFmpeg dazu, Artifact, Release auf main
```

Grundregel: Alles, was sich ohne Fenster testen lässt, gehört nach `ClipManager.Core` und bekommt Tests.

## Bauen und Testen

- Tests: `dotnet test tests/ClipManager.Core.Tests` (geht unter Linux und Windows).
- Die WPF-App baut nur mit dem Windows-Desktop-SDK. Ubuntus `dotnet-sdk-8.0` (Source-Build) hat es **nicht**,
  deshalb in Cloud-Containern nur Core + Tests bauen. Die App wird vom GitHub-Workflow auf `windows-latest` gebaut.
  Jede Änderung an XAML/WPF also per PR pushen und den Build abwarten.
- `EnableWindowsTargeting` ist gesetzt, hilft aber nur mit Microsofts SDK.
- Klicktests macht Kev mit dem Artifact oder dem Update-Knopf. Bitte nach UI-Änderungen um Screenshots bitten.

## Versionen, Releases, Updates

- Version = `0.<GitHub-Laufnummer>.0`, gesetzt im Workflow (`APP_VERSION`). Lokal gebaut ist es `0.0.0`.
- Jeder Push auf `main` erstellt ein Release `v0.N.0` mit `ClipManager-win-x64.zip` (Programm + `ffmpeg/`) und `Clippy-Setup.exe` (Installer, gleicher Inhalt).
- PR-Builds werden Beta-Vorabversionen (`v0.N.0-beta`, InformationalVersion `…-beta`, Anzeige „0.N.0 Beta“).
- Das Programm fragt beim Start `releases/latest` ab (mit Beta an: `releases`, höchste Version inkl. Beta). Ist eine neuere Version da, erscheint links unten
  "Update auf …". Ablauf: ZIP nach `%TEMP%\ClipManagerUpdate` laden, entpacken, `update.cmd` starten,
  Programm beenden; das Skript wartet, kopiert per robocopy über den Programmordner und startet neu.
- Voraussetzung: Repository ist öffentlich (sonst braucht die API einen Token) und der Programmordner ist beschreibbar
  (installierte Versionen aktualisieren sich stattdessen über `Clippy-Setup.exe`, siehe „Installer“).
- Die API erlaubt ohne Anmeldung nur 60 Abfragen/Stunde pro Internet-Anschluss (bei Kev schon mal aufgebraucht, 30.11.2026).
  Antwortet sie nicht, nimmt `UpdateChecker` den Feed `releases.atom` der normalen Seite (Beta = Tag endet auf `-beta`,
  Download-Adresse nach Muster, nur die letzten ~10 Versionen). Klappt beides nicht, zeigen Einstellungen/Changelog den Grund (`LastError`).
- Andere/ältere Version: Einstellungen → Programm → „Andere Version …“ (Liste aus `UpdateChecker.InstallChoices`, Beta nur mit Beta an),
  installiert über denselben Weg wie ein Update (`MainWindow.InstallUpdateAsync(release, chosenVersion: true)`). Vor dem Wechsel auf
  eine ältere Version wird `settings.json` nach `settings.vor-versionswechsel.json` gesichert (ältere Versionen lassen unbekannte
  Einstellungen beim Speichern weg); `SettingsStore.Load` ergänzt fehlende Einträge daraus (`FillMissing`) und löscht die Sicherung,
  sobald die Version alle kennt (Kev, 11.12.2026).

## Daten auf dem Rechner des Nutzers

| Was | Wo |
| --- | --- |
| Einstellungen (auch Fenstergröße, Vorschau-Lautstärke, Design, Beta an/aus, zuletzt gestartete Version) | `%AppData%\ClipManager\settings.json` |
| Favoriten, Clip-Infos, Schnitte (Tabelle `edits`), eigene Namen (`display_names`), Kategorien (`categories`, `clip_categories`), angeschaute Clips (`seen`), versteckte Clips (`hidden`) | `%AppData%\ClipManager\library.db` |
| Eingefügte Bilder für Objekte (Kopie, Name = Prüfsumme) | `%AppData%\ClipManager\Objekt-Bilder\` |
| Stand der OBS-Spielaufnahme (vom Skript `spiel-erfassung.lua`) | `%AppData%\ClipManager\obs-spiel.txt` |
| Vorschaubilder, Filmstreifen | `%LocalAppData%\ClipManager\thumbs\` (oder eigener Ordner `CacheFolder`) |
| Tonspuren als WAV (Cache, 3 Tage seit letzter Nutzung, höchstens `AudioCacheMaxGb`, Standard 5 GB) | `%LocalAppData%\ClipManager\audio\` (oder eigener Ordner `CacheFolder`) |
| Zwischen-Exporte (2 Tage) | `%TEMP%\ClipManager\Export\` |
| Fehler-Log | `%LocalAppData%\ClipManager\log.txt` |
| Exporte (Standard) | `Videos\Clip Manager Exporte` |

## Kevs OBS-Setup (Referenz für Tests und Spuren-Namen)

- Clip-Ordner: `F:\OBS Clips`, Format Hybrid MP4, NVIDIA NVENC H.264, CQP 20, P5, Replay-Puffer mit Hotkey.
- Spuren: **1** alles gemischt, **2** Spiel (Spielaufnahme mit "Audio erfassen"), **3** Mikro, **4** Discord, **5** Spotify.
- Spur 1 ist der Mix. Im Editor/Export sollen standardmäßig die Einzelspuren (2–5) genutzt werden, Spur 1 nur,
  wenn es keine Einzelspuren gibt, sonst ist alles doppelt.

## Fahrplan

| Etappe | Inhalt | Status |
| --- | --- | --- |
| 1 | Grundgerüst, Einstellungen, FFmpeg- und GPU-Erkennung | fertig (PR #1) |
| 2 | Bibliothek: Kacheln, Vorschaubilder, Dauer, Favoriten, Seiten, Suche/Sortierung, Umbenennen/Kopie/Löschen, Ordner-Überwachung | fertig (PR #2) |
| – | Update-Knopf, Releases, diese Übergabe-Datei | fertig (in PR #2) |
| 3 | Editor Teil 1: Player, Zeitleiste mit Vorschaubildern, Anfang/Ende kürzen, Stellen in der Mitte rausschneiden, Tastenkürzel | fertig (PR #4, Fixes in PR #5) |
| 4 | Export: Discord-Stufen, Bitrate-Rechnung, GPU-Encoder, Fortschritt, fertigen Clip per Drag-and-Drop aus dem Programm ziehen, "Speichern unter" | fertig (PR #6, #7) |
| 5 | Editor Teil 2: Audiospuren einzeln (Lautstärke, stumm, stumme Bereiche), Vorschau hört genau, was exportiert wird; Speichern (ersetzen/Kopie) | fertig (PR #8); Schneiden per Ziehen + Spur-Namen in den Einstellungen in PR #9 |
| 6 | Feinschliff: Hover-Vorschau auf Kacheln, Design, Fehlerfälle | teilweise (PR #13: Clippy-Name/Icon, Editor im Hauptfenster, Vollbild, Hover-Vorschau, eigene Namen, Filter geschnitten, Unterordner an/aus, Griffe an Rändern) |
| – | Runde 24.11.: Fenstergröße merken, Lautstärke global, Seiten = Spalten × 5 Reihen, Seite eingeben, Clip wechseln (Strg+Pfeile), Stern im Editor, eigene Kategorien + Mehrfachauswahl (lange halten + ziehen), Design mit Farbverlauf, Export mit Video-Vorschau | fertig (PR #15–#20) |
| 7 | Für andere: Installer, Ersteinrichtung, ggf. Code-Signatur | Installer (PR „Installer“), OBS-Assistent (#57) fertig; Code-Signatur offen |

### Etappe 3/5: Editor (Plan)

- Video im Player stumm abspielen (mpv per `libmpv` oder LibVLCSharp), Audiospuren separat (NAudio) synchron dazu mischen.
  Alternative, falls Sync zu fummelig: Spuren per FFmpeg als WAV in einen Cache extrahieren und mit NAudio abspielen.
- Bearbeitung als Datenmodell speichern (z.B. JSON in der DB): Liste behaltener Bereiche (`[start, end]`),
  pro Spur Lautstärke, stumm, Liste stummer Bereiche. Original nie anfassen.
- "Als Kopie speichern" = Export in voller Qualität als neue Datei neben dem Original.

### Etappe 4: Export-Logik (Plan)

Videobitrate aus Zielgröße, mit 5 % Puffer für den Container:

```
Videobitrate [kbit/s] = Zielgröße [MB] * 8192 * 0,95 / Dauer [s] - Audiobitrate [kbit/s]
```

Beispiel: 30 s, 10 MB, Audio 128 kbit/s → ca. 2.460 kbit/s Video.

Auflösung automatisch anpassen (Startwerte, mit echten Clips nachjustieren):

| Videobitrate | Auflösung | FPS |
| --- | --- | --- |
| ab ca. 8.000 kbit/s | Original (z.B. 1440p) | Original |
| ab ca. 4.000 kbit/s | 1080p | Original |
| ab ca. 2.000 kbit/s | 720p | max. 60 |
| ab ca. 1.000 kbit/s | 720p | 30 |
| darunter | 480p + Hinweis "Clip kürzen" | 30 |

- Encoder: `h264_nvenc` / `h264_amf` / `libx264`, je nach `FfmpegProbe`-Ergebnis. Zwei Durchgänge bzw. VBV-Grenzen, damit die Größe stimmt.
- Nach dem Export echte Dateigröße prüfen; zu groß → mit ~5–8 % weniger Bitrate wiederholen.
- Audio: aktive Spuren mit Lautstärken und stummen Bereichen per `amix`/`volume`-Filter zu einer Spur mischen, AAC 128 kbit/s (bei sehr knappem Limit 96).
- Schnitte mit `trim`/`atrim` + `concat` im Filtergraph.
- Exporte landen im Export-Ordner (wird von der Bibliothek ausgeblendet). "Volle Qualität" landet als "(Kopie)" neben dem Original.
- Umgesetzt (PR #6): GPU-Export schlägt fehl → automatisch einmal mit CPU. Tonspuren vorerst nach Standardregel
  (`ExportPlanner.DefaultAudioTracks`), Auswahl pro Spur kommt mit Etappe 5. Kopieren-Knopf legt die Datei in die
  Zwischenablage (in Discord Strg+V).

## Arbeitsweise

- Pro Etappe ein Branch und ein PR mit deutscher Beschreibung. Kev mergt selbst.
- Jede PR-Beschreibung bekommt einen Abschnitt `## Changelog` mit 1–5 kurzen Stichpunkten für Nutzer (Deutsch, ohne Fachchinesisch).
  Der Text erscheint im Programm unter „Was ist neu“. Nach dem Build Kev sagen: Beta ist da (Update-Knopf, wenn Beta an), testen, dann mergen.
- Vor dem Push: `dotnet test tests/ClipManager.Core.Tests`. Danach den Windows-Build im PR abwarten und Fehler selbst beheben.
- Keine Tests abschalten, um grün zu werden.
- Plan-Dokument mit allen Hintergründen: https://claude.ai/artifact/1vdhpZmk1wUYrr7aWvDRom (nur für Kev sichtbar).
