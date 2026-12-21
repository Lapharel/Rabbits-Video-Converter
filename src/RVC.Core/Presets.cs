namespace RVC.Core;

public enum PresetId
{
    PremiereReady60,
    PremiereReady30,
    PremiereReadyOriginal,
    SmoothFrameGen60,
    ProRes422LT,
    ProRes422HQ,
    H264HighQuality,
    H265SmallFile,
    Custom
}

public enum VideoCodecChoice { H264, H265, ProRes422LT, ProRes422HQ }
public enum EncoderPreference { Auto, Amf, Nvenc, Qsv, Cpu }
public enum EncoderFamily { Cpu, Amf, Nvenc, Qsv }
public enum AudioChoice { Aac, Pcm, Copy, None }
public enum ContainerChoice { Mp4, Mov, Mkv }

public sealed class ConversionSettings
{
    public PresetId Preset { get; set; } = PresetId.PremiereReady60;
    public VideoCodecChoice Codec { get; set; } = VideoCodecChoice.H264;
    public ContainerChoice Container { get; set; } = ContainerChoice.Mp4;

    /// <summary>&gt;0 = fixed CFR target, 0 = original frame rate as CFR, -1 = keep source timing (Custom only).</summary>
    public double TargetFps { get; set; } = 60;

    /// <summary>CRF-like quality value (lower = better). Mapped onto the hardware encoders.</summary>
    public int Quality { get; set; } = 17;
    public string CpuPreset { get; set; } = "medium";

    public AudioChoice Audio { get; set; } = AudioChoice.Aac;
    public int AudioBitrateK { get; set; } = 320;

    /// <summary>0 = original height. Only downscaling is applied.</summary>
    public int TargetHeight { get; set; }

    public EncoderPreference Encoder { get; set; } = EncoderPreference.Auto;
    public bool AllowCpuFallback { get; set; } = true;

    /// <summary>GOP length in seconds (short GOPs scrub better in editing software).</summary>
    public double GopSeconds { get; set; } = 1;

    /// <summary>Removes duplicate frames and fills stutter gaps with motion-compensated frames (no change to real frames).</summary>
    public bool FrameGeneration { get; set; }

    public string Suffix { get; set; } = "_PremiereReady_CFR60";

    public ConversionSettings Clone() => (ConversionSettings)MemberwiseClone();
}

public sealed record PresetDescriptor(PresetId Id, string Name, string Description, string CliName);

public static class Presets
{
    private static IReadOnlyList<PresetDescriptor>? _all;

    /// <summary>All presets (texts in the UI language; built on first use).</summary>
    public static IReadOnlyList<PresetDescriptor> All => _all ??= new[]
    {
        new PresetDescriptor(PresetId.PremiereReady60, "Premiere Ready – 60 FPS CFR", L.T("H.264/MP4, konstante 60 fps, neue Zeitstempel, Originalauflösung", "H.264/MP4, constant 60 fps, new timestamps, original resolution"), "premiere60"),
        new PresetDescriptor(PresetId.PremiereReady30, "Premiere Ready – 30 FPS CFR", L.T("H.264/MP4, konstante 30 fps, neue Zeitstempel, Originalauflösung", "H.264/MP4, constant 30 fps, new timestamps, original resolution"), "premiere30"),
        new PresetDescriptor(PresetId.PremiereReadyOriginal, "Premiere Ready – Original FPS CFR", L.T("H.264/MP4, konstante Original-Framerate (nominal)", "H.264/MP4, constant original (nominal) frame rate"), "premiere-original"),
        new PresetDescriptor(PresetId.SmoothFrameGen60, L.T("Smooth – Frame Generation 60 FPS", "Smooth – Frame Generation 60 FPS"), L.T("Findet Ruckler und erzeugt fehlende Frames per Bewegungsschätzung – H.264/MP4, 60 fps CFR", "Finds hitches and generates missing frames via motion estimation – H.264/MP4, 60 fps CFR"), "smooth60"),
        new PresetDescriptor(PresetId.ProRes422LT, "ProRes 422 LT", L.T("Schnittformat, MOV, 10 Bit 4:2:2, PCM-Audio", "Editing codec, MOV, 10-bit 4:2:2, PCM audio"), "prores-lt"),
        new PresetDescriptor(PresetId.ProRes422HQ, "ProRes 422 HQ", L.T("Mastering-Qualität, MOV, 10 Bit 4:2:2, PCM-Audio", "Mastering quality, MOV, 10-bit 4:2:2, PCM audio"), "prores-hq"),
        new PresetDescriptor(PresetId.H264HighQuality, "H.264 High Quality", L.T("MP4, sehr hohe Qualität, CFR", "MP4, very high quality, CFR"), "h264-hq"),
        new PresetDescriptor(PresetId.H265SmallFile, "H.265 Small File", L.T("MP4, kleine Datei, gute Qualität", "MP4, small file, good quality"), "h265-small"),
        new PresetDescriptor(PresetId.Custom, "Custom", L.T("Eigene Einstellungen", "Your own settings"), "custom"),
    };

    public static PresetDescriptor Get(PresetId id) => All.First(p => p.Id == id);

    public static PresetId? FromCli(string s)
    {
        var p = All.FirstOrDefault(x => string.Equals(x.CliName, s, StringComparison.OrdinalIgnoreCase));
        return p?.Id;
    }

