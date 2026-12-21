namespace RVC.Core;

/// <summary>What the output file will look like – used for the UI comparison, the command and the verification.</summary>
public sealed class OutputPlan
{
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Scale { get; set; }
    public bool PadToEven { get; set; }
    /// <summary>0 = keep source timing (no CFR enforcement).</summary>
    public double Fps { get; set; }
    public string FpsExpr { get; set; } = "";
    public VideoCodecChoice Codec { get; set; }
    public EncoderFamily Encoder { get; set; }
    public string EncoderName { get; set; } = "";
    public ContainerChoice Container { get; set; }
    public AudioChoice Audio { get; set; }
    public int AudioTracks { get; set; }
    public bool FrameGeneration { get; set; }

    public string Extension => Container switch
    {
        ContainerChoice.Mov => ".mov",
        ContainerChoice.Mkv => ".mkv",
        _ => ".mp4"
    };

    public string MuxerName => Container switch
    {
        ContainerChoice.Mov => "mov",
        ContainerChoice.Mkv => "matroska",
        _ => "mp4"
    };

    public string ExpectedCodecName => Codec switch
    {
        VideoCodecChoice.H264 => "h264",
        VideoCodecChoice.H265 => "hevc",
        _ => "prores"
    };

    public string Summary =>
        $"{Width}×{Height} · {Presets.CodecDisplay(Codec)} · " +
        (Fps > 0 ? $"{Fmt.Fps(Fps)} fps CFR" : L.T("Original-Timing", "original timing")) +
        $" · {Extension.TrimStart('.').ToUpperInvariant()}" +
        (AudioTracks > 0 && Audio != AudioChoice.None ? $" · {AudioTracks}× {AudioText}" : L.T(" · ohne Audio", " · no audio")) +
        (FrameGeneration ? " · Frame Generation" : "");

    private string AudioText => Audio switch { AudioChoice.Aac => "AAC", AudioChoice.Pcm => "PCM", AudioChoice.Copy => L.T("Audio (Kopie)", "audio (copy)"), _ => "" };
}

public static class CommandBuilder
{
    /// <summary>Selects the encoder family according to preference and availability. Auto prefers AMF (RX 9070 XT), then NVENC, then Quick Sync.</summary>
    public static EncoderFamily ChooseEncoder(ConversionSettings s, EncoderCapabilities caps)
    {
        if (s.Codec is VideoCodecChoice.ProRes422LT or VideoCodecChoice.ProRes422HQ) return EncoderFamily.Cpu;
        switch (s.Encoder)
        {
            case EncoderPreference.Cpu: return EncoderFamily.Cpu;
            case EncoderPreference.Amf when caps.Has(EncoderFamily.Amf, s.Codec): return EncoderFamily.Amf;
            case EncoderPreference.Nvenc when caps.Has(EncoderFamily.Nvenc, s.Codec): return EncoderFamily.Nvenc;
            case EncoderPreference.Qsv when caps.Has(EncoderFamily.Qsv, s.Codec): return EncoderFamily.Qsv;
        }
        foreach (var f in new[] { EncoderFamily.Amf, EncoderFamily.Nvenc, EncoderFamily.Qsv })
            if (caps.Has(f, s.Codec)) return f;
        return EncoderFamily.Cpu;
    }

