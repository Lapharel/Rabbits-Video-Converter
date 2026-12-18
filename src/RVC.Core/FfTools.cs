using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace RVC.Core;

public sealed record ProcResult(int ExitCode, string StdOut, string StdErr, bool Cancelled);

/// <summary>Locates the bundled FFmpeg/FFprobe and runs them as child processes.</summary>
public static class FfTools
{
    private static string? _ffmpeg;
    private static string? _ffprobe;

    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Directory of the application (bundled tools live in &lt;BaseDir&gt;\ffmpeg).</summary>
    public static string BaseDir { get; set; } = AppContext.BaseDirectory;

    public static string FfmpegPath => _ffmpeg ??= Locate("ffmpeg");
    public static string FfprobePath => _ffprobe ??= Locate("ffprobe");

    public static bool TryLocate(out string error)
    {
        try
        {
            _ = FfmpegPath;
            _ = FfprobePath;
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string Locate(string name)
    {
        string exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        var candidates = new List<string>
        {
            Path.Combine(BaseDir, "ffmpeg", exe),
            Path.Combine(BaseDir, "ffmpeg", "bin", exe),
            Path.Combine(BaseDir, exe),
        };
        var env = Environment.GetEnvironmentVariable("RVC_FFMPEG_DIR");
        if (!string.IsNullOrWhiteSpace(env)) candidates.Insert(0, Path.Combine(env, exe));

        foreach (var c in candidates)
            if (File.Exists(c)) return c;

        // Fallback: PATH (useful for development builds)
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(p)) return p;
            }
            catch { /* invalid PATH entry */ }
        }

        throw new FileNotFoundException(
            L.T($"{exe} wurde nicht gefunden. Erwartet unter: {Path.Combine(BaseDir, "ffmpeg", exe)}", $"{exe} not found. Expected at: {Path.Combine(BaseDir, "ffmpeg", exe)}"));
    }

    public static ProcessStartInfo CreateStartInfo(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>
    /// Runs a process. If a line callback is supplied for stdout, stdout is streamed and not buffered
    /// (keeps RAM low for long packet lists). Stderr keeps only the last <paramref name="maxErrLines"/> lines.
    /// </summary>
    public static async Task<ProcResult> RunAsync(
        string exe,
        IEnumerable<string> args,
        CancellationToken ct = default,
        Action<string>? onOut = null,
        Action<string>? onErr = null,
        int maxErrLines = 400,
        bool lowPriority = false)
    {
        using var p = new Process { StartInfo = CreateStartInfo(exe, args), EnableRaisingEvents = true };
        var sbOut = new StringBuilder();
        var errLines = new Queue<string>();
        var outDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) { outDone.TrySetResult(); return; }
            if (onOut != null) onOut(e.Data);
            else lock (sbOut) sbOut.AppendLine(e.Data);
        };
        p.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) { errDone.TrySetResult(); return; }
            onErr?.Invoke(e.Data);
            lock (errLines)
            {
                errLines.Enqueue(e.Data);
                while (errLines.Count > maxErrLines) errLines.Dequeue();
            }
        };

        ct.ThrowIfCancellationRequested();
        if (!p.Start()) throw new InvalidOperationException(L.T($"Prozess konnte nicht gestartet werden: {exe}", $"Could not start process: {exe}"));
        if (lowPriority)
        {
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* not critical */ }
        }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        bool cancelled = false;
        using (ct.Register(() =>
               {
                   cancelled = true;
                   try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* already gone */ }
               }))
        {
            await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await Task.WhenAll(outDone.Task, errDone.Task).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (TimeoutException) { /* streams did not close in time */ }
        }

        string err;
        lock (errLines) err = string.Join("\n", errLines);
        return new ProcResult(p.ExitCode, sbOut.ToString(), err, cancelled);
    }

    public static string QuoteArg(string a) =>
        a.Length == 0 ? "\"\"" : (a.IndexOfAny(new[] { ' ', '\t', '"', '\'', ',', ';', '(', ')' }) >= 0 ? "\"" + a.Replace("\"", "\\\"") + "\"" : a);

    public static double ParseRate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        var parts = s.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, Inv, out var a) &&
            double.TryParse(parts[1], NumberStyles.Float, Inv, out var b))
            return b == 0 ? 0 : a / b;
        return double.TryParse(s, NumberStyles.Float, Inv, out var v) ? v : 0;
    }

    public static double ParseDouble(string? s) =>
        double.TryParse(s, NumberStyles.Float, Inv, out var v) ? v : double.NaN;

    public static long ParseLong(string? s) =>
        long.TryParse(s, NumberStyles.Integer, Inv, out var v) ? v : 0;
}
