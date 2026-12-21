using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using RVC.Core;

namespace RVC.App;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public enum ItemState { Pending, Analyzing, Ready, Converting, Done, DoneWithWarnings, Failed, Cancelled }

public sealed class QueueItem : ObservableObject
{
    private ItemState _state = ItemState.Pending;
    private double _progress;
    private string _status = L.T("Wartet…", "Waiting…");
    private string _source = L.T("Analysiere…", "Analyzing…");
    private string _target = "";
    private string _warning = "";
    private string? _output;

    public QueueItem(string path) { Path = path; }

    public string Path { get; }
    public string FileName => System.IO.Path.GetFileName(Path);
    public VideoInfo? Info { get; set; }
    public ConversionResult? Result { get; set; }
    public HitchReport? Hitches { get; set; }

    public ItemState State
    {
        get => _state;
        set
        {
            if (Set(ref _state, value))
            {
                Raise(nameof(StatusBrush));
                Raise(nameof(IsFinished));
                Raise(nameof(CanRemove));
            }
        }
    }

    public double Progress { get => _progress; set => Set(ref _progress, value); }
    public string StatusText { get => _status; set => Set(ref _status, value); }
    public string SourceSummary { get => _source; set => Set(ref _source, value); }
    public string TargetSummary { get => _target; set => Set(ref _target, value); }

    public string WarningText
    {
        get => _warning;
        set { if (Set(ref _warning, value)) Raise(nameof(HasWarnings)); }
    }
    public bool HasWarnings => !string.IsNullOrEmpty(_warning);

    public string? OutputPath
    {
        get => _output;
        set { if (Set(ref _output, value)) Raise(nameof(HasOutput)); }
    }
    public bool HasOutput => _output != null;

    public bool IsFinished => State is ItemState.Done or ItemState.DoneWithWarnings or ItemState.Failed or ItemState.Cancelled;
    public bool CanRemove => State != ItemState.Converting;
    public double Duration => Info?.Duration > 0 ? Info.Duration : 0;

    public Brush StatusBrush => State switch
    {
        ItemState.Done => Res("SuccessBrush"),
        ItemState.DoneWithWarnings => Res("WarningBrush"),
        ItemState.Failed => Res("ErrorBrush"),
        ItemState.Converting => Res("AccentBrush"),
        _ when Info?.NeedsCfr == true => Res("WarningBrush"),
        _ => Res("MutedBrush"),
    };

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];
}

public sealed class RunSummary
{
    public int Total { get; set; }
    public int Succeeded { get; set; }
    public int Warnings { get; set; }
    public int Failed { get; set; }
    public int Cancelled { get; set; }
    public TimeSpan Elapsed { get; set; }
    public string? LastOutput { get; set; }
}

/// <summary>Analysis and sequential conversion of a queue (one file at a time → moderate RAM use).</summary>
public sealed class ConversionController : ObservableObject
{
    private readonly SemaphoreSlim _analyzeGate = new(1, 1);
    private CancellationTokenSource? _cts;
    private bool _running;
    private double _total;
    private string _totalText = L.T("Bereit", "Ready");
    private string _speedText = "";
    private EncoderCapabilities? _caps;

    public ObservableCollection<QueueItem> Items { get; } = new();

    /// <summary>Supplies the settings to use for the next file (read from the UI).</summary>
    public Func<ConversionSettings> SettingsProvider { get; set; } = () => App.Settings.BuildSettings(PresetId.PremiereReady60);

    /// <summary>Fixed output folder (Convert to…). null = use the app settings.</summary>
    public string? OutputDirOverride { get; set; }

    /// <summary>Always write next to the source file (context-menu quick conversion).</summary>
    public bool ForceSourceFolder { get; set; }

    public double AnalyzeDecodeSeconds { get; set; } = 5;

    public bool IsRunning { get => _running; private set => Set(ref _running, value); }
    public double TotalProgress { get => _total; private set => Set(ref _total, value); }
    public string TotalText { get => _totalText; private set => Set(ref _totalText, value); }
    public string SpeedText { get => _speedText; private set => Set(ref _speedText, value); }
    public EncoderCapabilities? Caps => _caps;

