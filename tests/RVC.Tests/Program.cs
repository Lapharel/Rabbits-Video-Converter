// RVC test runner (no external test framework → builds offline).
// Usage: dotnet run --project tests/RVC.Tests -- [regression-file] [--fast]
//   Without a regression file a synthetic VFR recording (3440×1440, nominal 60 fps, Ø ≈29.5 fps, 66 s) is generated.
//   --fast uses libx264 "ultrafast" so the test runs quickly on weak build machines.
using System.Diagnostics;
using System.Security.Cryptography;
using RVC.Core;

L.Apply("de"); // assertions below check German texts
int failed = 0, passed = 0;
void Check(bool cond, string name, string? detail = "")
{
    if (cond) { passed++; Console.WriteLine($"  PASS  {name} {detail}"); }
    else { failed++; Console.ForegroundColor = ConsoleColor.Red; Console.WriteLine($"  FAIL  {name} {detail}"); Console.ResetColor(); }
}

bool fast = args.Contains("--fast");
string work = Path.Combine(Path.GetTempPath(), "rvc-tests");
Directory.CreateDirectory(work);
string? regression = args.FirstOrDefault(a => !a.StartsWith("--"));

async Task Gen(string file, params string[] ffArgs)
{
    if (File.Exists(file)) return;
    var r = await FfTools.RunAsync(FfTools.FfmpegPath, new[] { "-hide_banner", "-v", "error", "-y" }.Concat(ffArgs).Append(file));
    if (r.ExitCode != 0) throw new Exception("Testdatei konnte nicht erzeugt werden: " + r.StdErr);
}

Console.WriteLine($"FFmpeg: {FfTools.FfmpegPath}");

// ------------------------------------------------------------------ 1. Unit: VFR statistics
Console.WriteLine("\n[1] Timing-Statistik (Unit)");
{
    var cfr = Enumerable.Range(0, 600).Select(i => Math.Round(i / 60.0, 3)).ToList(); // 1 ms ticks like MKV
    var t = new TimingStats();
    VideoAnalyzer.ComputeStats(t, cfr, 0.001, 60);
    Check(!t.IsVfr && Math.Abs(t.MeasuredFps - 60) < 0.1, "CFR mit 1-ms-Rundung ist kein VFR", $"(irregular {t.IrregularRatio:P1}, {t.MeasuredFps:0.00} fps)");

    var rnd = new Random(1);
    double ts = 0; var vfr = new List<double>();
    for (int i = 0; i < 2000; i++) { vfr.Add(ts); ts += rnd.Next(1, 4) / 60.0; }
    t = new TimingStats();
    VideoAnalyzer.ComputeStats(t, vfr, 1 / 15360.0, 60);
    Check(t.IsVfr && t.FpsMismatch, "VFR mit Drops erkannt", $"({t.MeasuredFps:0.00} fps, irregular {t.IrregularRatio:P0})");

    var dup = new List<double> { 0, 1 / 30.0, 1 / 30.0, 2 / 30.0, 3 / 30.0 };
    t = new TimingStats();
    VideoAnalyzer.ComputeStats(t, dup, 1 / 90000.0, 30);
    Check(t.DuplicatePts == 1, "Doppelte PTS erkannt");
}

