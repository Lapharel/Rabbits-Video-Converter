using System.Text;

namespace RVC.Core;

public sealed record ReportRow(string Label, string Value, WarningLevel Level = WarningLevel.Info);
public sealed record ReportSection(string Title, List<ReportRow> Rows);

/// <summary>Turns a <see cref="VideoInfo"/> into display sections (UI) and plain text (clipboard).</summary>
public static class AnalysisReport
{
    public static List<ReportSection> Build(VideoInfo i)
    {
        var list = new List<ReportSection>();

        list.Add(new(L.T("Datei", "File"), new()
        {
            new("Name", i.FileName),
            new(L.T("Container", "Container"), $"{i.Extension.ToUpperInvariant()} ({i.ContainerName})"),
            new(L.T("Dauer", "Duration"), Fmt.Duration(i.Duration)),
            new(L.T("Größe", "Size"), Fmt.Size(i.FileSize)),
            new(L.T("Gesamtbitrate", "Total bitrate"), Fmt.Bitrate(i.BitRate)),
        }));

        if (i.Video is { } v)
        {
            var (w, h) = v.DisplaySize;
            var rows = new List<ReportRow>
            {
                new("Codec", $"{Fmt.CodecName(v.Codec)} {v.Profile}".Trim()),
                new(L.T("Auflösung", "Resolution"), $"{w}×{h}" + (v.Rotation != 0 ? L.T($" (gedreht {v.Rotation}°)", $" (rotated {v.Rotation}°)") : "")),
                new(L.T("Seitenverhältnis", "Aspect ratio"), v.AspectText + (string.IsNullOrEmpty(v.SampleAspectRatio) || v.SampleAspectRatio is "1:1" or "N/A" ? "" : $" · SAR {v.SampleAspectRatio}")),
                new(L.T("Pixelformat", "Pixel format"), $"{v.PixelFormat} ({v.BitDepth}-bit)"),
                new(L.T("Videobitrate", "Video bitrate"), Fmt.Bitrate(v.BitRate)),
                new(L.T("Nominale Framerate", "Nominal frame rate"), $"{Fmt.Fps(v.NominalFps)} fps ({v.NominalFpsRaw})"),
                new(L.T("Ø-Framerate (Metadaten)", "Avg frame rate (metadata)"), $"{Fmt.Fps(v.MetadataAvgFps)} fps"),
            };
            if (i.Timing is { } t)
            {
                rows.Add(new(L.T("Tatsächliche Framerate", "Actual frame rate"), L.T($"{Fmt.Fps(t.MeasuredFps)} fps (gemessen, {t.FrameCount} Frames)", $"{Fmt.Fps(t.MeasuredFps)} fps (measured, {t.FrameCount} frames)"),
                    t.FpsMismatch ? WarningLevel.Warning : WarningLevel.Info));
                rows.Add(new(L.T("Framerate-Modus", "Frame rate mode"), t.IsVfr ? L.T("VFR – variabel", "VFR – variable") : L.T("CFR – konstant", "CFR – constant"),
                    t.IsVfr ? WarningLevel.Critical : WarningLevel.Info));
                rows.Add(new(L.T("Frame-Abstand", "Frame interval"), $"Median {t.MedianDelta * 1000:0.##} ms · min {t.MinDelta * 1000:0.##} · max {t.MaxDelta * 1000:0.##} · σ {t.StdDevDelta * 1000:0.##} ms"));
                rows.Add(new(L.T("Unregelmäßige Abstände", "Irregular intervals"), t.IrregularRatio.ToString("P1", FfTools.Inv),
                    t.IsVfr ? WarningLevel.Critical : WarningLevel.Info));
            }
            list.Add(new("Video", rows));
        }

        var audio = new List<ReportRow>();
        if (i.Audio.Count == 0) audio.Add(new(L.T("Spuren", "Tracks"), L.T("keine", "none")));
        for (int n = 0; n < i.Audio.Count; n++)
        {
            var a = i.Audio[n];
            audio.Add(new(L.T($"Spur {n + 1}", $"Track {n + 1}"),
                $"{Fmt.CodecName(a.Codec)} · {a.Channels} {L.T("Kanäle", "channels")}{(string.IsNullOrEmpty(a.ChannelLayout) ? "" : $" ({a.ChannelLayout})")} · {a.SampleRate} Hz · {Fmt.Bitrate(a.BitRate)}" +
                (string.IsNullOrEmpty(a.Language) || a.Language == "und" ? "" : $" · {a.Language}")));
        }
        list.Add(new("Audio", audio));

        var ts = new List<ReportRow>();
        if (i.Timing is { } tt)
        {
            ts.Add(new("Start", $"{i.StartTime:0.###} s"));
            ts.Add(new(L.T("Nicht monotone DTS", "Non-monotonic DTS"), tt.NonMonotonicDts.ToString(), tt.NonMonotonicDts > 0 ? WarningLevel.Critical : WarningLevel.Info));
            ts.Add(new(L.T("Doppelte PTS", "Duplicate PTS"), tt.DuplicatePts.ToString(), tt.DuplicatePts > 0 ? WarningLevel.Warning : WarningLevel.Info));
            ts.Add(new(L.T("Fehlende PTS", "Missing PTS"), tt.MissingPts.ToString(), tt.MissingPts > 0 ? WarningLevel.Warning : WarningLevel.Info));
            ts.Add(new(L.T("Lücken > 100 ms", "Gaps > 100 ms"), tt.LargeGaps == 0 ? "0" : $"{tt.LargeGaps} (max {tt.MaxGap:0.###} s)", tt.LargeGaps > 0 ? WarningLevel.Warning : WarningLevel.Info));
        }
        ts.Add(new(L.T("Decodierung", "Decoding"), !i.DecodeChecked ? L.T("nicht geprüft", "not checked")
            : i.DecodeErrors.Count == 0 ? L.T($"OK ({Fmt.Duration(i.DecodeCheckedSeconds)} geprüft)", $"OK ({Fmt.Duration(i.DecodeCheckedSeconds)} checked)")
            : L.T($"{i.DecodeErrors.Count} Fehler", $"{i.DecodeErrors.Count} errors"), i.DecodeErrors.Count > 0 ? WarningLevel.Critical : WarningLevel.Info));
        foreach (var e in i.DecodeErrors.Take(8)) ts.Add(new("", e, WarningLevel.Critical));
        list.Add(new(L.T("Zeitstempel & Integrität", "Timestamps & integrity"), ts));

        var warn = i.Warnings.Count == 0
            ? new List<ReportRow> { new("", L.T("Keine Kompatibilitätsprobleme gefunden.", "No compatibility problems found.")) }
            : i.Warnings.Select(w => new ReportRow(w.Level == WarningLevel.Critical ? L.T("Kritisch", "Critical") : w.Level == WarningLevel.Warning ? L.T("Warnung", "Warning") : L.T("Hinweis", "Note"), w.Message, w.Level)).ToList();
        list.Add(new(L.T("Kompatibilität (Premiere Pro & Co.)", "Compatibility (Premiere Pro etc.)"), warn));
        return list;
    }

    public static string ToText(VideoInfo i)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Rabbit's Video Converter {AppPaths.Version} – " + L.T("Analyse", "Analysis"));
        foreach (var s in Build(i))
        {
            sb.AppendLine().AppendLine("== " + s.Title);
            foreach (var r in s.Rows)
                sb.AppendLine(string.IsNullOrEmpty(r.Label) ? "  " + r.Value : $"  {r.Label}: {r.Value}");
        }
        return sb.ToString();
    }
}
