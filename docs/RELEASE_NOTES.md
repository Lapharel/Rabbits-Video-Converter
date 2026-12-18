## Rabbit’s Video Converter 1.0.0

First public release.

**Downloads**
- `RVC-1.0.0-Setup.exe` – installer (per user, no admin rights, registers the Explorer context menu)
- `RVC-1.0.0-portable.zip` – portable version (run `RVC.exe --register` to add the context menu)

**Highlights**
- Fixes variable frame rate (VFR) gameplay recordings for Adobe Premiere Pro: Premiere Ready 30 / 60 / Original FPS presets convert to H.264 MP4 with a constant frame rate, regenerated timestamps, original resolution, duration and all audio tracks – no frame interpolation
- Explorer context menu: Convert here (60 / 30 FPS), Convert to…, Custom Settings, Analyze Video – works with multi-selection
- VFR detection from real frame timestamps, timestamp and decoding checks, Premiere Pro compatibility warnings
- Presets: ProRes 422 LT/HQ, H.264 High Quality, H.265 Small File, Custom
- GPU encoding via AMD AMF, NVIDIA NVENC or Intel Quick Sync with automatic CPU fallback
- Every output is verified with FFprobe (frame rate, CFR, resolution, duration, streams); originals are never overwritten
- Dark UI in English and German, drag & drop, queue, progress, ETA, Windows notifications
- FFmpeg bundled, works fully offline

Requires Windows 10 (1809) or Windows 11, x64. On Windows 11 the context menu entry is under “Show more options”.