// ------------------------------------------------------------------ 2. CLI parsing & naming
Console.WriteLine("\n[2] Kommandozeile & Dateinamen");
{
    var c = CommandLine.Parse(new[] { "--quick", "premiere30", "C:\\a.mp4" });
    Check(c.Mode == LaunchMode.Quick && c.Preset == PresetId.PremiereReady30 && c.Files.Count == 1, "--quick premiere30");
    c = CommandLine.Parse(new[] { "--analyze", "x.mkv", "y.mov" });
    Check(c.Mode == LaunchMode.Analyze && c.Files.Count == 2, "--analyze mit Mehrfachauswahl");
    Check(CommandLine.Parse(new[] { "a.mp4" }).Mode == LaunchMode.Main, "Drag & Drop auf exe → Hauptfenster");
    Check(Presets.FpsExpr(30000.0 / 1001) == "30000/1001" && Presets.FpsExpr(60) == "60", "NTSC-Raten exakt");

    var nameDir = Path.Combine(work, "naming");
    if (Directory.Exists(nameDir)) Directory.Delete(nameDir, true);
    Directory.CreateDirectory(nameDir);
    var src = Path.Combine(nameDir, "name_test.mp4");
    File.WriteAllText(src, "x");
    var o1 = OutputNaming.BuildOutputPath(src, null, "_PremiereReady_CFR60", ".mp4");
    File.WriteAllText(o1, "y");
    var o2 = OutputNaming.BuildOutputPath(src, null, "_PremiereReady_CFR60", ".mp4");
    Check(o1.EndsWith("name_test_PremiereReady_CFR60.mp4") && o2.EndsWith("name_test_PremiereReady_CFR60 (2).mp4"), "Suffix + kein Überschreiben");
    Check(OutputNaming.BuildOutputPath(src, null, "", ".mp4") != src, "Ausgabe ≠ Original bei leerem Suffix");
}

// ------------------------------------------------------------------ 3. Encoder detection
Console.WriteLine("\n[3] Encoder-Erkennung");
var caps = await EncoderDetector.DetectAsync(forceRefresh: true);
Console.WriteLine($"  {caps.Summary} | {caps.FfmpegVersion}");
Check(caps.Libx264 && caps.ProRes, "libx264 + prores_ks vorhanden");
var cpuSettings = Presets.Create(PresetId.PremiereReady60);
Check(CommandBuilder.ChooseEncoder(cpuSettings, EncoderCapabilities.CpuOnly()) == EncoderFamily.Cpu, "Ohne GPU → CPU");
var amfCaps = EncoderCapabilities.CpuOnly(); amfCaps.H264Amf = true; amfCaps.H264Nvenc = true;
Check(CommandBuilder.ChooseEncoder(cpuSettings, amfCaps) == EncoderFamily.Amf, "Auto bevorzugt AMD AMF");

// ------------------------------------------------------------------ 4. Regression recording
Console.WriteLine("\n[4] Regressionstest VFR-Gameplay-Aufnahme");
if (regression == null)
{
    regression = Path.Combine(work, "regression_vfr.mp4");
    Console.WriteLine("  erzeuge synthetische Aufnahme (3440×1440, nominal 60, Ø ≈29,5 fps, 66 s) …");
    await Gen(regression, "-f", "lavfi", "-i", "testsrc2=s=3440x1440:r=60:d=66", "-f", "lavfi", "-i", "sine=f=440:r=48000:d=66",
        "-vf", "select='eq(n\\,0)+lt(random(0)\\,0.4868)'", "-fps_mode", "passthrough",
        "-c:v", "libx264", "-preset", "ultrafast", "-crf", "28", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "128k", "-shortest");
}

var sw = Stopwatch.StartNew();
var info = await VideoAnalyzer.AnalyzeAsync(regression, new AnalyzeOptions { DecodeCheckSeconds = 10 });
Console.WriteLine($"  Analyse in {sw.Elapsed.TotalSeconds:0.0} s: {info.ShortSummary}");
foreach (var w in info.Warnings) Console.WriteLine($"    [{w.Level}] {w.Message}");
Check(info.Video!.Width == 3440 && info.Video.Height == 1440, "Auflösung 3440×1440");
Check(info.Video.Codec == "h264", "Codec H.264");
Check(Math.Abs(info.Video.NominalFps - 60) < 0.01, "Nominal 60 fps", $"({info.Video.NominalFpsRaw})");
Check(info.Timing!.MeasuredFps is > 28.5 and < 30.5, "Gemessen Ø ≈29,5 fps", $"({info.Timing.MeasuredFps:0.00})");
Check(info.IsVfr, "Als VFR erkannt", $"(irregular {info.Timing.IrregularRatio:P0})");
Check(Math.Abs(info.Duration - 66) < 0.5, "Dauer 66 s", $"({info.Duration:0.00})");
Check(info.Warnings.Any(w => w.Level == WarningLevel.Critical && w.Message.Contains("VFR")), "Premiere-Warnung erzeugt");
Check(info.DecodeChecked && info.DecodeErrors.Count == 0, "Decodier-Check ohne Fehler");

