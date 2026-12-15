<p align="center">
  <img src="docs/clippy-logo.png" alt="Clippy Logo" width="200" />
</p>

<h1 align="center">Clippy</h1>

<p align="center">
  OBS-Clips anschauen, schneiden und so exportieren, dass sie unter das Discord-Upload-Limit passen.<br />
  Windows-Programm, komplett auf Deutsch.
</p>

https://github.com/user-attachments/assets/8d4500fe-e0c5-4a80-b141-20b9b651ac55

## Was Clippy kann

- **Bibliothek:** alle Clips aus einem oder mehreren Ordnern als Kacheln, mit Vorschau beim Drüberfahren, Favoriten, eigenen Kategorien, Suche und Filtern
- **Schneiden:** Anfang und Ende kürzen, Stellen in der Mitte rausschneiden, mit Zeitleiste und Vorschaubildern
- **Tonspuren einzeln:** jede Spur an/aus, Lautstärke, Stellen stumm schalten oder leiser/lauter machen (mit sanftem Übergang)
- **Export für Discord:** Größe passend zu ohne Nitro / Nitro Basic / Nitro, Auflösung wird automatisch angepasst, Export über die Grafikkarte (NVIDIA/AMD)
- **Drag & Drop:** fertigen Clip direkt aus dem Programm in Discord ziehen oder kopieren und mit Strg+V einfügen
- **Speichern:** Original ersetzen, als Kopie oder unter neuem Namen speichern
- **Design:** eigenes Farbverlauf-Design, Vollbild-Player
- **Updates direkt im Programm**

## Programm herunterladen

1. Rechts auf **Releases** klicken und beim neuesten Release **Clippy-Setup.exe** herunterladen.
2. Starten. Windows fragt beim ersten Mal evtl. nach ("Windows hat den PC geschützt"): **Weitere Informationen → Trotzdem ausführen**.
3. Im Assistenten wählen: nur für dich oder für alle Benutzer, Zielordner, Desktop-Symbol und Startmenü-Eintrag.

Neue Versionen installierst du danach direkt im Programm: unten erscheint **Update auf …**. Entfernen geht wie bei jedem Programm über Windows-Einstellungen → Apps.

**Ohne Installer:** `ClipManager-win-x64.zip` herunterladen, entpacken (nicht nach "Programme") und `ClipManager.exe` starten. Der Ordner `ffmpeg` muss daneben liegen bleiben.

> Die Datei heißt aus technischen Gründen weiter `ClipManager.exe`, damit der Update-Knopf in älteren Versionen funktioniert.

## OBS-Empfehlung

- Aufnahmeformat **Hybrid MP4** (ab OBS 30) oder **MKV**, Replay-Puffer mit Hotkey.
- Spuren getrennt aufnehmen, z.B. 1 = alles gemischt, 2 = Spiel, 3 = Mikro, 4 = Discord, 5 = Musik. Dann lässt sich in Clippy jede Spur einzeln bearbeiten.

## Stand

| Etappe | Inhalt | Status |
| --- | --- | --- |
| 1 | Grundgerüst, Einstellungen, FFmpeg- und GPU-Erkennung | fertig |
| 2 | Bibliothek mit Kacheln, Vorschaubildern, Favoriten | fertig |
| 3 | Editor: kürzen, Mitte rausschneiden | fertig |
| 4 | Export fürs Discord-Limit, Drag-and-Drop | fertig |
| 5 | Audiospuren einzeln bearbeiten | fertig |
| 6 | Feinschliff (Design, Kategorien, Vollbild …) | großteils fertig |
| 7 | Installer und Ersteinrichtung für andere | Installer und OBS-Einrichtung fertig |

## Credits

Credits to Yippie for the Logo and the Name.

"Sneaky Snitch" Kevin MacLeod (incompetech.com), Licensed under Creative Commons: By Attribution 4.0 License, http://creativecommons.org/licenses/by/4.0/

Untertitel: [Whisper](https://github.com/openai/whisper) von OpenAI (MIT) über [whisper.cpp](https://github.com/ggml-org/whisper.cpp) und [Whisper.net](https://github.com/sandrohanea/whisper.net) (MIT), für Deutsch [whisper-large-v3-turbo-german](https://huggingface.co/primeline/whisper-large-v3-turbo-german) von primeline (Apache 2.0, ggml-Fassung von [cstr](https://huggingface.co/cstr/whisper-large-v3-turbo-german-ggml)), Stimmen-Erkennung [WeSpeaker](https://github.com/wenet-e2e/wespeaker) ResNet34 (Apache 2.0) und [pyannote segmentation-3.0](https://huggingface.co/pyannote/segmentation-3.0) (MIT), beide als ONNX-Fassung von [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx). Schriften von [Google Fonts](https://fonts.google.com) unter SIL Open Font License 1.1 bzw. Apache 2.0 (Lizenztexte in `src/ClipManager/Fonts/Lizenzen`).

## Für Entwickler

Ausführliche Übergabe für Agents und Entwickler: [CLAUDE.md](CLAUDE.md).

- C# / .NET 10, WPF mit [WPF-UI](https://github.com/lepoco/wpfui), FFmpeg als externes Programm.
- `src/ClipManager.Core`: Logik ohne Oberfläche (läuft auch unter Linux, hat Tests).
- `src/ClipManager`: WPF-Oberfläche (nur Windows).
- Tests: `dotnet test tests/ClipManager.Core.Tests`
