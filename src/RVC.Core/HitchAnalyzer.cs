using System.Text.RegularExpressions;

namespace RVC.Core;

public enum HitchSeverity { Light, Medium, Severe }

/// <summary>One stutter: the time of the last real frame before the gap, the gap length and the frames missing in it.</summary>
public sealed record Hitch(double Time, double Duration, int MissingFrames)
{
    public HitchSeverity Severity => MissingFrames >= 4 ? HitchSeverity.Severe : MissingFrames >= 2 ? HitchSeverity.Medium : HitchSeverity.Light;
}

public sealed class HitchReport
{
    public double TargetFps { get; set; }
    public double Duration { get; set; }
    public long DecodedFrames { get; set; }
    /// <summary>Frames that really show new content (duplicates removed).</summary>
    public long UniqueFrames { get; set; }
    public long DuplicateFrames => Math.Max(0, DecodedFrames - UniqueFrames);
    public long ExpectedFrames { get; set; }
    public double RealFps { get; set; }
    public double OnePercentLowFps { get; set; }
    public List<Hitch> Hitches { get; } = new();
    public long MissingFrames => Hitches.Sum(h => (long)h.MissingFrames);
    public double LongestHitch => Hitches.Count == 0 ? 0 : Hitches.Max(h => h.Duration);
    public double HitchesPerMinute => Duration > 0 ? Hitches.Count / (Duration / 60) : 0;
    /// <summary>Share of the expected frames that contain new content.</summary>
    public double Smoothness => ExpectedFrames > 0 ? Math.Clamp((double)UniqueFrames / ExpectedFrames, 0, 1) : 1;
    public int Count(HitchSeverity s) => Hitches.Count(h => h.Severity == s);
    public bool NeedsSmoothing => Hitches.Count > 0 && Smoothness < 0.98;

    public string Summary =>
        L.T($"Ø {Fmt.Fps(RealFps)} echte fps von {Fmt.Fps(TargetFps)} · {Hitches.Count} Ruckler · {MissingFrames} fehlende Frames · Laufruhe {Smoothness:P0}",
            $"avg {Fmt.Fps(RealFps)} real fps of {Fmt.Fps(TargetFps)} · {Hitches.Count} hitches · {MissingFrames} missing frames · smoothness {Smoothness:P0}");
}

/// <summary>
/// Finds stutters: decodes the video, removes frames without new content (duplicates written by the recorder
/// when the game hitched) and measures the gaps between the remaining real frames. Works for both kinds of
/// broken recordings: timestamp gaps (VFR) and duplicated frames in a "constant" 60 fps file.
/// </summary>
public static class HitchAnalyzer
{
    /// <summary>Duplicate detection – the same filter is used for the analysis and for frame generation.</summary>
    public const string DecimateFilter = "mpdecimate=hi=64*8:lo=64*4:frac=0.25";

    private static readonly Regex PtsTime = new(@"pts_time:\s*(-?[0-9]+(?:\.[0-9]+)?(?:e[-+]?[0-9]+)?)", RegexOptions.Compiled);

    public static double DefaultTarget(VideoInfo info)
    {
        double nominal = info.Video?.NominalFps ?? 0;
        return nominal is > 1 and <= 300 ? Presets.ResolveOriginalFps(info) : 60;
    }

    public static async Task<HitchReport> AnalyzeAsync(VideoInfo info, double targetFps = 0, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (info.Video == null) throw new InvalidOperationException(L.T("Kein Videostream.", "No video stream."));
        if (targetFps <= 0) targetFps = DefaultTarget(info);

        var times = new List<double>(8192);
        long decoded = 0;
        double duration = info.Duration > 0 ? info.Duration : info.Video.Duration;

        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "info", "-progress", "pipe:1", "-nostats",
            "-threads", "0", "-i", info.Path, "-map", "0:" + info.Video.Index,
            "-vf", $"showinfo=checksum=0,{DecimateFilter},showinfo=checksum=0", "-f", "null", "-"
        };

        var r = await FfTools.RunAsync(FfTools.FfmpegPath, args, ct,
            onOut: line =>
            {
                if (progress != null && duration > 0 && line.StartsWith("out_time_us=", StringComparison.Ordinal))
                {
                    var us = FfTools.ParseDouble(line[12..]);
                    if (!double.IsNaN(us)) progress.Report(Math.Clamp(us / 1e6 / duration, 0, 1));
                }
            },
            onErr: line =>
            {
                // first showinfo = every decoded frame, second = frames with new content
                if (line.Contains("Parsed_showinfo_0", StringComparison.Ordinal) && line.Contains(" n:", StringComparison.Ordinal))
                {
                    decoded++;
                }
                else if (line.Contains("Parsed_showinfo_2", StringComparison.Ordinal))
                {
                    var m = PtsTime.Match(line);
                    if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, FfTools.Inv, out var t))
                        times.Add(t);
                }
            }, lowPriority: true).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (r.ExitCode != 0 && times.Count == 0)
            throw new InvalidOperationException(L.T("Ruckler-Analyse fehlgeschlagen: ", "Hitch analysis failed: ") + r.StdErr.Split('\n').LastOrDefault());

        var report = Compute(times, targetFps, duration);
        report.DecodedFrames = decoded > 0 ? decoded : info.Timing?.FrameCount ?? times.Count;
        progress?.Report(1);
        return report;
    }

    /// <summary>Statistics from the presentation times of the real (non-duplicate) frames.</summary>
    public static HitchReport Compute(List<double> realFrameTimes, double targetFps, double duration)
    {
        var rep = new HitchReport { TargetFps = targetFps, Duration = duration };
        realFrameTimes.Sort();
        rep.UniqueFrames = realFrameTimes.Count;
        if (realFrameTimes.Count < 2) return rep;

        double interval = 1.0 / targetFps;
        double span = realFrameTimes[^1] - realFrameTimes[0];
        rep.ExpectedFrames = (long)Math.Round(span / interval) + 1;
        rep.RealFps = (realFrameTimes.Count - 1) / Math.Max(span, interval);

        var deltas = new double[realFrameTimes.Count - 1];
        for (int i = 1; i < realFrameTimes.Count; i++)
        {
            double d = realFrameTimes[i] - realFrameTimes[i - 1];
            deltas[i - 1] = d;
            int slots = (int)Math.Round(d / interval);
            if (slots >= 2) rep.Hitches.Add(new Hitch(realFrameTimes[i - 1], d, slots - 1));
        }
        Array.Sort(deltas);
        double p99 = deltas[Math.Min(deltas.Length - 1, (int)Math.Floor(deltas.Length * 0.99))];
        rep.OnePercentLowFps = p99 > 0 ? Math.Min(targetFps, 1 / p99) : targetFps;
        return rep;
    }
}