var reportText = AnalysisReport.ToText(info);
Check(reportText.Contains("VFR – variabel") && reportText.Contains("3440×1440"), "Analysebericht");
string srcHash = Hash(regression);
var s60 = Presets.Create(PresetId.PremiereReady60);
s60.Encoder = EncoderPreference.Cpu;
if (fast) s60.CpuPreset = "ultrafast";
var outDir = Path.Combine(work, "out");
if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
Directory.CreateDirectory(outDir);

var plan = CommandBuilder.Plan(info, s60, EncoderFamily.Cpu);
var outPath = OutputNaming.BuildOutputPath(regression, outDir, s60.Suffix, plan.Extension);
Console.WriteLine($"  Ziel: {plan.Summary}");
sw.Restart();
double lastPct = -1;
var res = await Converter.ConvertAsync(info, s60, outPath, caps,
    new Progress<ConversionProgress>(p =>
    {
        if (p.Fraction - lastPct >= 0.25) { lastPct = p.Fraction; Console.WriteLine($"    {p.Fraction:P0} · {p.Speed:0.00}x · {p.Fps:0} fps · ETA {Fmt.Eta(p.Eta)}"); }
    }),
    log: l => { if (l.StartsWith("  ")) Console.WriteLine("   " + l); });
Console.WriteLine($"  Konvertierung in {sw.Elapsed.TotalSeconds:0} s → {Path.GetFileName(res.OutputPath)}");
Check(res.Success && res.Verification!.Passed, "Premiere Ready 60: Konvertierung + Verifikation");
var o = res.Verification?.Output;
Check(o != null && Math.Abs(o.Video!.NominalFps - 60) < 0.01 && !o.IsVfr, "Ausgabe 60 fps CFR", o != null ? $"({o.Timing!.MeasuredFps:0.000} fps, irregular {o.Timing.IrregularRatio:P2})" : "");
Check(o != null && o.Video!.Width == 3440 && o.Video.Height == 1440, "Originalauflösung erhalten");
Check(o != null && Math.Abs(o.Duration - info.Duration) < 0.5, "Originaldauer erhalten", o != null ? $"({o.Duration:0.00} s)" : "");
Check(o != null && o.Audio.Count == 1 && o.Audio[0].Codec == "aac", "Audiospur erhalten (AAC)");
Check(Hash(regression) == srcHash, "Original unverändert");
Check(!Directory.GetFiles(outDir, "*" + Converter.TempSuffix).Any(), "Keine Temp-Dateien übrig");

