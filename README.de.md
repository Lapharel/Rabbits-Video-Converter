# Rabbit’s Video Converter (RVC) v1.1.0

🇬🇧 [English README](README.md)

Schlanker Windows-Videokonverter mit Explorer-Integration – vor allem, um Gameplay-Aufnahmen mit **variabler Framerate (VFR)** in schnitttaugliche **CFR**-Dateien für Adobe Premiere Pro umzuwandeln.

- C# / WPF / .NET 8, self-contained (kein .NET auf dem Ziel-PC nötig)
- FFmpeg/FFprobe werden mitgeliefert, keine Python-Abhängigkeit, kein Cloud-Dienst, offline
- Kein Hintergrundprozess: RVC läuft nur, solange ein Fenster offen ist
- Oberfläche auf Deutsch und Englisch (automatisch nach Windows-Sprache, umschaltbar)

## Funktionen

| Bereich | Umsetzung |
|---|---|
| Kontextmenü | „Rabbit’s Video Converter“ → Convert here – Premiere Ready (60 FPS) / (30 FPS), Convert to…, Custom Settings, Analyze Video. Für 20 Videoformate (MP4, MOV, MKV, AVI, WEBM, M4V, WMV, FLV, TS, MTS, M2TS, MPG, …). Mehrfachauswahl wird zu einer Warteschlange zusammengeführt (Named Pipe). |
| Analyse | FFprobe (Container, Codecs, Auflösung, SAR/DAR, Bitraten, Dauer) **plus Messung jedes Frame-Zeitstempels**: echte Ø-Framerate, Median/Min/Max/σ der Frame-Abstände, Anteil unregelmäßiger Abstände → VFR/CFR. Erkennt nicht monotone DTS, doppelte/fehlende PTS, Lücken, Decodierfehler (Kurzprüfung 5–10 s, vollständig auf Knopfdruck). Warnungen für Premiere (VFR, MKV/WEBM, Opus, AV1/VP9, H.264 10 Bit/4:2:2, Audio/Video-Längen …). |
| Presets | Premiere Ready 30 / 60 / Original FPS (H.264, MP4, CFR), ProRes 422 LT, ProRes 422 HQ, H.264 High Quality, H.265 Small File, Custom |
| Premiere Ready | `fps`-Filter (Frames werden nur dupliziert/verworfen → **keine Interpolation**), `-fps_mode cfr`, neu erzeugte Zeitstempel, Originalauflösung/-seitenverhältnis, Originaldauer, alle Audiospuren (AAC 320 kbit/s, 48 kHz, `aresample async`), 1-s-GOP für flüssiges Scrubbing, `+faststart` |
| Smooth – Frame Generation | Findet Ruckler (Duplikate des Aufnahmeprogramms in einer „konstanten“ 60-fps-Datei ebenso wie Zeitstempel-Lücken) und zeigt echte fps, 1 % Low, Laufruhe, Anzahl/Stärke der Ruckler und eine Zeitleiste. Beim Glätten werden doppelte Frames entfernt und die Lücken mit bewegungskompensierten Frames gefüllt (`mpdecimate` + `minterpolate` MCI/AOBMC, bidirektional). Echte Frames bleiben unverändert, Szenenwechsel werden nicht verschmiert; Ausgabe 60 fps CFR mit Originaldauer und Audio. Das Ergebnis wird geprüft (Laufruhe vorher → nachher). |
| Encoder | Automatische Erkennung **und Funktionstest**: AMD AMF → NVIDIA NVENC → Intel Quick Sync → CPU (libx264/libx265). Schlägt der GPU-Encoder fehl, wird automatisch mit der CPU wiederholt. |
| Ausgabe | Quellordner oder eigener Zielordner, zuletzt verwendeter Ordner wird gemerkt, Suffix (`_PremiereReady_CFR60`, `_ProResHQ`, …), **nie überschreiben** (Schreiben in `*.rvc-part`, danach Umbenennen; Konflikte → „(2)“), optional Ordner öffnen |
| QS | Jede Ausgabe wird mit FFprobe geprüft: Codec, Auflösung, Framerate (nominal + gemessen), CFR, Dauer (±max(0,5 s; 1 %)), Anzahl Audiospuren |
| UI | Dark Mode (Anthrazit + Violett), Drag & Drop, Warteschlange mit Original ↔ Ausgabe-Vergleich, Fortschritt pro Datei + gesamt, Restzeit, Geschwindigkeit (×Echtzeit, fps), Abbrechen, Log, Windows-Benachrichtigung. Kontextmenü-Schnellkonvertierung öffnet nur ein kleines Fortschrittsfenster. |

## Bauen

**Voraussetzungen (einmalig):**

```bat
winget install Microsoft.DotNet.SDK.8
winget install JRSoftware.InnoSetup
```

**Build:** Doppelklick auf `build.cmd` (oder `powershell -ExecutionPolicy Bypass -File build.ps1`).

Das Skript
1. veröffentlicht `RVC.exe` (Release, win-x64, self-contained, single-file),
2. lädt das aktuelle FFmpeg-Release-Build (BtbN, GPL, win64) von GitHub und **prüft die SHA256-Prüfsumme**,
3. führt die Tests aus (inkl. Regressionstest, ca. 2–3 min; überspringen mit `-SkipTests`),
4. erzeugt `artifacts\RVC-1.1.0-portable.zip` und `artifacts\RVC-1.1.0-Setup.exe`.

