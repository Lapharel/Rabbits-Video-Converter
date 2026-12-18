using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using RVC.Core;

namespace RVC.App;

/// <summary>Small progress window for conversions started from the Explorer context menu.</summary>
public partial class QuickWindow : Window, IFileReceiver
{
    private readonly ConversionController _ctl = new();
    private readonly PresetId _preset;
    private QueueItem? _current;
    private RunSummary? _last;
    private DispatcherTimer? _autoClose;
    private int _countdown;
    private bool _closeAfterCancel;

    public QuickWindow(PresetId preset, string? outputDir)
    {
        InitializeComponent();
        Native.ApplyDarkTitleBar(this);
        _preset = preset;
        PresetTitle.Text = Presets.Get(preset).Name.Replace(" CFR", "");
        Title = "RVC – " + PresetTitle.Text;
        SubTitle.Text = outputDir == null ? L.T("Ausgabe neben der Originaldatei", "Output next to the source file") : L.T("Ausgabe nach ", "Output to ") + outputDir;

        _ctl.SettingsProvider = () => App.Settings.BuildSettings(_preset);
        // Quick conversions go next to the original unless "Convert to…" chose a folder.
        _ctl.OutputDirOverride = outputDir;
        _ctl.ForceSourceFolder = outputDir == null;

        _ctl.PropertyChanged += (_, _) => UpdateTotals();
        _ctl.ItemStarted += OnItemStarted;
        _ctl.Finished += OnFinished;
        Closing += OnClosing;

        Loaded += (_, _) => PlaceBottomRight();
    }

    public void AddFiles(IReadOnlyList<string> files)
    {
        _autoClose?.Stop();
        _ctl.Add(files);
        if (!_ctl.IsRunning) _ = StartAsync();
    }

    private async Task StartAsync()
    {
        CloseButton.Content = L.T("Abbrechen", "Cancel");
        FolderButton.Visibility = Visibility.Collapsed;
        MessageText.Visibility = Visibility.Collapsed;
        var caps = await _ctl.EnsureCapsAsync();
        SpeedText.Text = caps.HardwareFamilies().Any() ? Presets.EncoderDisplay(caps.HardwareFamilies().First()) : "CPU";

        await _ctl.RunAsync();
    }

    private void OnItemStarted(QueueItem item)
    {
        if (_current != null) _current.PropertyChanged -= OnItemChanged;
        _current = item;
        item.PropertyChanged += OnItemChanged;
        FileText.Text = item.FileName;
        DetailText.Text = $"{item.Info?.ShortSummary}  →  {item.TargetSummary}";
        DetailText.ToolTip = DetailText.Text;
        ItemBar.Value = 0;
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_current == null) return;
        if (e.PropertyName == nameof(QueueItem.Progress)) ItemBar.Value = _current.Progress;
        if (e.PropertyName == nameof(QueueItem.StatusText) && _current.StatusText.Contains("Fallback")) DetailText.Text = _current.StatusText;
    }

    private void UpdateTotals()
    {
        TotalText.Text = _ctl.TotalText;
        TotalBar.Value = _ctl.TotalProgress;
        if (!string.IsNullOrEmpty(_ctl.SpeedText)) SpeedText.Text = _ctl.SpeedText;
        if (_ctl.IsRunning) Title = $"{_ctl.TotalProgress:P0} · RVC";
    }

    private void OnFinished(RunSummary s)
    {
        _last = s;
        if (_closeAfterCancel) { Close(); return; }

        Title = L.T("RVC – fertig", "RVC – done");
        App.AnnounceFinished(s);
        CloseButton.Content = L.T("Schließen", "Close");
        CloseButton.IsEnabled = true;
        FolderButton.Visibility = s.LastOutput != null ? Visibility.Visible : Visibility.Collapsed;

        var problems = _ctl.Items.Where(i => i.State is ItemState.Failed or ItemState.DoneWithWarnings).ToList();
        if (s.Cancelled > 0)
        {
            ShowMessage(L.T("Abgebrochen. Unvollständige Dateien wurden entfernt.", "Cancelled. Incomplete files were removed."), "MutedBrush");
            FileText.Text = L.T("Abgebrochen", "Cancelled");
        }
        else if (problems.Count > 0)
        {
            ShowMessage(string.Join("\n", problems.Select(p => $"{p.FileName}: {p.StatusText}\n{p.WarningText}")), problems.Any(p => p.State == ItemState.Failed) ? "ErrorBrush" : "WarningBrush");
            LogButton.Visibility = Visibility.Visible;
            FileText.Text = L.T($"Fertig – {s.Succeeded}/{s.Total} erfolgreich", $"Done – {s.Succeeded}/{s.Total} succeeded");
        }
        else
        {
            FileText.Text = s.Total == 1 ? L.T("Fertig & geprüft ✓", "Done & verified ✓") : L.T($"{s.Total} Dateien fertig & geprüft ✓", $"{s.Total} files done & verified ✓");
            DetailText.Text = s.LastOutput != null ? Path.GetFileName(s.LastOutput) : "";
            ItemBar.Value = 1;
            StartAutoClose();
        }
    }

    private void ShowMessage(string text, string brushKey)
    {
        MessageText.Text = text;
        MessageText.Foreground = (Brush)FindResource(brushKey);
        MessageText.Visibility = Visibility.Visible;
    }

    private void StartAutoClose()
    {
        _countdown = 8;
        _autoClose = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _autoClose.Tick += (_, _) =>
        {
            _countdown--;
            CloseButton.Content = L.T($"Schließen ({_countdown})", $"Close ({_countdown})");
            if (_countdown <= 0) { _autoClose.Stop(); Close(); }
        };
        _autoClose.Start();
        // keep the window open while the user is looking at it
        MouseEnter += (_, _) => { _autoClose?.Stop(); CloseButton.Content = L.T("Schließen", "Close"); };
    }

    private void OnCloseOrCancel(object sender, RoutedEventArgs e)
    {
        if (_ctl.IsRunning)
        {
            _ctl.Cancel();
            CloseButton.IsEnabled = false;
            FileText.Text = L.T("Breche ab…", "Cancelling…");
        }
        else Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_ctl.IsRunning) return;
        e.Cancel = true;
        _closeAfterCancel = true;
        _ctl.Cancel();
    }

    private void OnFolder(object sender, RoutedEventArgs e)
    {
        if (_last?.LastOutput != null) App.RevealInExplorer(_last.LastOutput);
    }

    private void OnLog(object sender, RoutedEventArgs e) => App.OpenLogFolder();

    private void PlaceBottomRight()
    {
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - ActualWidth - 16;
        Top = wa.Bottom - ActualHeight - 16;
        SizeChanged += (_, _) => Top = SystemParameters.WorkArea.Bottom - ActualHeight - 16;
    }
}
