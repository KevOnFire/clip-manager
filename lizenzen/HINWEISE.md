# Was unter welcher Lizenz steht

Clippy ist von Kev (KevOnFire), https://github.com/KevOnFire/clip-manager, und steht unter der PolyForm Noncommercial License 1.0.0. Der Text liegt im Quellcode als `LICENSE`, im Programmordner als `LICENSE.txt`. Das gilt für alles in diesem Projekt außer den Teilen hier unten.

## Teile von Clippy mit anderer Lizenz

| Teil | Lizenz |
| --- | --- |
| Aufnahme-Programm (`src/ClippyRekorder`, `tests/ClippyRekorder.Tests`, im Programm der Ordner `rekorder`) | GPL-2.0-only, Text in `src/ClippyRekorder/LICENSE` bzw. `rekorder/LICENSE`. Eigenes Programm, benutzt den Kern von OBS Studio, Teile nach einer Vorlage von BobKabo |
| OBS-Skripte (`obs/*.lua`) | GPL-2.0-or-later (gleicher Text), weil sie in OBS laufen |

Für diese Teile gilt nur die GPL, die Einschränkung „nicht kommerziell“ also nicht.

## Logo und Name

Logo und Name „Clippy“ sind von Yippie. Diese Lizenz gibt keine Rechte daran.

## Fremde Teile

Sie gehören ihren Urhebern und behalten ihre eigene Lizenz.

| Teil | Urheber | Lizenz |
| --- | --- | --- |
| FFmpeg (Ordner `ffmpeg`, unveränderter Build von https://github.com/BtbN/FFmpeg-Builds) | FFmpeg-Entwickler, https://ffmpeg.org | GPL-3.0-or-later. Eigenständige Programme, Clippy startet sie nur |
| OBS Studio samt Bibliotheken (Ordner `rekorder`) | OBS Project | GPL-2.0-or-later, siehe `rekorder/LIESMICH.txt` |
| SoundTouch.Net | Olaf Woudenberg, Olli Parviainen, https://github.com/owoudenberg/soundtouch.net | LGPL-2.1-or-later, `LGPL-2.1.txt` |
| NAudio, NAudio.Vst3 | Mark Heath & Contributors | MIT |
| WPF-UI | Leszek Pomianowski and WPF UI Contributors | MIT |
| .NET, WPF, Microsoft.Data.Sqlite | .NET Foundation and Contributors | MIT |
| ONNX Runtime | Microsoft Corporation | MIT |
| DirectML | Microsoft Corporation | Lizenz von Microsoft, https://www.nuget.org/packages/Microsoft.AI.DirectML |
| SQLitePCLRaw | SourceGear | Apache-2.0 (Text in `Ki/LICENSE-VitTrack.txt`) |
| SQLite | | gemeinfrei |
| VitTrack (`Ki/vittrack.onnx`) | OpenCV Zoo | Apache-2.0, `Ki/LICENSE-VitTrack.txt` |
| SAM 2.1 (nur auf Wunsch geladen) | Meta, ONNX-Fassung von square-zero-labs | Apache-2.0 |
| Schriften Pacifico und Anton | The Pacifico Project Authors, The Anton Project Authors | SIL Open Font License 1.1, `OFL-1.1.txt` |
| Schriften für Texte im Video (`src/ClipManager/Fonts`): Anton, Archivo Black, Audiowide, Bangers, Bebas Neue, Black Ops One, Bowlby One SC, Bungee, Caveat Brush, Creepster, Lilita One, Michroma, Nosifer, Pacifico, Press Start 2P, Righteous, Rubik Mono One, Russo One, Silkscreen, Titan One, VT323; dazu Fredoka, Inter, Montserrat, Oswald und Teko, auf einen Schnitt verkleinert und deshalb in „Clippy …“ umbenannt | stehen je Schrift in `schriften/…-OFL.txt` | SIL Open Font License 1.1 |
| Schriften Luckiest Guy und Permanent Marker | Astigmatic, Font Diner | Apache-2.0, `schriften/…-LICENSE.txt` |
| „Sneaky Snitch“ (`Assets/snitch.mp3`) | Kevin MacLeod (incompetech.com) | CC BY 4.0, http://creativecommons.org/licenses/by/4.0/ |
| Bild `Assets/soggy.jpg` | nicht von Kev, Urheber nicht bekannt | keine Rechte daran durch diese Lizenz |

SoundTouch.Net darf man austauschen und anpassen: Der Quellcode von Clippy liegt offen, damit lässt es sich mit einer eigenen Fassung neu bauen. Dafür und für die Fehlersuche daran ist auch das Zurückentwickeln (Reverse Engineering) erlaubt.

## MIT-Lizenz

Copyright (c) Mark Heath 2026 (NAudio) · Copyright (C) 2021-2024 Leszek Pomianowski and WPF UI Contributors · Copyright (c) .NET Foundation and Contributors · Copyright (c) Microsoft Corporation (ONNX Runtime)

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the
following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial
portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT
LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO
EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE
USE OR OTHER DEALINGS IN THE SOFTWARE.