Eigenes FFmpeg verwenden: `build.ps1 -FfmpegZip C:\pfad\ffmpeg-…-win64-gpl.zip`

**Alternativ in der Cloud:** Projekt in ein GitHub-Repository pushen – `.github/workflows/build.yml` baut Installer und ZIP automatisch auf `windows-latest` (Artefakt „RVC-release“, bei Tag `v1.1.0` auch als GitHub-Release).

**Entwicklung:** `RVC.sln` in Visual Studio 2022 (Workload „.NET-Desktopentwicklung“) öffnen, `RVC.App` als Startprojekt. Für Debug-Läufe FFmpeg in `src\RVC.App\bin\Debug\net8.0-windows\win-x64\ffmpeg\` legen oder `RVC_FFMPEG_DIR` setzen bzw. FFmpeg im PATH haben.

## Installation & Deinstallation

- Installer installiert **pro Benutzer** nach `%LOCALAPPDATA%\Programs\RVC` (keine Adminrechte/UAC).
- Kontextmenü: `HKCU\Software\Classes\SystemFileAssociations\<.ext>\shell\RabbitsVideoConverter` (abwählbar im Setup).
- Deinstallation entfernt Programm, Registry-Einträge (über `RVC.exe --unregister` **und** zusätzlich direkt im Uninstaller) sowie Einstellungen/Logs (`%APPDATA%\RVC`, `%LOCALAPPDATA%\RVC`).
- Portable Variante: ZIP entpacken, `RVC.exe --register` (bzw. Button „Kontextmenü registrieren“ im Hauptfenster).

**Windows 11:** Klassische Registry-Menüs erscheinen unter „Weitere Optionen anzeigen“ (Umschalt + F10). Ein Eintrag direkt im neuen, verkürzten Menü erfordert ein signiertes MSIX-Paket mit COM-Shell-Erweiterung – bewusst nicht Teil von v1.1.0 (kein Zertifikat, keine Hintergrund-DLL im Explorer).

## Kommandozeile

```
RVC.exe [dateien…]                         Hauptfenster (auch Drag & Drop auf die exe)
RVC.exe --quick premiere60|premiere30|smooth60 <f>  Schnellkonvertierung neben dem Original
RVC.exe --convert-to <f>                   Format + Ziel wählen
RVC.exe --custom <f>                       Hauptfenster mit Custom-Preset
RVC.exe --analyze <f>                      Analysefenster
RVC.exe --register | --unregister [--silent]
```

## Regressionstest

`tests/RVC.Tests` erzeugt eine Aufnahme, die dem Problemfall entspricht (3440×1440, H.264, nominal 60 fps, Ø ≈ 29,4 fps, VFR, 66 s, AAC), und prüft: Erkennung (Auflösung, Codec, nominal/gemessen, VFR, Dauer, Warnung, Decodierung), Konvertierung „Premiere Ready 60“ → 60,000 fps CFR, 0 % unregelmäßige Abstände, 3440×1440, Dauer erhalten, Audio erhalten, Original unverändert, keine Temp-Dateien. Dazu: 30 fps, Original-FPS, ProRes LT/HQ, H.265, H.264 HQ, Custom, ungerade Auflösung, Opus/MKV, GPU-Fehler → CPU-Fallback, Abbrechen, Dateinamen ohne Überschreiben.

Eigene Datei testen: `dotnet run --project tests\RVC.Tests -c Release -- "D:\Aufnahmen\problem.mp4"`

## Speicher & Leistung

Eine Datei nach der anderen; Zeitstempelanalyse wird gestreamt (≈ 8 Byte/Frame); FFmpeg läuft optional mit niedriger Priorität; x264-Lookahead begrenzt. Bei 3440×1440 typischerweise < 1 GB RAM.

## Projektstruktur

```
RVC.sln
src/RVC.Core      Analyse, Presets, FFmpeg-Befehle, Konvertierung, Verifikation, Registry, Einstellungen (net8.0)
src/RVC.App       WPF-Oberfläche: Haupt-, Schnell-, Analyse-, Convert-to-Fenster (net8.0-windows)
tests/RVC.Tests   Testläufer inkl. VFR-Regressionstest (ohne externe Pakete)
installer/RVC.iss Inno-Setup-Skript
build.ps1/.cmd    Release-Build
```

## Frame Generation – Hinweise

Die bewegungskompensierte Interpolation läuft in FFmpeg auf der CPU und nur auf einem Kern: Bei 3440×1440 sind etwa 5–10 erzeugte Frames pro Sekunde realistisch. Sehr schnelle Bewegungen oder Partikeleffekte können in erzeugten Frames leicht verzerrt wirken – echte Frames werden nie verändert.

## Lizenz

RVC: MIT (siehe `LICENSE`). FFmpeg wird als eigenständiges Programm mitgeliefert und nur als separater Prozess aufgerufen; es steht unter GPL v3 (BtbN-GPL-Build inkl. x264/x265) – siehe `THIRD-PARTY-NOTICES.md`.

© 2026 Rabbit DoesStuff – Raphael Busse

## Unterstützen

Wenn dir RVC Zeit spart, kannst du die Entwicklung unterstützen: [PayPal ♥](https://www.paypal.com/paypalme/raphaelbusse)
