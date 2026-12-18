using System.Text.Json;

namespace RVC.Core;

public sealed class AnalyzeOptions
{
    /// <summary>Measure real frame timestamps (packet scan). Needed for reliable VFR detection.</summary>
    public bool MeasureTiming { get; set; } = true;
    /// <summary>0 = no decode check, &gt;0 = decode the first N seconds, &lt;0 = decode the whole file.</summary>
    public double DecodeCheckSeconds { get; set; } = 0;
}

public static class VideoAnalyzer
{
    private static readonly string[] EditorFriendlyContainers = { "mp4", "mov", "m4v", "mxf" };

    public static async Task<VideoInfo> AnalyzeAsync(string path, AnalyzeOptions? opt = null,
        CancellationToken ct = default, IProgress<double>? decodeProgress = null)
    {
        opt ??= new AnalyzeOptions();
        if (!File.Exists(path)) throw new FileNotFoundException(L.T("Datei nicht gefunden", "File not found"), path);

        var info = new VideoInfo { Path = path, FileSize = new FileInfo(path).Length };
        var r = await FfTools.RunAsync(FfTools.FfprobePath,
            new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (r.ExitCode != 0 || string.IsNullOrWhiteSpace(r.StdOut))
            throw new InvalidOperationException(L.T("FFprobe konnte die Datei nicht lesen: ", "FFprobe could not read the file: ") + FirstLines(r.StdErr, 3));

        ParseProbeJson(info, r.StdOut);

        if (opt.MeasureTiming && info.Video != null)
            info.Timing = await MeasureTimingAsync(path, info.Video, ct).ConfigureAwait(false);

        if (opt.DecodeCheckSeconds != 0)
            await DecodeCheckAsync(info, opt.DecodeCheckSeconds, ct, decodeProgress).ConfigureAwait(false);

        Evaluate(info);
        return info;
    }

    // ---------------------------------------------------------------- ffprobe JSON

    internal static void ParseProbeJson(VideoInfo info, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("format", out var fmt))
        {
            info.ContainerName = Str(fmt, "format_name");
            info.Duration = Num(fmt, "duration");
            info.StartTime = Num(fmt, "start_time");
            info.BitRate = (long)Num(fmt, "bit_rate", 0);
        }

        if (!root.TryGetProperty("streams", out var streams)) return;
        foreach (var s in streams.EnumerateArray())
        {
            var type = Str(s, "codec_type");
            if (type == "video")
            {
                bool attachedPic = s.TryGetProperty("disposition", out var disp) &&
                                   disp.TryGetProperty("attached_pic", out var ap) && ap.ValueKind == JsonValueKind.Number && ap.GetInt32() == 1;
                if (attachedPic || info.Video != null) continue;
                var v = new VideoStreamInfo
                {
                    Index = (int)Num(s, "index", 0),
                    Codec = Str(s, "codec_name"),
                    Profile = Str(s, "profile"),
                    PixelFormat = Str(s, "pix_fmt"),
                    Width = (int)Num(s, "width", 0),
                    Height = (int)Num(s, "height", 0),
                    SampleAspectRatio = Str(s, "sample_aspect_ratio"),
                    DisplayAspectRatio = Str(s, "display_aspect_ratio"),
                    NominalFpsRaw = Str(s, "r_frame_rate"),
                    NominalFps = FfTools.ParseRate(Str(s, "r_frame_rate")),
                    MetadataAvgFps = FfTools.ParseRate(Str(s, "avg_frame_rate")),
                    TimeBase = FfTools.ParseRate(Str(s, "time_base")),
                    BitRate = (long)Num(s, "bit_rate", 0),
                    Duration = Num(s, "duration"),
                    StartTime = Num(s, "start_time"),
                    FieldOrder = Str(s, "field_order"),
                };
                if (s.TryGetProperty("tags", out var tags) && tags.TryGetProperty("rotate", out var rot))
                    v.Rotation = (int)FfTools.ParseDouble(rot.ToString());
                if (s.TryGetProperty("side_data_list", out var sdl) && sdl.ValueKind == JsonValueKind.Array)
                    foreach (var sd in sdl.EnumerateArray())
                        if (sd.TryGetProperty("rotation", out var r2))
                            v.Rotation = (int)FfTools.ParseDouble(r2.ToString());
                info.Video = v;
            }
            else if (type == "audio")
            {
                var a = new AudioStreamInfo
                {
                    Index = (int)Num(s, "index", 0),
                    Codec = Str(s, "codec_name"),
                    Channels = (int)Num(s, "channels", 0),
                    ChannelLayout = Str(s, "channel_layout"),
                    SampleRate = (int)Num(s, "sample_rate", 0),
                    BitRate = (long)Num(s, "bit_rate", 0),
                    Duration = Num(s, "duration"),
                };
                if (s.TryGetProperty("tags", out var tags) && tags.TryGetProperty("language", out var lang))
                    a.Language = lang.ToString();
                info.Audio.Add(a);
            }
            else if (type == "subtitle") info.SubtitleStreams++;
        }

        if ((double.IsNaN(info.Duration) || info.Duration <= 0) && info.Video != null && info.Video.Duration > 0)
            info.Duration = info.Video.Duration;
        if (info.BitRate <= 0 && info.Duration > 0)
            info.BitRate = (long)(info.FileSize * 8 / info.Duration);
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString()) : "";

