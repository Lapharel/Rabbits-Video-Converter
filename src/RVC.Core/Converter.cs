using System.Diagnostics;

namespace RVC.Core;

public sealed class ConversionProgress
{
    public double Fraction { get; init; }
    public double OutTimeSec { get; init; }
    public double Fps { get; init; }
    /// <summary>Processing speed relative to realtime (1.0 = realtime).</summary>
    public double Speed { get; init; }
    public TimeSpan? Eta { get; init; }
    public EncoderFamily Encoder { get; init; }
    /// <summary>Optional phase text (e.g. hitch analysis before frame generation).</summary>
    public string? Phase { get; init; }
}

public sealed class ConversionResult
{
    public bool Success { get; set; }
    public bool Cancelled { get; set; }
    public string? OutputPath { get; set; }
    public string? Error { get; set; }
    public EncoderFamily UsedEncoder { get; set; }
    public bool UsedFallback { get; set; }
    public OutputPlan? Plan { get; set; }
    public VerificationResult? Verification { get; set; }
    public HitchReport? SourceHitches { get; set; }
    public TimeSpan Elapsed { get; set; }
}

public static class Converter
{
    public const string TempSuffix = ".rvc-part";

    /// <summary>
    /// Converts one file. Writes to a temporary file first and renames it at the end, so an existing file
    /// is never overwritten and a cancelled job leaves nothing behind. Falls back to CPU if a GPU encoder fails.
    /// </summary>
    public static async Task<ConversionResult> ConvertAsync(
        VideoInfo info,
        ConversionSettings settings,
        string outputPath,
        EncoderCapabilities caps,
        IProgress<ConversionProgress>? progress = null,
        Action<string>? log = null,
        CancellationToken ct = default,
        bool lowPriority = true)
    {
        log ??= _ => { };
        var sw = Stopwatch.StartNew();
        var result = new ConversionResult();

        if (Path.GetFullPath(outputPath).Equals(Path.GetFullPath(info.Path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.T("Ausgabedatei darf nicht die Originaldatei sein.", "Output file must not be the source file."));

        var first = CommandBuilder.ChooseEncoder(settings, caps);
        var attempts = new List<EncoderFamily> { first };
        if (first != EncoderFamily.Cpu && settings.AllowCpuFallback) attempts.Add(EncoderFamily.Cpu);

        double duration = info.Duration > 0 ? info.Duration : info.Video?.Duration ?? 0;

        if (settings.FrameGeneration && settings.TargetFps > -1)
        {
            log(L.T("Ruckler-Analyse…", "Hitch analysis…"));
            try
            {
                var p0 = progress;
                double target = settings.TargetFps > 0 ? settings.TargetFps : Presets.ResolveOriginalFps(info);
                result.SourceHitches = await HitchAnalyzer.AnalyzeAsync(info, target,
                    new Progress<double>(f => p0?.Report(new ConversionProgress { Fraction = 0, Phase = L.T($"Ruckler-Analyse {f:P0}", $"Hitch analysis {f:P0}") })), ct).ConfigureAwait(false);
                log("  " + result.SourceHitches.Summary);
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                result.Elapsed = sw.Elapsed;
                return result;
            }
            catch (Exception ex)
            {
                log(L.T("Ruckler-Analyse nicht möglich: ", "Hitch analysis not possible: ") + ex.Message);
            }
        }

        for (int attempt = 0; attempt < attempts.Count; attempt++)
        {
            var fam = attempts[attempt];
            var plan = CommandBuilder.Plan(info, settings, fam);
            string temp = outputPath + TempSuffix;
            TryDelete(temp);

            var args = CommandBuilder.BuildArgs(info, settings, plan, temp);
            log($"[{Presets.EncoderDisplay(fam)}] ffmpeg {string.Join(" ", args.Select(FfTools.QuoteArg))}");

            double outTime = 0, fps = 0, speed = 0;
            void OnLine(string line)
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) return;
                var key = line.AsSpan(0, eq);
                var val = line[(eq + 1)..].Trim();
                if (key.SequenceEqual("out_time_us") || key.SequenceEqual("out_time_ms"))
                {
                    var us = FfTools.ParseDouble(val);
                    if (!double.IsNaN(us) && us >= 0) outTime = us / 1_000_000.0;
                }
                else if (key.SequenceEqual("fps")) { var f = FfTools.ParseDouble(val); if (!double.IsNaN(f)) fps = f; }
                else if (key.SequenceEqual("speed")) { var s = FfTools.ParseDouble(val.TrimEnd('x')); if (!double.IsNaN(s)) speed = s; }
                else if (key.SequenceEqual("progress"))
                {
                    double frac = duration > 0 ? Math.Clamp(outTime / duration, 0, 1) : 0;
                    if (val == "end") frac = 1;
                    TimeSpan? eta = speed > 0.01 && duration > 0 ? TimeSpan.FromSeconds(Math.Max(0, duration - outTime) / speed) : null;
                    progress?.Report(new ConversionProgress { Fraction = frac, OutTimeSec = outTime, Fps = fps, Speed = speed, Eta = eta, Encoder = fam });
                }
            }

            ProcResult r;
            try
            {
                r = await FfTools.RunAsync(FfTools.FfmpegPath, args, ct, onOut: OnLine, lowPriority: lowPriority).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                r = new ProcResult(-1, "", "", true);
            }

            if (r.Cancelled || ct.IsCancellationRequested)
            {
                await DeleteWithRetryAsync(temp).ConfigureAwait(false);
                log(L.T("Abgebrochen.", "Cancelled."));
                result.Cancelled = true;
                result.Elapsed = sw.Elapsed;
                return result;
            }

            bool produced = r.ExitCode == 0 && File.Exists(temp) && new FileInfo(temp).Length > 0;
            if (!produced)
            {
                var err = LastLines(r.StdErr, 6);
                log(L.T($"FFmpeg-Fehler ({Presets.EncoderDisplay(fam)}, Code {r.ExitCode}): {err}", $"FFmpeg error ({Presets.EncoderDisplay(fam)}, code {r.ExitCode}): {err}"));
                await DeleteWithRetryAsync(temp).ConfigureAwait(false);
                result.Error = string.IsNullOrWhiteSpace(err) ? L.T($"FFmpeg beendet mit Code {r.ExitCode}", $"FFmpeg exited with code {r.ExitCode}") : err;
                if (attempt + 1 < attempts.Count) log(L.T("GPU-Encoder fehlgeschlagen → CPU-Fallback (libx264/libx265).", "GPU encoder failed → CPU fallback (libx264/libx265)."));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(r.StdErr)) log(L.T("FFmpeg-Hinweise: ", "FFmpeg notes: ") + LastLines(r.StdErr, 4));

            // ---------------- quality assurance
            VerificationResult verification;
            try
            {
                verification = await Verifier.VerifyAsync(info, plan, temp, ct, result.SourceHitches).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await DeleteWithRetryAsync(temp).ConfigureAwait(false);
                result.Cancelled = true;
                result.Elapsed = sw.Elapsed;
                return result;
            }
            foreach (var line in verification.Checks) log("  " + line);

            if (verification.Critical && attempt + 1 < attempts.Count)
            {
                log(L.T("Prüfung kritisch fehlgeschlagen → CPU-Fallback.", "Verification failed critically → CPU fallback."));
                await DeleteWithRetryAsync(temp).ConfigureAwait(false);
                result.Error = L.T("Verifikation fehlgeschlagen", "Verification failed");
                continue;
            }

            // ---------------- finalize: never overwrite
            string final = OutputNaming.MakeUnique(outputPath, info.Path);
            File.Move(temp, final, overwrite: false);

            result.Success = !verification.Critical;
            result.Error = verification.Critical ? L.T("Ausgabedatei hat die Prüfung nicht bestanden.", "Output file failed verification.") : null;
            result.OutputPath = final;
            result.UsedEncoder = fam;
            result.UsedFallback = attempt > 0;
            result.Plan = plan;
            result.Verification = verification;
            result.Elapsed = sw.Elapsed;
            progress?.Report(new ConversionProgress { Fraction = 1, OutTimeSec = duration, Encoder = fam });
            return result;
        }

        result.Elapsed = sw.Elapsed;
        return result;
    }

    private static string LastLines(string s, int n)
    {
        var lines = s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" | ", lines.Skip(Math.Max(0, lines.Length - n)));
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }

    private static async Task DeleteWithRetryAsync(string path)
    {
        for (int i = 0; i < 10; i++)
        {
            try
            {
                if (!File.Exists(path)) return;
                File.Delete(path);
                return;
            }
            catch
            {
                await Task.Delay(200).ConfigureAwait(false); // ffmpeg may still hold the handle for a moment
            }
        }
    }
}