    public static OutputPlan Plan(VideoInfo info, ConversionSettings s, EncoderFamily encoder)
    {
        var v = info.Video ?? throw new InvalidOperationException(L.T("Datei enthält keinen Videostream.", "File contains no video stream."));
        var plan = new OutputPlan
        {
            Codec = s.Codec,
            Encoder = encoder,
            Container = s.Container,
            Audio = info.Audio.Count == 0 ? AudioChoice.None : s.Audio,
        };
        plan.AudioTracks = plan.Audio == AudioChoice.None ? 0 : info.Audio.Count;
        plan.EncoderName = EncoderName(s.Codec, encoder);

        var (w, h) = v.DisplaySize;
        if (s.TargetHeight > 0 && s.TargetHeight < h)
        {
            int nh = s.TargetHeight / 2 * 2;
            int nw = (int)Math.Round(w * (double)nh / h / 2) * 2;
            w = nw; h = nh; plan.Scale = true;
        }
        if (w % 2 != 0 || h % 2 != 0)
        {
            plan.PadToEven = true;
            w += w % 2; h += h % 2;
        }
        plan.Width = w;
        plan.Height = h;

        if (s.TargetFps > 0) plan.Fps = s.TargetFps;
        else if (s.TargetFps == 0) plan.Fps = Presets.ResolveOriginalFps(info);
        else plan.Fps = 0;
        plan.FpsExpr = plan.Fps > 0 ? Presets.FpsExpr(plan.Fps) : "";
        plan.FrameGeneration = s.FrameGeneration && plan.Fps > 0;
        return plan;
    }

    public static string EncoderName(VideoCodecChoice c, EncoderFamily f) => (c, f) switch
    {
        (VideoCodecChoice.ProRes422LT or VideoCodecChoice.ProRes422HQ, _) => "prores_ks",
        (VideoCodecChoice.H264, EncoderFamily.Amf) => "h264_amf",
        (VideoCodecChoice.H264, EncoderFamily.Nvenc) => "h264_nvenc",
        (VideoCodecChoice.H264, EncoderFamily.Qsv) => "h264_qsv",
        (VideoCodecChoice.H264, _) => "libx264",
        (VideoCodecChoice.H265, EncoderFamily.Amf) => "hevc_amf",
        (VideoCodecChoice.H265, EncoderFamily.Nvenc) => "hevc_nvenc",
        (VideoCodecChoice.H265, EncoderFamily.Qsv) => "hevc_qsv",
        _ => "libx265",
    };

