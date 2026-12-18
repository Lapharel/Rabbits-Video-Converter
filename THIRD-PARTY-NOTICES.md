# Third-Party Notices

## FFmpeg / FFprobe

Rabbit’s Video Converter ships unmodified FFmpeg and FFprobe executables in the `ffmpeg` folder.
They are separate programs that RVC starts as child processes; RVC does not link against FFmpeg libraries.

- Project: https://ffmpeg.org
- Build used: BtbN FFmpeg-Builds, win64 **GPL** variant – https://github.com/BtbN/FFmpeg-Builds
  (the exact version is written to `ffmpeg\VERSION.txt` during the build)
- License: GNU General Public License v3 or later (GPL build including libx264 and libx265).
  The full license text is in `ffmpeg\FFMPEG-LICENSE.txt`.
- Corresponding source code: the source of every BtbN build is available via the build scripts and
  tagged sources at https://github.com/BtbN/FFmpeg-Builds and https://git.ffmpeg.org/ffmpeg.git.
  On request the source code matching the distributed binaries can be provided.

FFmpeg is a trademark of Fabrice Bellard, originator of the FFmpeg project.

## x264 / x265 (included in the FFmpeg GPL build)

- x264 – https://www.videolan.org/developers/x264.html – GPL v2 or later
- x265 – https://www.x265.org – GPL v2 or later

## .NET runtime

The self-contained build includes the .NET 8 runtime (MIT license) – https://github.com/dotnet/runtime

## Hardware encoder SDKs

AMD AMF, NVIDIA NVENC and Intel oneVPL/Quick Sync are used through FFmpeg and the installed GPU drivers.