// ------------------------------------------------------------------ 5. Small files: 30 fps, ProRes, odd size, fallback, cancel
Console.WriteLine("\n[5] Weitere Presets & Robustheit");
var small = Path.Combine(work, "small_vfr.mkv");
await Gen(small, "-f", "lavfi", "-i", "testsrc2=s=640x360:r=60:d=6", "-f", "lavfi", "-i", "sine=r=44100:d=6",
    "-vf", "scale=641:361,select='eq(n\\,0)+lt(random(0)\\,0.6)'", "-fps_mode", "passthrough", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv444p", "-c:a", "libopus", "-shortest");
var sinfo = await VideoAnalyzer.AnalyzeAsync(small);
Check(sinfo.IsVfr, "MKV-VFR erkannt", $"({sinfo.ShortSummary})");
Check(sinfo.Warnings.Any(w => w.Message.Contains("Opus")), "Opus-Warnung");

async Task<ConversionResult> Run(PresetId id, Action<ConversionSettings>? tweak = null, EncoderCapabilities? c = null, CancellationToken ct = default)
{
    var s = Presets.Create(id);
    s.CpuPreset = "ultrafast";
    tweak?.Invoke(s);
    var p = CommandBuilder.Plan(sinfo, s, EncoderFamily.Cpu);
    return await Converter.ConvertAsync(sinfo, s, OutputNaming.BuildOutputPath(small, outDir, s.Suffix, p.Extension), c ?? caps, ct: ct);
}

var r30 = await Run(PresetId.PremiereReady30);
Check(r30.Success && r30.Verification!.Passed && r30.Plan!.Width == 642 && r30.Plan.Height == 362, "Premiere 30 + ungerade Auflösung aufgefüllt", $"{r30.Plan?.Width}x{r30.Plan?.Height} {string.Join(" ", r30.Verification?.Checks ?? new())}");
var rOrig = await Run(PresetId.PremiereReadyOriginal);
Check(rOrig.Success && rOrig.Plan!.Fps == 60, "Original FPS → nominal 60 CFR", $"{rOrig.Error} {string.Join(" ", rOrig.Verification?.Checks ?? new())}");
var rp = await Run(PresetId.ProRes422LT);
Check(rp.Success && rp.OutputPath!.EndsWith(".mov") && rp.Verification!.Output!.Video!.Codec == "prores" && rp.Verification.Output.Audio[0].Codec.StartsWith("pcm"), "ProRes 422 LT (MOV, PCM)");
var rh = await Run(PresetId.ProRes422HQ);
Check(rh.Success && rh.Verification!.Output!.Video!.Profile.Contains("HQ"), "ProRes 422 HQ", rh.Verification?.Output?.Video?.Profile);
var r265 = await Run(PresetId.H265SmallFile);
Check(r265.Success && r265.Verification!.Output!.Video!.Codec == "hevc", "H.265 Small File");
var rhq = await Run(PresetId.H264HighQuality);
Check(rhq.Success && rhq.Verification!.Passed, "H.264 High Quality");
var rc = await Run(PresetId.Custom, s => { s.TargetHeight = 240; s.TargetFps = 25; s.Audio = AudioChoice.None; });
Check(rc.Success && rc.Plan!.Height == 240 && rc.Verification!.Output!.Audio.Count == 0 && Math.Abs(rc.Verification.Output.Video!.NominalFps - 25) < 0.01, "Custom (240p, 25 fps, ohne Audio)");

// fake an available GPU encoder that fails → CPU fallback
var fake = EncoderCapabilities.CpuOnly(); fake.H264Amf = true;
var rf = await Run(PresetId.PremiereReady60, s => s.Encoder = EncoderPreference.Amf, fake);
Check(rf.Success && rf.UsedFallback && rf.UsedEncoder == EncoderFamily.Cpu, "GPU-Fehler → CPU-Fallback");

// cancel
using (var cts = new CancellationTokenSource())
{
    var sbig = Presets.Create(PresetId.PremiereReady60); sbig.Encoder = EncoderPreference.Cpu; sbig.CpuPreset = "slow";
    var pbig = CommandBuilder.Plan(info, sbig, EncoderFamily.Cpu);
    var target = OutputNaming.BuildOutputPath(regression, outDir, "_cancel", pbig.Extension);
    var task = Converter.ConvertAsync(info, sbig, target, caps, ct: cts.Token);
    await Task.Delay(2500);
    cts.Cancel();
    var rr = await task;
    Check(rr.Cancelled && !File.Exists(target) && !File.Exists(target + Converter.TempSuffix), "Abbrechen räumt auf");
}

// ------------------------------------------------------------------ 6. Hitch analysis & frame generation
Console.WriteLine("\n[6] Ruckler-Analyse & Frame Generation");
{
    var unit = HitchAnalyzer.Compute(new List<double> { 0, 1 / 60.0, 2 / 60.0, 6 / 60.0, 7 / 60.0 }, 60, 0.2);
    Check(unit.Hitches.Count == 1 && unit.Hitches[0].MissingFrames == 3 && unit.Hitches[0].Severity == HitchSeverity.Medium, "Lücke von 4 Intervallen = 3 fehlende Frames");

    // "constant" 60 fps recording whose content only changes ~37 times per second (recorder duplicates frames)
    var dupFile = Path.Combine(work, "hitchy_cfr60.mp4");
    await Gen(dupFile, "-f", "lavfi", "-i", "testsrc2=s=960x400:r=60:d=8", "-f", "lavfi", "-i", "sine=r=48000:d=8",
        "-vf", "select='eq(n\\,0)+lt(random(0)\\,0.62)',fps=60", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "18", "-pix_fmt", "yuv420p",
        "-c:a", "aac", "-shortest");
    var dinfo = await VideoAnalyzer.AnalyzeAsync(dupFile);
    Check(!dinfo.IsVfr, "Datei ist formal CFR 60", dinfo.ShortSummary);
    var hr = await HitchAnalyzer.AnalyzeAsync(dinfo);
    Console.WriteLine("    " + hr.Summary + $" · 1% low {hr.OnePercentLowFps:0} fps · decodiert {hr.DecodedFrames}");
    Check(hr.RealFps is > 33 and < 41, "Echte fps ≈ 37 trotz 60-fps-Container", $"({hr.RealFps:0.0})");
    Check(hr.Hitches.Count > 50 && hr.DuplicateFrames > 100, "Ruckler und Duplikate gefunden", $"({hr.Hitches.Count} / {hr.DuplicateFrames})");

    var sm = Presets.Create(PresetId.SmoothFrameGen60);
    sm.Encoder = EncoderPreference.Cpu; sm.CpuPreset = "ultrafast";
    var smPlan = CommandBuilder.Plan(dinfo, sm, EncoderFamily.Cpu);
    var smOut = OutputNaming.BuildOutputPath(dupFile, outDir, sm.Suffix, smPlan.Extension);
    var sw2 = Stopwatch.StartNew();
    var rs = await Converter.ConvertAsync(dinfo, sm, smOut, caps, log: l => { if (l.StartsWith("  ")) Console.WriteLine("   " + l); });
    Console.WriteLine($"    Frame Generation in {sw2.Elapsed.TotalSeconds:0} s");
    var oh = rs.Verification?.OutputHitches;
    Check(rs.Success && rs.Verification!.Passed, "Smooth 60: Konvertierung + Verifikation");
    Check(oh != null && oh.Smoothness > 0.97 && oh.RealFps > 58, "Ausgabe flüssig (neue Inhalte in jedem Frame)", oh != null ? $"({oh.Summary})" : "");
    Check(rs.SourceHitches != null && rs.SourceHitches.Hitches.Count == hr.Hitches.Count, "Quell-Analyse im Ergebnis");
    Check(Math.Abs(rs.Verification!.Output!.Duration - dinfo.Duration) < 0.5 && rs.Verification.Output.Audio.Count == 1, "Dauer und Audio erhalten");

    // timestamp gaps (VFR) are found as well
    var vh = await HitchAnalyzer.AnalyzeAsync(sinfo, 60);
    Check(vh.Hitches.Count > 10 && vh.RealFps is > 30 and < 42, "Ruckler in VFR-Datei (Zeitstempel-Lücken)", $"({vh.Summary})");
}

Console.WriteLine($"\nErgebnis: {passed} bestanden, {failed} fehlgeschlagen");
return failed == 0 ? 0 : 1;

static string Hash(string f)
{
    using var s = File.OpenRead(f);
    return Convert.ToHexString(SHA256.HashData(s));
}