    public event Action<RunSummary>? Finished;
    public event Action<QueueItem>? ItemAnalyzed;
    public event Action<QueueItem>? ItemStarted;

    public async Task<EncoderCapabilities> EnsureCapsAsync()
    {
        if (_caps != null) return _caps;
        try
        {
            _caps = await Task.Run(() => EncoderDetector.DetectAsync());
        }
        catch (Exception ex)
        {
            Logger.Warn(L.T("Encoder-Erkennung fehlgeschlagen, nutze CPU: ", "Encoder detection failed, using CPU: ") + ex.Message);
            _caps = EncoderCapabilities.CpuOnly();
        }
        Raise(nameof(Caps));
        return _caps;
    }

    public void Add(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (Items.Any(i => string.Equals(i.Path, p, StringComparison.OrdinalIgnoreCase) && !i.IsFinished)) continue;
            var item = new QueueItem(p);
            Items.Add(item);
            _ = AnalyzeAsync(item);
        }
        UpdateTotals(null, 0, 0, 0);
    }

    public void Remove(QueueItem item)
    {
        if (item.State == ItemState.Converting) return;
        Items.Remove(item);
        UpdateTotals(null, 0, 0, 0);
    }

    public void ClearFinished()
    {
        foreach (var i in Items.Where(i => i.IsFinished).ToList()) Items.Remove(i);
        UpdateTotals(null, 0, 0, 0);
    }

    public void Cancel() => _cts?.Cancel();

    private async Task AnalyzeAsync(QueueItem item)
    {
        await _analyzeGate.WaitAsync();
        try
        {
            if (!Items.Contains(item)) return;
            item.State = ItemState.Analyzing;
            item.StatusText = L.T("Analysiere…", "Analyzing…");
            var opts = new AnalyzeOptions { DecodeCheckSeconds = AnalyzeDecodeSeconds };
            var info = await Task.Run(() => VideoAnalyzer.AnalyzeAsync(item.Path, opts));
            item.Info = info;
            item.SourceSummary = info.ShortSummary;
            var important = info.Warnings.Where(w => w.Level != WarningLevel.Info).Select(w => w.Message).ToList();
            item.WarningText = string.Join("\n", important.Take(3));
            item.State = ItemState.Ready;
            item.StatusText = info.NeedsCfr ? L.T("VFR – Konvertierung empfohlen", "VFR – conversion recommended") : L.T("Bereit", "Ready");
            UpdateTarget(item);
            Logger.Info($"Analyse {item.FileName}: {info.ShortSummary}");
        }
        catch (Exception ex)
        {
            item.State = ItemState.Failed;
            item.StatusText = L.T("Analyse fehlgeschlagen", "Analysis failed");
            item.SourceSummary = ex.Message;
            Logger.Error($"Analyse {item.FileName}: {ex.Message}");
        }
        finally
        {
            _analyzeGate.Release();
            ItemAnalyzed?.Invoke(item);
            UpdateTotals(null, 0, 0, 0);
        }
    }

    /// <summary>Recomputes the "output" column after settings changed.</summary>
    public void RefreshTargets()
    {
        foreach (var i in Items) UpdateTarget(i);
    }

    private void UpdateTarget(QueueItem item)
    {
        if (item.Info?.Video == null || item.State is ItemState.Converting || item.IsFinished) return;
        try
        {
            var s = SettingsProvider();
            var fam = CommandBuilder.ChooseEncoder(s, _caps ?? EncoderCapabilities.CpuOnly());
            var plan = CommandBuilder.Plan(item.Info, s, fam);
            item.TargetSummary = plan.Summary + " · " + Presets.EncoderDisplay(fam);
        }
        catch (Exception ex)
        {
            item.TargetSummary = ex.Message;
        }
    }

    /// <summary>Processes the queue until no convertible item is left. Items added meanwhile are picked up.</summary>
    public async Task RunAsync()
    {
        if (IsRunning) return;
        IsRunning = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var summary = new RunSummary();
        var runItems = new List<QueueItem>();
        var caps = await EnsureCapsAsync();

        try
        {
            while (true)
            {
                var item = Items.FirstOrDefault(i => i.State is ItemState.Ready or ItemState.Analyzing or ItemState.Pending);
                if (item == null) break;
                if (ct.IsCancellationRequested) break;
                if (item.State != ItemState.Ready)
                {
                    await Task.Delay(150);
                    continue;
                }
                runItems.Add(item);
                await ConvertItemAsync(item, caps, runItems, ct);
                summary.Total++;
                switch (item.State)
                {
                    case ItemState.Done: summary.Succeeded++; break;
                    case ItemState.DoneWithWarnings: summary.Succeeded++; summary.Warnings++; break;
                    case ItemState.Failed: summary.Failed++; break;
                    case ItemState.Cancelled: summary.Cancelled++; break;
                }
                if (item.OutputPath != null) summary.LastOutput = item.OutputPath;
            }

            if (ct.IsCancellationRequested)
                foreach (var i in Items.Where(i => i.State is ItemState.Ready or ItemState.Pending or ItemState.Analyzing))
                {
                    i.StatusText = L.T("Nicht konvertiert (abgebrochen)", "Not converted (cancelled)");
                }
        }
        finally
        {
            summary.Elapsed = sw.Elapsed;
            IsRunning = false;
            _cts.Dispose();
            _cts = null;
            SpeedText = "";
            TotalText = summary.Total == 0 ? L.T("Bereit", "Ready")
                : L.T($"Fertig: {summary.Succeeded}/{summary.Total}", $"Done: {summary.Succeeded}/{summary.Total}") +
                  (summary.Failed > 0 ? L.T($" · {summary.Failed} Fehler", $" · {summary.Failed} errors") : "") +
                  (summary.Cancelled > 0 ? L.T(" · abgebrochen", " · cancelled") : "") + $" · {Fmt.Eta(summary.Elapsed)}";
            TotalProgress = summary.Total > 0 && summary.Cancelled == 0 ? 1 : TotalProgress;
            Logger.Info(L.T("Lauf beendet: ", "Run finished: ") + TotalText);
            Finished?.Invoke(summary);
        }
    }

    private async Task ConvertItemAsync(QueueItem item, EncoderCapabilities caps, List<QueueItem> runItems, CancellationToken ct)
    {
        var info = item.Info!;
        var s = SettingsProvider().Clone();
        var fam = CommandBuilder.ChooseEncoder(s, caps);
        var plan = CommandBuilder.Plan(info, s, fam);
        string? dir;
        try
        {
            dir = ForceSourceFolder ? null : OutputDirOverride ?? App.Settings.ResolveOutputDir();
            if (dir != null) Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            item.State = ItemState.Failed;
            item.StatusText = L.T("Zielordner nicht verfügbar: ", "Output folder not available: ") + ex.Message;
            return;
        }
        var outPath = OutputNaming.BuildOutputPath(item.Path, dir, s.Suffix, plan.Extension);

        item.State = ItemState.Converting;
        item.Progress = 0;
        item.TargetSummary = plan.Summary + " · " + Presets.EncoderDisplay(fam);
        item.StatusText = L.T($"Konvertiere mit {Presets.EncoderDisplay(fam)}…", $"Converting with {Presets.EncoderDisplay(fam)}…");
        ItemStarted?.Invoke(item);
        Logger.Info($"Start {item.FileName} → {outPath} [{Presets.Get(s.Preset).Name}]");

        var progress = new Progress<ConversionProgress>(p =>
        {
            item.Progress = p.Fraction;
            if (p.Phase != null) { item.StatusText = p.Phase; return; }
            if (item.StatusText.StartsWith(L.T("Ruckler", "Hitch"))) item.StatusText = L.T($"Konvertiere mit {Presets.EncoderDisplay(fam)}…", $"Converting with {Presets.EncoderDisplay(fam)}…");
            if (p.Encoder != fam)
            {
                fam = p.Encoder;
                item.StatusText = L.T("CPU-Fallback…", "CPU fallback…");
            }
            UpdateTotals(item, p.Fraction, p.Speed, p.Fps);
        });

        ConversionResult res;
        try
        {
            res = await Task.Run(() => Converter.ConvertAsync(info, s, outPath, caps, progress, l => Logger.Info(l), ct, App.Settings.LowPriority));
        }
        catch (Exception ex)
        {
            res = new ConversionResult { Error = ex.Message };
            Logger.Error($"{item.FileName}: {ex}");
        }

        item.Result = res;
        if (res.SourceHitches != null) item.Hitches = res.SourceHitches;
        if (res.Cancelled)
        {
            item.State = ItemState.Cancelled;
            item.Progress = 0;
            item.StatusText = L.T("Abgebrochen", "Cancelled");
        }
        else if (res.Success)
        {
            item.OutputPath = res.OutputPath;
            item.Progress = 1;
            bool clean = res.Verification?.Passed ?? true;
            item.State = clean && !res.UsedFallback ? ItemState.Done : ItemState.DoneWithWarnings;
            item.StatusText = (clean ? L.T("✓ Fertig & geprüft", "✓ Done & verified") : L.T("Fertig – Prüfung mit Hinweisen", "Done – verification with notes")) +
                              $" · {Presets.EncoderDisplay(res.UsedEncoder)}{(res.UsedFallback ? " (Fallback)" : "")} · {Fmt.Eta(res.Elapsed)}";
            if (!clean && res.Verification != null)
                item.WarningText = string.Join("\n", res.Verification.Checks.Where(c => c.StartsWith("✗")));
            item.TargetSummary = res.Plan?.Summary + " · " + Presets.EncoderDisplay(res.UsedEncoder);
        }
        else
        {
            item.State = ItemState.Failed;
            item.Progress = 0;
            item.StatusText = L.T("Fehlgeschlagen", "Failed");
            item.WarningText = res.Error ?? L.T("Unbekannter Fehler – siehe Log", "Unknown error – see log");
            if (res.OutputPath != null) item.OutputPath = res.OutputPath;
        }
        Logger.Info($"Ende {item.FileName}: {item.StatusText}");
    }

    private void UpdateTotals(QueueItem? current, double fraction, double speed, double fps)
    {
        if (!IsRunning)
        {
            int open = Items.Count(i => !i.IsFinished);
            TotalText = Items.Count == 0 ? L.T("Bereit – Videos hinzufügen", "Ready – add videos") : L.T($"{open} Datei(en) in der Warteschlange", $"{open} file(s) in queue");
            if (!Items.Any(i => i.IsFinished)) TotalProgress = 0;
            return;
        }

        var active = Items.Where(i => i.State != ItemState.Failed || i.Result != null).ToList();
        double totalDur = active.Sum(i => Math.Max(i.Duration, 1));
        double doneDur = active.Where(i => i.IsFinished).Sum(i => Math.Max(i.Duration, 1));
        double curDur = current != null ? Math.Max(current.Duration, 1) * fraction : 0;
        TotalProgress = totalDur > 0 ? Math.Clamp((doneDur + curDur) / totalDur, 0, 1) : 0;

        int index = active.Count(i => i.IsFinished) + 1;
        int count = active.Count;
        TimeSpan? eta = speed > 0.01 ? TimeSpan.FromSeconds((totalDur - doneDur - curDur) / speed) : null;
        TotalText = L.T($"Datei {Math.Min(index, count)}/{count} · {TotalProgress:P0} gesamt · noch {Fmt.Eta(eta)}", $"File {Math.Min(index, count)}/{count} · {TotalProgress:P0} total · {Fmt.Eta(eta)} left");
        SpeedText = speed > 0 ? $"{speed.ToString("0.00", FfTools.Inv)}{L.T("× Echtzeit", "× realtime")} · {fps:0} fps" : "";
    }
}
