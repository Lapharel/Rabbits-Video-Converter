using System.Text.Json;

namespace RVC.Core;

public sealed class EncoderCapabilities
{
    public bool Libx264 { get; set; }
    public bool Libx265 { get; set; }
    public bool ProRes { get; set; }
    public bool H264Amf { get; set; }
    public bool HevcAmf { get; set; }
    public bool H264Nvenc { get; set; }
    public bool HevcNvenc { get; set; }
    public bool H264Qsv { get; set; }
    public bool HevcQsv { get; set; }
    public string FfmpegVersion { get; set; } = "";
    public string CacheKey { get; set; } = "";
    public DateTime DetectedUtc { get; set; }

    public bool Has(EncoderFamily f, VideoCodecChoice c) => (f, c) switch
    {
        (EncoderFamily.Cpu, VideoCodecChoice.H264) => Libx264,
        (EncoderFamily.Cpu, VideoCodecChoice.H265) => Libx265,
        (EncoderFamily.Cpu, _) => ProRes,
        (EncoderFamily.Amf, VideoCodecChoice.H264) => H264Amf,
        (EncoderFamily.Amf, VideoCodecChoice.H265) => HevcAmf,
        (EncoderFamily.Nvenc, VideoCodecChoice.H264) => H264Nvenc,
        (EncoderFamily.Nvenc, VideoCodecChoice.H265) => HevcNvenc,
        (EncoderFamily.Qsv, VideoCodecChoice.H264) => H264Qsv,
        (EncoderFamily.Qsv, VideoCodecChoice.H265) => HevcQsv,
        _ => false
    };

    public IEnumerable<EncoderFamily> HardwareFamilies()
    {
        if (H264Amf || HevcAmf) yield return EncoderFamily.Amf;
        if (H264Nvenc || HevcNvenc) yield return EncoderFamily.Nvenc;
        if (H264Qsv || HevcQsv) yield return EncoderFamily.Qsv;
    }

    public string Summary
    {
        get
        {
            var hw = HardwareFamilies().Select(Presets.EncoderDisplay).ToList();
            return hw.Count > 0 ? string.Join(" · ", hw) + " · CPU" : L.T("CPU (keine GPU-Encoder)", "CPU (no GPU encoders)");
        }
    }

    /// <summary>Capabilities assuming only CPU encoders (used if detection fails).</summary>
    public static EncoderCapabilities CpuOnly() => new() { Libx264 = true, Libx265 = true, ProRes = true };
}

public static class EncoderDetector
{
    private static EncoderCapabilities? _cached;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static string CacheFile => Path.Combine(AppPaths.LocalDataDir, "encoders.json");

    public static async Task<EncoderCapabilities> DetectAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cached != null && !forceRefresh) return _cached;

            string ffmpeg = FfTools.FfmpegPath;
            var fi = new FileInfo(ffmpeg);
            string key = $"{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";

            if (!forceRefresh)
            {
                try
                {
                    if (File.Exists(CacheFile))
                    {
                        var cached = JsonSerializer.Deserialize<EncoderCapabilities>(await File.ReadAllTextAsync(CacheFile, ct).ConfigureAwait(false));
                        if (cached != null && cached.CacheKey == key && DateTime.UtcNow - cached.DetectedUtc < TimeSpan.FromDays(14))
                            return _cached = cached;
                    }
                }
                catch { /* ignore broken cache */ }
            }

            var caps = new EncoderCapabilities { CacheKey = key, DetectedUtc = DateTime.UtcNow };

            var ver = await FfTools.RunAsync(ffmpeg, new[] { "-hide_banner", "-version" }, ct).ConfigureAwait(false);
            caps.FfmpegVersion = ver.StdOut.Split('\n').FirstOrDefault()?.Trim() ?? "";

            var list = await FfTools.RunAsync(ffmpeg, new[] { "-hide_banner", "-encoders" }, ct).ConfigureAwait(false);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in list.StdOut.Split('\n'))
            {
                var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[0].Length == 6) names.Add(parts[1]);
            }

            caps.Libx264 = names.Contains("libx264");
            caps.Libx265 = names.Contains("libx265");
            caps.ProRes = names.Contains("prores_ks");

            // Listed ≠ usable: the encoder must actually open on this machine (driver/GPU present).
            caps.H264Amf = names.Contains("h264_amf") && await ProbeAsync(ffmpeg, "h264_amf", ct).ConfigureAwait(false);
            caps.HevcAmf = names.Contains("hevc_amf") && await ProbeAsync(ffmpeg, "hevc_amf", ct).ConfigureAwait(false);
            caps.H264Nvenc = names.Contains("h264_nvenc") && await ProbeAsync(ffmpeg, "h264_nvenc", ct).ConfigureAwait(false);
            caps.HevcNvenc = names.Contains("hevc_nvenc") && await ProbeAsync(ffmpeg, "hevc_nvenc", ct).ConfigureAwait(false);
            caps.H264Qsv = names.Contains("h264_qsv") && await ProbeAsync(ffmpeg, "h264_qsv", ct).ConfigureAwait(false);
            caps.HevcQsv = names.Contains("hevc_qsv") && await ProbeAsync(ffmpeg, "hevc_qsv", ct).ConfigureAwait(false);

            try
            {
                Directory.CreateDirectory(AppPaths.LocalDataDir);
                await File.WriteAllTextAsync(CacheFile, JsonSerializer.Serialize(caps), ct).ConfigureAwait(false);
            }
            catch { /* cache is optional */ }

            Logger.Info(L.T($"Encoder erkannt: {caps.Summary} ({caps.FfmpegVersion})", $"Encoders detected: {caps.Summary} ({caps.FfmpegVersion})"));
            return _cached = caps;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<bool> ProbeAsync(string ffmpeg, string encoder, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var r = await FfTools.RunAsync(ffmpeg, new[]
            {
                "-hide_banner", "-nostdin", "-v", "error",
                "-f", "lavfi", "-i", "color=c=black:s=1280x720:r=30",
                "-frames:v", "5", "-pix_fmt", encoder.EndsWith("_qsv") ? "nv12" : "yuv420p",
                "-c:v", encoder, "-f", "null", "-"
            }, cts.Token).ConfigureAwait(false);
            return r.ExitCode == 0 && !r.Cancelled;
        }
        catch
        {
            return false;
        }
    }

    public static void ResetCache()
    {
        _cached = null;
        try { if (File.Exists(CacheFile)) File.Delete(CacheFile); } catch { }
    }
}
