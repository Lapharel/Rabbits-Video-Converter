# Rabbit’s Video Converter (RVC) v1.1.0

🇩🇪 [Deutsche Anleitung](README.de.md)

A lightweight Windows video converter with Explorer integration – built to turn gameplay recordings with a **variable frame rate (VFR)** into edit-friendly **constant frame rate (CFR)** files for Adobe Premiere Pro.

- C# / WPF / .NET 8, self-contained (no .NET installation required)
- FFmpeg/FFprobe bundled – no Python, no cloud service, works fully offline
- No background process: RVC only runs while one of its windows is open
- User interface in English and German (follows the Windows language, switchable in the settings)

## Features

| Area | Details |
|---|---|
| Context menu | “Rabbit’s Video Converter” → Convert here – Premiere Ready (60 FPS) / (30 FPS), Convert to…, Custom Settings, Analyze Video. Registered for 20 video formats (MP4, MOV, MKV, AVI, WEBM, M4V, WMV, FLV, TS, MTS, M2TS, MPG, …). A multi-selection is merged into one queue (named pipe). |
| Analysis | FFprobe (container, codecs, resolution, SAR/DAR, bitrates, duration) **plus a measurement of every frame timestamp**: real average frame rate, median/min/max/σ of frame intervals, share of irregular intervals → VFR/CFR. Detects non-monotonic DTS, duplicate/missing PTS, gaps and decoding errors (quick check of 5–10 s, full check on demand). Warnings for Premiere Pro issues (VFR, MKV/WEBM, Opus, AV1/VP9, 10-bit/4:2:2 H.264, audio/video length mismatch, …). |
| Presets | Premiere Ready 30 / 60 / Original FPS (H.264, MP4, CFR), ProRes 422 LT, ProRes 422 HQ, H.264 High Quality, H.265 Small File, Custom |
| Premiere Ready | `fps` filter (frames are only duplicated/dropped → **no interpolation**), `-fps_mode cfr`, freshly generated timestamps, original resolution and aspect ratio, original duration, all audio tracks (AAC 320 kbit/s, 48 kHz, `aresample async`), 1-second GOP for smooth scrubbing, `+faststart` |
| Smooth – Frame Generation | Finds hitches (recorder duplicates in a “constant” 60 fps file as well as timestamp gaps) and reports real fps, 1 % low, smoothness, number/severity of hitches and a timeline. Smoothing removes duplicate frames and fills the gaps with motion-compensated frames (`mpdecimate` + `minterpolate` MCI/AOBMC, bidirectional). Real frames are copied unchanged, scene cuts are not blended; output is 60 fps CFR with the original duration and audio. The result is verified (smoothness before → after). |
| Encoders | Automatic detection **with a functional test**: AMD AMF → NVIDIA NVENC → Intel Quick Sync → CPU (libx264/libx265). If a GPU encoder fails, the job is retried on the CPU automatically. |
| Output | Source folder or custom folder, last used folder is remembered, file name suffix (`_PremiereReady_CFR60`, `_ProResHQ`, …), **never overwrites** (writes to `*.rvc-part`, renames when done; conflicts get “(2)”), optionally opens the output folder |
| Quality assurance | Every output is verified with FFprobe: codec, resolution, frame rate (nominal + measured), CFR, duration (± max(0.5 s, 1 %)), number of audio tracks |
| UI | Dark mode (anthracite + violet), drag & drop, queue with source ↔ output comparison, per-file and total progress, remaining time, speed (× realtime, fps), cancel, log, Windows notification. Quick conversions from the context menu only show a small progress window. |

## Building

**Prerequisites (once):**

```bat
winget install Microsoft.DotNet.SDK.8
winget install JRSoftware.InnoSetup
```

**Build:** double-click `build.cmd` (or `powershell -ExecutionPolicy Bypass -File build.ps1`).

The script
1. publishes `RVC.exe` (Release, win-x64, self-contained, single file),
2. downloads the latest FFmpeg release build (BtbN, GPL, win64) from GitHub and **verifies its SHA-256 checksum**,
3. runs the tests including the regression test (about 2–3 min; skip with `-SkipTests`),
4. creates `artifacts\RVC-1.1.0-portable.zip` and `artifacts\RVC-1.1.0-Setup.exe`.