    private static double Num(JsonElement e, string name, double fallback = double.NaN)
    {
        if (!e.TryGetProperty(name, out var v)) return fallback;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        var d = FfTools.ParseDouble(v.ToString());
        return double.IsNaN(d) ? fallback : d;
    }

    // ---------------------------------------------------------------- timing / VFR

    /// <summary>
    /// Reads the presentation timestamp of every video packet (no decoding → fast) and
    /// derives the real frame rate and the regularity of the frame intervals.
    /// </summary>
    public static async Task<TimingStats> MeasureTimingAsync(string path, VideoStreamInfo v, CancellationToken ct)
    {
        var pts = new List<double>(4096);
        long missing = 0, nonMono = 0;
        double lastDts = double.NegativeInfinity;

        void OnLine(string line)
        {
            // compact format: pts_time=0.016667|dts_time=0.000000|flags=K__
            double p = double.NaN, d = double.NaN;
            foreach (var part in line.Split('|'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                var key = part.AsSpan(0, eq);
                var val = part[(eq + 1)..];
                if (key.SequenceEqual("pts_time")) p = FfTools.ParseDouble(val);
                else if (key.SequenceEqual("dts_time")) d = FfTools.ParseDouble(val);
            }
            if (double.IsNaN(p)) { missing++; if (!double.IsNaN(d)) p = d; }
            if (!double.IsNaN(d))
            {
                if (d <= lastDts) nonMono++;
                lastDts = d;
            }
            if (!double.IsNaN(p)) pts.Add(p);
        }

        var r = await FfTools.RunAsync(FfTools.FfprobePath, new[]
        {
            "-v", "error", "-select_streams", "v:0",
            "-show_entries", "packet=pts_time,dts_time,flags",
            "-of", "compact=p=0:nk=0", path
        }, ct, onOut: OnLine).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var t = new TimingStats { MissingPts = missing, NonMonotonicDts = nonMono };
        ComputeStats(t, pts, v.TimeBase, v.NominalFps);
        return t;
    }

    /// <summary>Pure statistics part – separated so it can be unit tested.</summary>
    public static void ComputeStats(TimingStats t, List<double> pts, double timeBase, double nominalFps)
    {
        pts.Sort();
        // remove duplicates (identical PTS → broken timestamps)
        long dup = 0;
        var uniq = new List<double>(pts.Count);
        foreach (var p in pts)
        {
            if (uniq.Count > 0 && Math.Abs(p - uniq[^1]) < 1e-7) { dup++; continue; }
            uniq.Add(p);
        }
        t.DuplicatePts = dup;
        t.FrameCount = uniq.Count;
        if (uniq.Count < 2) return;

        t.FirstPts = uniq[0];
        t.LastPts = uniq[^1];
        int n = uniq.Count - 1;
        var deltas = new double[n];
        double sum = 0, min = double.MaxValue, max = 0;
        for (int i = 0; i < n; i++)
        {
            double d = uniq[i + 1] - uniq[i];
            deltas[i] = d; sum += d;
            if (d < min) min = d;
            if (d > max) max = d;
        }
        double mean = sum / n;
        double variance = 0;
        foreach (var d in deltas) variance += (d - mean) * (d - mean);
        var sorted = (double[])deltas.Clone();
        Array.Sort(sorted);
        double median = sorted[n / 2];

        // Tolerance: timestamp rounding of the container (e.g. 1 ms ticks in MKV: 16/17 ms at 60 fps) is not VFR.
        double tick = timeBase > 0 ? timeBase : 0.001;
        double tol = Math.Max(0.2 * median, 1.5 * tick);
        tol = Math.Max(tol, 0.0005);

        long irregular = 0, gaps = 0;
        double maxGap = 0;
        foreach (var d in deltas)
        {
            if (Math.Abs(d - median) > tol) irregular++;
            if (d > Math.Max(4 * median, 0.1)) { gaps++; maxGap = Math.Max(maxGap, d); }
        }

        double span = t.LastPts - t.FirstPts;
        t.MeasuredFps = span > 0 ? n / span : 0;
        t.MedianDelta = median;
        t.MinDelta = min;
        t.MaxDelta = max;
        t.StdDevDelta = Math.Sqrt(variance / n);
        t.IrregularRatio = (double)irregular / n;
        t.LargeGaps = gaps;
        t.MaxGap = maxGap;
        t.IsVfr = t.IrregularRatio > 0.02;
        t.FpsMismatch = nominalFps > 1 && nominalFps < 1000 && t.MeasuredFps > 0 &&
                        Math.Abs(t.MeasuredFps - nominalFps) / nominalFps > 0.03;
    }

    // ---------------------------------------------------------------- decode check

    public static async Task DecodeCheckAsync(VideoInfo info, double seconds, CancellationToken ct, IProgress<double>? progress = null)
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-v", "error", "-progress", "pipe:1", "-nostats" };
        if (seconds > 0) { args.Add("-t"); args.Add(seconds.ToString("0.###", FfTools.Inv)); }
        args.AddRange(new[] { "-i", info.Path });
        if (info.Video != null) { args.Add("-map"); args.Add("0:" + info.Video.Index); }
        args.AddRange(new[] { "-map", "0:a?", "-f", "null", "-" });

        double total = seconds > 0 ? Math.Min(seconds, info.Duration > 0 ? info.Duration : seconds) : info.Duration;
        var errors = new List<string>();
        var r = await FfTools.RunAsync(FfTools.FfmpegPath, args, ct,
            onOut: line =>
            {
                if (progress != null && total > 0 && line.StartsWith("out_time_us=", StringComparison.Ordinal))
                {
                    var us = FfTools.ParseDouble(line[12..]);
                    if (!double.IsNaN(us)) progress.Report(Math.Clamp(us / 1e6 / total, 0, 1));
                }
            },
            onErr: line => { lock (errors) if (errors.Count < 50 && !string.IsNullOrWhiteSpace(line)) errors.Add(line.Trim()); },
            lowPriority: true).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        info.DecodeErrors.Clear();
        info.DecodeErrors.AddRange(errors);
        if (r.ExitCode != 0 && errors.Count == 0) info.DecodeErrors.Add(L.T($"FFmpeg beendet mit Code {r.ExitCode}", $"FFmpeg exited with code {r.ExitCode}"));
        info.DecodeChecked = true;
        info.DecodeCheckedSeconds = seconds > 0 ? total : info.Duration;
        progress?.Report(1);
    }

