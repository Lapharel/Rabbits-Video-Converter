using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RVC.Core;

namespace RVC.App;

public partial class AnalyzeWindow : Window, IFileReceiver
{
    private readonly ObservableCollection<QueueItem> _items = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _decodeCts;

    public AnalyzeWindow()
    {
        InitializeComponent();
        Native.ApplyDarkTitleBar(this);
        FileList.ItemsSource = _items;
        Closed += (_, _) => _decodeCts?.Cancel();
    }

    public void AddFiles(IReadOnlyList<string> files)
    {
        foreach (var f in files)
        {
            if (_items.Any(i => string.Equals(i.Path, f, StringComparison.OrdinalIgnoreCase))) continue;
            var item = new QueueItem(f) { StatusText = L.T("Wartet…", "Waiting…") };
            _items.Add(item);
            _ = AnalyzeAsync(item);
        }
        if (FileList.SelectedItem == null && _items.Count > 0) FileList.SelectedIndex = 0;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddFiles(CommandLine.ExpandFiles(paths));
    }

    private async Task AnalyzeAsync(QueueItem item, double decodeSeconds = 10)
    {
        await _gate.WaitAsync();
        try
        {
            item.State = ItemState.Analyzing;
            item.StatusText = L.T("Analysiere…", "Analyzing…");
            var info = await Task.Run(() => VideoAnalyzer.AnalyzeAsync(item.Path, new AnalyzeOptions { DecodeCheckSeconds = decodeSeconds }));
            item.Info = info;
            item.State = ItemState.Ready;
            item.StatusText = info.Video == null ? L.T("Kein Video", "No video")
                : info.IsVfr ? L.T($"VFR · Ø {Fmt.Fps(info.Timing!.MeasuredFps)} fps", $"VFR · avg {Fmt.Fps(info.Timing!.MeasuredFps)} fps")
                : info.NeedsCfr ? L.T("Zeitstempel auffällig", "Suspicious timestamps")
                : $"CFR · {Fmt.Fps(info.EffectiveFps)} fps";
        }
        catch (Exception ex)
        {
            item.State = ItemState.Failed;
            item.StatusText = L.T("Fehler: ", "Error: ") + ex.Message;
        }
        finally
        {
            _gate.Release();
        }
        if (FileList.SelectedItem == item) Render(item);
    }

    private QueueItem? Selected => FileList.SelectedItem as QueueItem;

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (Selected is { } item) Render(item);
    }

    private void Render(QueueItem item)
    {
        ReportPanel.Children.Clear();
        bool ok = item.Info != null;
        DecodeButton.IsEnabled = CopyButton.IsEnabled = Convert60Button.IsEnabled = Convert30Button.IsEnabled = ok && item.Info!.Video != null;
        DecodeStatus.Text = "";

        if (item.Info == null)
        {
            ReportPanel.Children.Add(new TextBlock { Text = item.StatusText, Style = (Style)FindResource("Muted"), Margin = new Thickness(0, 14, 0, 0) });
            return;
        }

        // headline verdict
        var info = item.Info;
        bool critical = info.Warnings.Any(w => w.Level == WarningLevel.Critical);
        var verdict = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 14, 0, 4),
            Background = (Brush)FindResource(critical ? "AccentSoftBrush" : "Surface2Brush"),
            Child = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeights.SemiBold,
                Text = critical
                    ? L.T("⚠ Problematisch für Schnittprogramme – Premiere-Ready-Konvertierung (CFR) empfohlen.", "⚠ Problematic for editing software – Premiere Ready (CFR) conversion recommended.")
                    : info.Warnings.Any(w => w.Level == WarningLevel.Warning)
                        ? L.T("Grundsätzlich schnitttauglich, aber mit Hinweisen.", "Generally fine for editing, with some notes.")
                        : L.T("✓ Keine Probleme gefunden – CFR und gültige Zeitstempel.", "✓ No problems found – CFR and valid timestamps."),
                Foreground = (Brush)FindResource(critical ? "WarningBrush" : "TextBrush"),
            }
        };
        ReportPanel.Children.Add(verdict);

        foreach (var section in AnalysisReport.Build(info))
        {
            ReportPanel.Children.Add(new TextBlock { Text = section.Title.ToUpperInvariant(), Style = (Style)FindResource("SectionLabel") });
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int row = 0;
            foreach (var r in section.Rows)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var brush = r.Level switch
                {
                    WarningLevel.Critical => (Brush)FindResource("ErrorBrush"),
                    WarningLevel.Warning => (Brush)FindResource("WarningBrush"),
                    _ => (Brush)FindResource("TextBrush"),
                };
                var label = new TextBlock { Text = r.Label, Foreground = (Brush)FindResource("MutedBrush"), Margin = new Thickness(0, 3, 8, 3), TextWrapping = TextWrapping.Wrap };
                var value = new TextBlock { Text = r.Value, Foreground = brush, Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap };
                Grid.SetRow(label, row);
                Grid.SetRow(value, row);
                Grid.SetColumn(value, 1);
                if (string.IsNullOrEmpty(r.Label)) { Grid.SetColumn(value, 0); Grid.SetColumnSpan(value, 2); }
                else grid.Children.Add(label);
                grid.Children.Add(value);
                row++;
            }
            ReportPanel.Children.Add(grid);
        }
    }

    private async void OnDecodeCheck(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Info: { } info } item) return;
        _decodeCts?.Cancel();
        _decodeCts = new CancellationTokenSource();
        DecodeButton.IsEnabled = false;
        var progress = new Progress<double>(p => DecodeStatus.Text = L.T($"Decodiere… {p:P0}", $"Decoding… {p:P0}"));
        try
        {
            await Task.Run(() => VideoAnalyzer.DecodeCheckAsync(info, -1, _decodeCts.Token, progress));
            VideoAnalyzer.Evaluate(info);
            Render(item);
            DecodeStatus.Text = info.DecodeErrors.Count == 0 ? L.T("Decodierung vollständig fehlerfrei.", "Full decode finished without errors.") : L.T($"{info.DecodeErrors.Count} Decodierungsfehler.", $"{info.DecodeErrors.Count} decoding errors.");
        }
        catch (OperationCanceledException) { DecodeStatus.Text = L.T("Abgebrochen.", "Cancelled."); }
        catch (Exception ex) { DecodeStatus.Text = L.T("Fehler: ", "Error: ") + ex.Message; }
        finally { DecodeButton.IsEnabled = true; }
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (Selected?.Info is { } info)
        {
            Clipboard.SetText(AnalysisReport.ToText(info));
            DecodeStatus.Text = L.T("Bericht kopiert.", "Report copied.");
        }
    }

    private void OnConvert60(object sender, RoutedEventArgs e) => StartQuick(PresetId.PremiereReady60);
    private void OnConvert30(object sender, RoutedEventArgs e) => StartQuick(PresetId.PremiereReady30);

    private void StartQuick(PresetId preset)
    {
        if (Selected is not { } item) return;
        var w = new QuickWindow(preset, null);
        w.Show();
        w.AddFiles(new[] { item.Path });
    }
}