    /// <summary>Creates the settings of a preset. For <see cref="PresetId.Custom"/> the given template is used.</summary>
    public static ConversionSettings Create(PresetId id, ConversionSettings? customTemplate = null)
    {
        var s = new ConversionSettings { Preset = id };
        switch (id)
        {
            case PresetId.PremiereReady60:
                s.TargetFps = 60; s.Quality = 17; s.Suffix = "_PremiereReady_CFR60";
                break;
            case PresetId.PremiereReady30:
                s.TargetFps = 30; s.Quality = 17; s.Suffix = "_PremiereReady_CFR30";
                break;
            case PresetId.PremiereReadyOriginal:
                s.TargetFps = 0; s.Quality = 17; s.Suffix = "_PremiereReady";
                break;
            case PresetId.SmoothFrameGen60:
                s.TargetFps = 60; s.Quality = 17; s.FrameGeneration = true; s.Suffix = "_Smooth60";
                break;
            case PresetId.ProRes422LT:
                s.Codec = VideoCodecChoice.ProRes422LT; s.Container = ContainerChoice.Mov; s.Audio = AudioChoice.Pcm;
                s.TargetFps = 0; s.Suffix = "_ProResLT"; s.Encoder = EncoderPreference.Cpu;
                break;
            case PresetId.ProRes422HQ:
                s.Codec = VideoCodecChoice.ProRes422HQ; s.Container = ContainerChoice.Mov; s.Audio = AudioChoice.Pcm;
                s.TargetFps = 0; s.Suffix = "_ProResHQ"; s.Encoder = EncoderPreference.Cpu;
                break;
            case PresetId.H264HighQuality:
                s.TargetFps = 0; s.Quality = 15; s.CpuPreset = "slow"; s.Suffix = "_H264HQ";
                break;
            case PresetId.H265SmallFile:
                s.Codec = VideoCodecChoice.H265; s.TargetFps = 0; s.Quality = 26; s.AudioBitrateK = 192; s.GopSeconds = 2;
                s.Suffix = "_H265";
                break;
            case PresetId.Custom:
                s = (customTemplate ?? new ConversionSettings { TargetFps = 0, Suffix = "_RVC" }).Clone();
                s.Preset = PresetId.Custom;
                if (string.IsNullOrWhiteSpace(s.Suffix)) s.Suffix = "_RVC";
                break;
        }
        Normalize(s);
        return s;
    }

    /// <summary>Fixes impossible combinations (e.g. ProRes in MP4).</summary>
    public static void Normalize(ConversionSettings s)
    {
        bool prores = s.Codec is VideoCodecChoice.ProRes422LT or VideoCodecChoice.ProRes422HQ;
        if (prores)
        {
            s.Encoder = EncoderPreference.Cpu;
            if (s.Container == ContainerChoice.Mp4) s.Container = ContainerChoice.Mov;
        }
        if (s.Audio == AudioChoice.Pcm && s.Container == ContainerChoice.Mp4) s.Container = ContainerChoice.Mov;
        s.Quality = Math.Clamp(s.Quality, 0, 51);
        s.AudioBitrateK = Math.Clamp(s.AudioBitrateK, 64, 512);
        if (s.TargetHeight < 0) s.TargetHeight = 0;
        if (s.GopSeconds <= 0) s.GopSeconds = 1;
        if (s.TargetFps <= -1) s.FrameGeneration = false; // needs a CFR target
    }

    private static readonly (double Value, string Expr)[] StandardRates =
    {
        (24000.0 / 1001, "24000/1001"), (24, "24"), (25, "25"), (30000.0 / 1001, "30000/1001"), (30, "30"),
        (48, "48"), (50, "50"), (60000.0 / 1001, "60000/1001"), (60, "60"), (72, "72"), (90, "90"),
        (100, "100"), (120000.0 / 1001, "120000/1001"), (120, "120"), (144, "144"), (165, "165"), (240, "240"),
    };

    /// <summary>
    /// Frame rate used for "Original FPS". For VFR recordings the nominal rate is the rate the game was
    /// recorded at, so it is preferred over the (lower) average.
    /// </summary>
    public static double ResolveOriginalFps(VideoInfo info)
    {
        var v = info.Video;
        double nominal = v?.NominalFps ?? 0;
        double measured = info.Timing?.MeasuredFps ?? v?.MetadataAvgFps ?? 0;
        double baseFps = nominal > 1 && nominal <= 300 ? nominal : measured;
        if (baseFps <= 1) baseFps = 30;
        // nearest standard rate (60 must stay 60, not 59.94)
        var best = StandardRates.MinBy(r => Math.Abs(r.Value - baseFps));
        if (Math.Abs(best.Value - baseFps) / best.Value < 0.01) return best.Value;
        return Math.Round(baseFps, 3);
    }

    /// <summary>FFmpeg expression for a frame rate (exact NTSC rationals).</summary>
    public static string FpsExpr(double fps)
    {
        foreach (var (value, expr) in StandardRates)
            if (Math.Abs(value - fps) < 0.0005) return expr;
        return fps.ToString("0.###", FfTools.Inv);
    }

    public static string CodecDisplay(VideoCodecChoice c) => c switch
    {
        VideoCodecChoice.H264 => "H.264",
        VideoCodecChoice.H265 => "H.265",
        VideoCodecChoice.ProRes422LT => "ProRes 422 LT",
        VideoCodecChoice.ProRes422HQ => "ProRes 422 HQ",
        _ => c.ToString()
    };

    public static string EncoderDisplay(EncoderFamily f) => f switch
    {
        EncoderFamily.Amf => "AMD AMF",
        EncoderFamily.Nvenc => "NVIDIA NVENC",
        EncoderFamily.Qsv => "Intel Quick Sync",
        _ => "CPU"
    };
}