    // ---------------------------------------------------------------- compatibility warnings

    public static void Evaluate(VideoInfo info)
    {
        var w = info.Warnings;
        w.Clear();
        var v = info.Video;
        if (v == null)
        {
            w.Add(new(WarningLevel.Critical, L.T("Kein Videostream gefunden.", "No video stream found.")));
            return;
        }

        var t = info.Timing;
        if (t != null)
        {
            if (t.IsVfr)
                w.Add(new(WarningLevel.Critical,
                    L.T($"Variable Framerate (VFR): nominal {Fmt.Fps(v.NominalFps)} fps, tatsächlich Ø {Fmt.Fps(t.MeasuredFps)} fps, " +
                    $"{t.IrregularRatio:P0} unregelmäßige Frame-Abstände. Premiere Pro kann Asynchronität, Ruckler oder Speicherfehler verursachen → Premiere-Ready-Konvertierung empfohlen.", $"Variable frame rate (VFR): nominal {Fmt.Fps(v.NominalFps)} fps, actual avg {Fmt.Fps(t.MeasuredFps)} fps, " +
                    $"{t.IrregularRatio:P0} irregular frame intervals. Premiere Pro may show audio drift, stutter or save errors → Premiere Ready conversion recommended.")));
            else if (t.FpsMismatch)
                w.Add(new(WarningLevel.Warning,
                    L.T($"Framerate-Metadaten ({Fmt.Fps(v.NominalFps)} fps) passen nicht zur gemessenen Rate ({Fmt.Fps(t.MeasuredFps)} fps).", $"Frame rate metadata ({Fmt.Fps(v.NominalFps)} fps) does not match the measured rate ({Fmt.Fps(t.MeasuredFps)} fps).")));

            if (t.NonMonotonicDts > 0)
                w.Add(new(WarningLevel.Critical, L.T($"{t.NonMonotonicDts} nicht monoton steigende Decodier-Zeitstempel (DTS).", $"{t.NonMonotonicDts} non-monotonic decoding timestamps (DTS).")));
            if (t.DuplicatePts > 0)
                w.Add(new(WarningLevel.Warning, L.T($"{t.DuplicatePts} doppelte Präsentations-Zeitstempel (PTS).", $"{t.DuplicatePts} duplicate presentation timestamps (PTS).")));
            if (t.MissingPts > 0)
                w.Add(new(WarningLevel.Warning, L.T($"{t.MissingPts} Pakete ohne PTS.", $"{t.MissingPts} packets without PTS.")));
            if (t.LargeGaps > 0)
                w.Add(new(WarningLevel.Warning, L.T($"{t.LargeGaps} Lücken im Video (längste {t.MaxGap:0.###} s) – z. B. eingefrorene Frames bei Aufnahme-Rucklern.", $"{t.LargeGaps} gaps in the video (longest {t.MaxGap:0.###} s) – e.g. frozen frames from recording hitches.")));
        }

        if (Math.Abs(info.StartTime) > 0.5 && !double.IsNaN(info.StartTime))
            w.Add(new(WarningLevel.Info, L.T($"Ungewöhnlicher Startzeitstempel ({info.StartTime:0.###} s).", $"Unusual start timestamp ({info.StartTime:0.###} s).")));

        if (!EditorFriendlyContainers.Contains(info.Extension))
            w.Add(new(WarningLevel.Warning, L.T($"Container .{info.Extension} wird von Premiere Pro nicht oder nur eingeschränkt unterstützt.", $"Container .{info.Extension} is not or only partly supported by Premiere Pro.")));

        switch (v.Codec)
        {
            case "h264" when v.BitDepth > 8 || v.PixelFormat.Contains("422") || v.PixelFormat.Contains("444"):
                w.Add(new(WarningLevel.Warning, L.T($"H.264 mit {v.PixelFormat} ({v.BitDepth} Bit) wird von vielen Schnittprogrammen schlecht dekodiert.", $"H.264 with {v.PixelFormat} ({v.BitDepth}-bit) decodes poorly in many editors.")));
                break;
            case "hevc" when v.BitDepth > 8:
                w.Add(new(WarningLevel.Info, L.T("H.265 10 Bit: hohe Decodierlast beim Schnitt.", "H.265 10-bit: high decoding load while editing.")));
                break;
            case "av1":
            case "vp9":
            case "vp8":
                w.Add(new(WarningLevel.Warning, L.T($"{Fmt.CodecName(v.Codec)} wird von Premiere Pro nicht nativ unterstützt.", $"{Fmt.CodecName(v.Codec)} is not natively supported by Premiere Pro.")));
                break;
        }

        if (v.Width % 2 != 0 || v.Height % 2 != 0)
            w.Add(new(WarningLevel.Info, L.T("Ungerade Auflösung – wird für H.264/H.265 um 1 Pixel aufgefüllt.", "Odd resolution – padded by 1 pixel for H.264/H.265.")));

        if (!string.IsNullOrEmpty(v.FieldOrder) && v.FieldOrder != "progressive" && v.FieldOrder != "unknown")
            w.Add(new(WarningLevel.Info, L.T($"Interlaced-Material ({v.FieldOrder}).", $"Interlaced footage ({v.FieldOrder}).")));

        if (info.Audio.Count == 0)
            w.Add(new(WarningLevel.Info, L.T("Keine Audiospur vorhanden.", "No audio track.")));
        foreach (var a in info.Audio)
        {
            if (a.Codec is "opus" or "vorbis")
                w.Add(new(WarningLevel.Warning, L.T($"Audiocodec {Fmt.CodecName(a.Codec)} wird von Premiere Pro nicht unterstützt.", $"Audio codec {Fmt.CodecName(a.Codec)} is not supported by Premiere Pro.")));
            if (a.Duration > 0 && v.Duration > 0 && Math.Abs(a.Duration - v.Duration) > 0.5)
                w.Add(new(WarningLevel.Warning, L.T($"Audio ({a.Duration:0.##} s) und Video ({v.Duration:0.##} s) sind unterschiedlich lang.", $"Audio ({a.Duration:0.##} s) and video ({v.Duration:0.##} s) differ in length.")));
        }

        if (info.DecodeChecked && info.DecodeErrors.Count > 0)
            w.Add(new(WarningLevel.Critical, L.T($"{info.DecodeErrors.Count} Decodierungsfehler gefunden (z. B.: {info.DecodeErrors[0]}).", $"{info.DecodeErrors.Count} decoding errors found (e.g.: {info.DecodeErrors[0]}).")));
    }

    private static string FirstLines(string s, int n) =>
        string.Join(" | ", s.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(n));
}
