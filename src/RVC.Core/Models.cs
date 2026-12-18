using System.Text;

namespace RVC.Core;

public enum WarningLevel { Info, Warning, Critical }

public sealed record AnalysisWarning(WarningLevel Level, string Message);

public sealed class VideoStreamInfo
{
    public int Index { get; set; }
    public string Codec { get; set; } = "";
    public string Profile { get; set; } = "";
    public string PixelFormat { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public string SampleAspectRatio { get; set; } = "";
    public string DisplayAspectRatio { get; set; } = "";
    /// <summary>r_frame_rate – the nominal ("container") frame rate.</summary>
    public double NominalFps { get; set; }
    public string NominalFpsRaw { get; set; } = "";
    /// <summary>avg_frame_rate as written in metadata.</summary>
    public double MetadataAvgFps { get; set; }
    public double TimeBase { get; set; }
    public long BitRate { get; set; }
    public double Duration { get; set; }
    public double StartTime { get; set; }
    public int Rotation { get; set; }
    public string FieldOrder { get; set; } = "";
    public int BitDepth => PixelFormat.Contains("10") ? 10 : PixelFormat.Contains("12") ? 12 : 8;

    /// <summary>Displayed size after rotation metadata is applied.</summary>
    public (int W, int H) DisplaySize => Math.Abs(Rotation) % 180 == 90 ? (Height, Width) : (Width, Height);

    public string AspectText
    {
        get
        {
            if (!string.IsNullOrEmpty(DisplayAspectRatio) && DisplayAspectRatio != "0:1" && DisplayAspectRatio != "N/A")
                return DisplayAspectRatio;
            var (w, h) = DisplaySize;
            if (w <= 0 || h <= 0) return "?";
            int g = Gcd(w, h);
            return $"{w / g}:{h / g}";
        }
    }

    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return a; }
}

public sealed class AudioStreamInfo
{
    public int Index { get; set; }
    public string Codec { get; set; } = "";
    public int Channels { get; set; }
    public string ChannelLayout { get; set; } = "";
    public int SampleRate { get; set; }
    public long BitRate { get; set; }
    public string Language { get; set; } = "";
    public double Duration { get; set; }
}

public sealed class TimingStats
{
    public long FrameCount { get; set; }
    public double FirstPts { get; set; }
    public double LastPts { get; set; }
    public double MeasuredFps { get; set; }
    public double MedianDelta { get; set; }
    public double MinDelta { get; set; }
    public double MaxDelta { get; set; }
    public double StdDevDelta { get; set; }
    /// <summary>Share of frame intervals that deviate noticeably from the median interval.</summary>
    public double IrregularRatio { get; set; }
    public long DuplicatePts { get; set; }
    public long MissingPts { get; set; }
    public long NonMonotonicDts { get; set; }
    public long LargeGaps { get; set; }
    public double MaxGap { get; set; }
    public bool IsVfr { get; set; }
    /// <summary>Nominal (metadata) frame rate does not match the measured one.</summary>
    public bool FpsMismatch { get; set; }
}

public sealed class VideoInfo
{
    public string Path { get; set; } = "";
    public string FileName => System.IO.Path.GetFileName(Path);
    public string ContainerName { get; set; } = "";
    public string Extension => System.IO.Path.GetExtension(Path).TrimStart('.').ToLowerInvariant();
    public long FileSize { get; set; }
    public double Duration { get; set; }
    public double StartTime { get; set; }
    public long BitRate { get; set; }
    public VideoStreamInfo? Video { get; set; }
    public List<AudioStreamInfo> Audio { get; } = new();
    public int SubtitleStreams { get; set; }
    public TimingStats? Timing { get; set; }
    public List<AnalysisWarning> Warnings { get; } = new();
    public bool DecodeChecked { get; set; }
    public double DecodeCheckedSeconds { get; set; }
    public List<string> DecodeErrors { get; } = new();

    public bool IsVfr => Timing?.IsVfr ?? false;
    /// <summary>True when the file should be converted to CFR before editing.</summary>
    public bool NeedsCfr => Timing != null && (Timing.IsVfr || Timing.FpsMismatch || Timing.NonMonotonicDts > 0 || Timing.DuplicatePts > 0);
    public double EffectiveFps => Timing?.MeasuredFps > 0 ? Timing.MeasuredFps : Video?.MetadataAvgFps ?? 0;

    public string ShortSummary
    {
        get
        {
            if (Video == null) return L.T("Kein Videostream", "No video stream");
            var (w, h) = Video.DisplaySize;
            var sb = new StringBuilder();
            sb.Append($"{w}×{h} · {Fmt.CodecName(Video.Codec)}");
            if (Timing != null)
            {
                if (Timing.IsVfr)
                    sb.Append(L.T($" · VFR (nom. {Fmt.Fps(Video.NominalFps)} / Ø {Fmt.Fps(Timing.MeasuredFps)})", $" · VFR (nom. {Fmt.Fps(Video.NominalFps)} / avg {Fmt.Fps(Timing.MeasuredFps)})"));
                else
                    sb.Append($" · {Fmt.Fps(Timing.MeasuredFps)} fps CFR");
            }
            else sb.Append($" · {Fmt.Fps(Video.NominalFps)} fps");
            sb.Append($" · {Extension.ToUpperInvariant()}");
            return sb.ToString();
        }
    }
}

public static class Fmt
{
    public static string Fps(double f) =>
        f <= 0 ? "?" : Math.Abs(f - Math.Round(f)) < 0.005 ? Math.Round(f).ToString("0", FfTools.Inv) : f.ToString("0.##", FfTools.Inv);

    public static string Size(long bytes)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return v.ToString(i == 0 ? "0" : "0.##", FfTools.Inv) + " " + u[i];
    }

    public static string Bitrate(long bps) =>
        bps <= 0 ? "?" : bps >= 1_000_000 ? (bps / 1_000_000.0).ToString("0.##", FfTools.Inv) + " Mbit/s" : (bps / 1000.0).ToString("0", FfTools.Inv) + " kbit/s";

    public static string Duration(double sec)
    {
        if (double.IsNaN(sec) || sec < 0) return "?";
        var t = TimeSpan.FromSeconds(sec);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.ff", FfTools.Inv) : t.ToString(@"m\:ss\.ff", FfTools.Inv);
    }

    public static string Eta(TimeSpan? t) =>
        t == null ? "–" : t.Value.TotalHours >= 1 ? t.Value.ToString(@"h\:mm\:ss", FfTools.Inv) : t.Value.ToString(@"mm\:ss", FfTools.Inv);

    public static string CodecName(string c) => c switch
    {
        "h264" => "H.264",
        "hevc" => "H.265",
        "av1" => "AV1",
        "vp9" => "VP9",
        "vp8" => "VP8",
        "prores" => "ProRes",
        "mpeg4" => "MPEG-4",
        "mpeg2video" => "MPEG-2",
        "aac" => "AAC",
        "opus" => "Opus",
        "mp3" => "MP3",
        "ac3" => "AC-3",
        "eac3" => "E-AC-3",
        "flac" => "FLAC",
        "vorbis" => "Vorbis",
        _ when c.StartsWith("pcm_") => "PCM",
        _ => c.ToUpperInvariant()
    };
}