    public static List<string> BuildArgs(VideoInfo info, ConversionSettings s, OutputPlan plan, string outputPath)
    {
        var v = info.Video!;
        var a = new List<string>
        {
            "-hide_banner", "-nostdin", "-n", "-v", "error",
            "-progress", "pipe:1", "-nostats",
            // regenerate missing timestamps on input
            "-fflags", "+genpts+discardcorrupt",
            "-i", info.Path,
            "-map", "0:" + v.Index,
        };
        if (plan.AudioTracks > 0) a.AddRange(new[] { "-map", "0:a?" });
        a.AddRange(new[] { "-map_metadata", "0", "-map_chapters", "-1", "-sn", "-dn" });

        // ---------------- video filters
        var filters = new List<string>();
        if (plan.Scale) filters.Add($"scale={plan.Width}:{plan.Height}:flags=lanczos");
        if (plan.PadToEven) filters.Add("pad=ceil(iw/2)*2:ceil(ih/2)*2");
        // fps filter = duplicates/drops whole frames onto an even time grid → CFR, no interpolation/blending
        if (plan.FrameGeneration)
        {
            // 1) drop frames without new content (recorder duplicates), 2) motion-compensated interpolation onto the
            // target grid: real frames on the grid are copied unchanged, only gaps are synthesized; scene cuts are not blended.
            filters.Add(HitchAnalyzer.DecimateFilter);
            filters.Add($"minterpolate=fps={plan.FpsExpr}:mi_mode=mci:mc_mode=aobmc:me_mode=bidir:me=epzs:vsbmc=1:scd=fdiff:scd_threshold=10");
        }
        else if (plan.Fps > 0) filters.Add($"fps={plan.FpsExpr}:round=near");
        filters.Add(plan.Codec switch
        {
            VideoCodecChoice.ProRes422LT or VideoCodecChoice.ProRes422HQ => "format=yuv422p10le",
            _ when plan.Encoder == EncoderFamily.Qsv => "format=nv12",
            _ => "format=yuv420p"
        });
        a.AddRange(new[] { "-vf", string.Join(",", filters) });

        if (plan.Fps > 0) a.AddRange(new[] { "-fps_mode", "cfr", "-r", plan.FpsExpr });
        else a.AddRange(new[] { "-fps_mode", "passthrough" });

        // ---------------- video encoder
        int q = s.Quality;
        string I(int x) => x.ToString(FfTools.Inv);
        a.AddRange(new[] { "-c:v", plan.EncoderName });
        switch (plan.EncoderName)
        {
            case "libx264":
                a.AddRange(new[] { "-preset", s.CpuPreset, "-crf", I(q), "-profile:v", "high", "-x264-params", "rc-lookahead=30" });
                break;
            case "libx265":
                a.AddRange(new[] { "-preset", s.CpuPreset, "-crf", I(q), "-tag:v", "hvc1", "-x265-params", "log-level=error" });
                break;
            case "h264_amf":
                a.AddRange(new[] { "-usage", "transcoding", "-quality", "quality", "-rc", "cqp", "-qp_i", I(Math.Max(0, q - 1)), "-qp_p", I(q + 1), "-profile:v", "high" });
                break;
            case "hevc_amf":
                a.AddRange(new[] { "-usage", "transcoding", "-quality", "quality", "-rc", "cqp", "-qp_i", I(Math.Max(0, q - 1)), "-qp_p", I(q + 1), "-tag:v", "hvc1" });
                break;
            case "h264_nvenc":
                a.AddRange(new[] { "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", I(q), "-b:v", "0", "-profile:v", "high" });
                break;
            case "hevc_nvenc":
                a.AddRange(new[] { "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", I(q), "-b:v", "0", "-tag:v", "hvc1" });
                break;
            case "h264_qsv":
                a.AddRange(new[] { "-preset", "slower", "-global_quality", I(q + 2), "-profile:v", "high" });
                break;
            case "hevc_qsv":
                a.AddRange(new[] { "-preset", "slower", "-global_quality", I(q + 2), "-tag:v", "hvc1" });
                break;
            case "prores_ks":
                a.AddRange(new[] { "-profile:v", plan.Codec == VideoCodecChoice.ProRes422HQ ? "3" : "1", "-vendor", "apl0" });
                break;
        }
        if (plan.Codec is VideoCodecChoice.H264 or VideoCodecChoice.H265)
        {
            double gopFps = plan.Fps > 0 ? plan.Fps : Math.Max(1, info.EffectiveFps);
            a.AddRange(new[] { "-g", I(Math.Max(1, (int)Math.Round(gopFps * s.GopSeconds))) });
        }

        // ---------------- audio
        switch (plan.AudioTracks > 0 ? plan.Audio : AudioChoice.None)
        {
            case AudioChoice.Aac:
                a.AddRange(new[] { "-c:a", "aac", "-b:a", I(s.AudioBitrateK) + "k", "-ar", "48000", "-af", "aresample=async=1:first_pts=0" });
                break;
            case AudioChoice.Pcm:
                a.AddRange(new[] { "-c:a", "pcm_s16le", "-ar", "48000", "-af", "aresample=async=1:first_pts=0" });
                break;
            case AudioChoice.Copy:
                a.AddRange(new[] { "-c:a", "copy" });
                break;
            default:
                a.Add("-an");
                break;
        }

        // ---------------- muxing
        a.AddRange(new[] { "-max_muxing_queue_size", "4096", "-avoid_negative_ts", "make_zero" });
        if (plan.Container is ContainerChoice.Mp4 or ContainerChoice.Mov) a.AddRange(new[] { "-movflags", "+faststart" });
        a.AddRange(new[] { "-metadata", "encoder_tool=Rabbit's Video Converter " + AppPaths.Version });
        a.AddRange(new[] { "-f", plan.MuxerName, outputPath });
        return a;
    }
}