Use your own FFmpeg build: `build.ps1 -FfmpegZip C:\path\ffmpeg-…-win64-gpl.zip`

**GitHub Actions:** `.github/workflows/build.yml` builds the installer and the portable ZIP on `windows-latest` for every push to `main` (artifact “RVC-release”). Pushing a tag such as `v1.1.0` also publishes a GitHub release.

**Development:** open `RVC.sln` in Visual Studio 2022 (“.NET desktop development” workload) and set `RVC.App` as the startup project. For debug runs, place FFmpeg in `src\RVC.App\bin\Debug\net8.0-windows\win-x64\ffmpeg\`, set `RVC_FFMPEG_DIR`, or have FFmpeg on your PATH.

## Installing & uninstalling

- The installer installs **per user** to `%LOCALAPPDATA%\Programs\RVC` (no admin rights, no UAC prompt).
- Context menu: `HKCU\Software\Classes\SystemFileAssociations\<.ext>\shell\RabbitsVideoConverter` (optional in setup).
- Uninstalling removes the program, the registry entries (via `RVC.exe --unregister` **and** directly in the uninstaller) and settings/logs (`%APPDATA%\RVC`, `%LOCALAPPDATA%\RVC`).
- Portable: unzip, then run `RVC.exe --register` (or use “Register context menu” in the main window).

**Windows 11:** classic registry menus appear under “Show more options” (Shift + F10). An entry in the new compact menu requires a signed MSIX package with a COM shell extension – intentionally not part of v1.1.0 (no certificate, no DLL loaded into Explorer).

## Command line

```
RVC.exe [files…]                           main window (also drag & drop onto the exe)
RVC.exe --quick premiere60|premiere30|smooth60 <f>  quick conversion next to the source
RVC.exe --convert-to <f>                   choose format and destination
RVC.exe --custom <f>                       main window with the Custom preset
RVC.exe --analyze <f>                      analysis window
RVC.exe --register | --unregister [--silent]
```

## Regression test

`tests/RVC.Tests` generates a recording that matches the original problem case (3440×1440, H.264, nominal 60 fps, ~29.4 fps average, VFR, 66 s, AAC) and checks:

- detection: resolution, codec, nominal vs. measured frame rate, VFR, duration, warning, decoding;
- “Premiere Ready 60” → 60.000 fps CFR with 0 % irregular intervals, 3440×1440, duration and audio preserved, source unchanged, no temporary files left.

It also covers 30 fps, original FPS, ProRes LT/HQ, H.265, H.264 HQ, Custom, odd resolutions, Opus/MKV, GPU failure → CPU fallback, cancelling and non-destructive file naming.

Test your own file: `dotnet run --project tests\RVC.Tests -c Release -- "D:\Recordings\problem.mp4"`

## Memory & performance

One file at a time; timestamp analysis is streamed (≈ 8 bytes per frame); FFmpeg optionally runs at below-normal priority; x264 lookahead is limited. Typically < 1 GB RAM at 3440×1440.

## Project layout

```
RVC.sln
src/RVC.Core      analysis, presets, FFmpeg commands, conversion, verification, registry, settings (net8.0)
src/RVC.App       WPF UI: main, quick, analysis and "Convert to…" windows (net8.0-windows)
tests/RVC.Tests   test runner incl. VFR regression test (no external packages)
installer/RVC.iss Inno Setup script
build.ps1/.cmd    release build
```

## Frame generation – notes

Motion-compensated interpolation runs on the CPU and is single-threaded in FFmpeg: at 3440×1440 expect roughly 5–10 output frames per second. Very fast motion or particle effects can show slight warping in generated frames – real frames are never altered.

## License

RVC is released under the MIT license (see `LICENSE`). FFmpeg is shipped as a separate program and only invoked as a child process; it is licensed under the GPL v3 (BtbN GPL build including x264/x265) – see `THIRD-PARTY-NOTICES.md`.

© 2026 Rabbit DoesStuff – Raphael Busse

## Support

If RVC saves you time, you can support its development: [PayPal ♥](https://www.paypal.com/paypalme/raphaelbusse)
