namespace RVC.Core;

public sealed class VerificationResult
{
    public bool Passed { get; set; } = true;
    /// <summary>Output is unusable (no video, far too short, wrong codec).</summary>
    public bool Critical { get; set; }
    public List<string> Checks { get; } = new();
    public VideoInfo? Output { get; set; }
    public HitchReport? OutputHitches { get; set; }

    internal void Ok(string text) => Checks.Add("✓ " + text);
    internal void Fail(string text, bool critical = false)
    {
        Checks.Add("✗ " + text);
        Passed = false;
        if (critical) Critical = true;
    }
}

/// <summary>Checks every converted file with FFprobe (framerate, resolution, duration, streams, CFR).</summary>
public static class Verifier
{
    public static async Task<VerificationResult> VerifyAsync(VideoInfo source, OutputPlan plan, string file, CancellationToken ct, HitchReport? sourceHitches = null)
    {
        var res = new VerificationResult();
        VideoInfo o;
        try
        {
            o = await VideoAnalyzer.AnalyzeAsync(file, new AnalyzeOptions { MeasureTiming = true }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            res.Fail(L.T("Ausgabe nicht lesbar: ", "Output not readable: ") + ex.Message, critical: true);
            return res;
        }
        res.Output = o;

        if (o.Video == null)
        {
            res.Fail(L.T("Kein Videostream in der Ausgabe", "No video stream in output"), critical: true);
            return res;
        }
        res.Ok(L.T($"Videostream vorhanden ({Fmt.CodecName(o.Video.Codec)})", $"Video stream present ({Fmt.CodecName(o.Video.Codec)})"));

        if (o.Video.Codec != plan.ExpectedCodecName)
            res.Fail(L.T($"Codec {o.Video.Codec}, erwartet {plan.ExpectedCodecName}", $"Codec {o.Video.Codec}, expected {plan.ExpectedCodecName}"), critical: true);

        if (o.Video.Width == plan.Width && o.Video.Height == plan.Height)
            res.Ok(L.T($"Auflösung {o.Video.Width}×{o.Video.Height}", $"Resolution {o.Video.Width}×{o.Video.Height}"));
        else
            res.Fail(L.T($"Auflösung {o.Video.Width}×{o.Video.Height}, erwartet {plan.Width}×{plan.Height}", $"Resolution {o.Video.Width}×{o.Video.Height}, expected {plan.Width}×{plan.Height}"));

        if (plan.Fps > 0)
        {
            double nominal = o.Video.NominalFps;
            double measured = o.Timing?.MeasuredFps ?? 0;
            bool nominalOk = Math.Abs(nominal - plan.Fps) < 0.02;
            bool measuredOk = measured > 0 && Math.Abs(measured - plan.Fps) / plan.Fps < 0.005;
            if (nominalOk && measuredOk)
                res.Ok(L.T($"Framerate {Fmt.Fps(measured)} fps (Ziel {Fmt.Fps(plan.Fps)})", $"Frame rate {Fmt.Fps(measured)} fps (target {Fmt.Fps(plan.Fps)})"));
            else
                res.Fail(L.T($"Framerate nominal {Fmt.Fps(nominal)} / gemessen {Fmt.Fps(measured)}, erwartet {Fmt.Fps(plan.Fps)}", $"Frame rate nominal {Fmt.Fps(nominal)} / measured {Fmt.Fps(measured)}, expected {Fmt.Fps(plan.Fps)}"));

            if (o.Timing is { IsVfr: false, NonMonotonicDts: 0, DuplicatePts: 0 })
                res.Ok(L.T("Konstante Framerate (CFR), gleichmäßige Zeitstempel", "Constant frame rate (CFR), even timestamps"));
            else
                res.Fail(L.T($"Zeitstempel unregelmäßig ({o.Timing?.IrregularRatio:P1} Abweichungen)", $"Irregular timestamps ({o.Timing?.IrregularRatio:P1} deviations)"));
        }

        double srcDur = source.Duration > 0 ? source.Duration : source.Video?.Duration ?? 0;
        if (srcDur > 0 && o.Duration > 0)
        {
            double diff = Math.Abs(o.Duration - srcDur);
            double tol = Math.Max(0.5, srcDur * 0.01);
            if (diff <= tol) res.Ok(L.T($"Dauer {Fmt.Duration(o.Duration)} (Original {Fmt.Duration(srcDur)})", $"Duration {Fmt.Duration(o.Duration)} (source {Fmt.Duration(srcDur)})"));
            else res.Fail(L.T($"Dauer {Fmt.Duration(o.Duration)} weicht vom Original {Fmt.Duration(srcDur)} ab", $"Duration {Fmt.Duration(o.Duration)} differs from source {Fmt.Duration(srcDur)}"), critical: diff > srcDur * 0.1);
        }

        if (o.Audio.Count == plan.AudioTracks)
            res.Ok(plan.AudioTracks == 0 ? L.T("Keine Audiospur (wie geplant)", "No audio track (as planned)") : L.T($"{o.Audio.Count} Audiospur(en) erhalten", $"{o.Audio.Count} audio track(s) kept"));
        else
            res.Fail(L.T($"{o.Audio.Count} Audiospur(en), erwartet {plan.AudioTracks}", $"{o.Audio.Count} audio track(s), expected {plan.AudioTracks}"));

        if (plan.FrameGeneration)
        {
            try
            {
                var h = await HitchAnalyzer.AnalyzeAsync(o, plan.Fps, null, ct).ConfigureAwait(false);
                res.OutputHitches = h;
                string before = sourceHitches != null ? L.T($"vorher {sourceHitches.Hitches.Count} Ruckler / Laufruhe {sourceHitches.Smoothness:P0}", $"before {sourceHitches.Hitches.Count} hitches / smoothness {sourceHitches.Smoothness:P0}") : "";
                // remaining "hitches" are scene cuts and fully static passages – they are not interpolated on purpose
                res.Ok(L.T($"Laufruhe {h.Smoothness:P0}, {h.Hitches.Count} verbleibende Standbilder/Schnitte", $"smoothness {h.Smoothness:P0}, {h.Hitches.Count} remaining still frames/cuts") +
                       (before.Length > 0 ? $" ({before})" : ""));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                res.Checks.Add("• " + L.T("Ruckler-Prüfung der Ausgabe nicht möglich: ", "Could not check output for hitches: ") + ex.Message);
            }
        }

        return res;
    }
}
