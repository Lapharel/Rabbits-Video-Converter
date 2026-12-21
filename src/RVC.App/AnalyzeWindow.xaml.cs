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
        FooterText.Text = $"© 2026 Rabbit DoesStuff – Raphael Busse · v{AppPaths.Version}";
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
        DecodeButton.IsEnabled = CopyButton.IsEnabled = Convert60Button.IsEnabled = Convert30Button.IsEnabled =
            HitchButton.IsEnabled = SmoothButton.IsEnabled = ok && item.Info!.Video != null;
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

        if (item.Hitches != null) RenderHitches(item.Hitches);

        foreach (var section in AnalysisReport.Build(info))
        {
            ReportPanel.Children.Add(new TextBlock { Text = section.Title.ToUpperInvariant(), Style = (Style)FindResource("SectionLabel") });
            ReportPanel.Children.Add(BuildRows(section.Rows));
        }
    }

    private Grid BuildRows(IEnumerable<ReportRow> rows)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int row = 0;
        foreach (var r in rows)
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
        return grid;
    }

    // ------------------------------------------------------------------ hitches

    private void RenderHitches(HitchReport h)
    {
        ReportPanel.Children.Add(new TextBlock { Text = L.T("RUCKLER-ANALYSE", "HITCH ANALYSIS"), Style = (Style)FindResource("SectionLabel") });
        var level = h.Smoothness < 0.9 ? WarningLevel.Critical : h.Smoothness < 0.98 ? WarningLevel.Warning : WarningLevel.Info;
        ReportPanel.Children.Add(BuildRows(new[]
        {
            new ReportRow(L.T("Echte Framerate", "Real frame rate"),
                $"Ø {Fmt.Fps(h.RealFps)} fps · 1 % low {Fmt.Fps(h.OnePercentLowFps)} fps · {L.T("Ziel", "target")} {Fmt.Fps(h.TargetFps)} fps", level),
            new ReportRow(L.T("Laufruhe", "Smoothness"), h.Smoothness.ToString("P1", FfTools.Inv), level),
            new ReportRow(L.T("Ruckler", "Hitches"),
                L.T($"{h.Hitches.Count} ({h.Count(HitchSeverity.Light)} leicht · {h.Count(HitchSeverity.Medium)} mittel · {h.Count(HitchSeverity.Severe)} stark) · {h.HitchesPerMinute:0.#} pro Minute",
                    $"{h.Hitches.Count} ({h.Count(HitchSeverity.Light)} light · {h.Count(HitchSeverity.Medium)} medium · {h.Count(HitchSeverity.Severe)} severe) · {h.HitchesPerMinute:0.#} per minute"),
                h.Hitches.Count > 0 ? WarningLevel.Warning : WarningLevel.Info),
            new ReportRow(L.T("Fehlende Frames", "Missing frames"), $"{h.MissingFrames} · {L.T("doppelte Frames im Video", "duplicate frames in the video")}: {h.DuplicateFrames}"),
            new ReportRow(L.T("Längster Ruckler", "Longest hitch"), $"{h.LongestHitch * 1000:0} ms"),
            new ReportRow("", h.NeedsSmoothing
                ? L.T("→ „Glätten (Frame Generation)“ erzeugt die fehlenden Frames per Bewegungsschätzung. Echte Frames bleiben unverändert.",
                      "→ “Smooth (frame generation)” creates the missing frames via motion estimation. Real frames stay untouched.")
                : L.T("Läuft bereits flüssig – keine Frame Generation nötig.", "Already smooth – no frame generation needed.")),
        }));

        ReportPanel.Children.Add(new TextBlock { Text = L.T("Zeitleiste (gelb = leicht, orange = mittel, rot = stark)", "Timeline (yellow = light, orange = medium, red = severe)"),
            Style = (Style)FindResource("FieldLabel") });
        ReportPanel.Children.Add(BuildTimeline(h));

        var worst = h.Hitches.OrderByDescending(x => x.Duration).Take(10).ToList();
        if (worst.Count > 0)
        {
            ReportPanel.Children.Add(new TextBlock { Text = L.T("Stärkste Ruckler", "Worst hitches"), Style = (Style)FindResource("FieldLabel") });
            ReportPanel.Children.Add(BuildRows(worst.Select(x => new ReportRow(Fmt.Duration(x.Time),
                L.T($"{x.Duration * 1000:0} ms · {x.MissingFrames} Frame(s) fehlen", $"{x.Duration * 1000:0} ms · {x.MissingFrames} frame(s) missing"),
                x.Severity == HitchSeverity.Severe ? WarningLevel.Critical : WarningLevel.Warning))));
        }
    }

    private FrameworkElement BuildTimeline(HitchReport h)
    {
        var canvas = new Canvas { Height = 26, ClipToBounds = true };
        var border = new Border
        {
            Background = (Brush)FindResource("Surface2Brush"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(0),
            Margin = new Thickness(0, 2, 0, 4),
            Child = canvas,
        };
        var light = new SolidColorBrush(Color.FromRgb(0xF5, 0xD0, 0x44));
        var medium = new SolidColorBrush(Color.FromRgb(0xF5, 0x95, 0x3B));
        var severe = (Brush)FindResource("ErrorBrush");
        void Draw()
        {
            canvas.Children.Clear();
            double w = canvas.ActualWidth;
            double total = h.Duration > 0 ? h.Duration : 1;
            if (w <= 0) return;
            foreach (var x in h.Hitches)
            {
                var rect = new System.Windows.Shapes.Rectangle
                {
                    Width = Math.Max(2, x.Duration / total * w),
                    Height = x.Severity == HitchSeverity.Severe ? 26 : x.Severity == HitchSeverity.Medium ? 18 : 10,
                    Fill = x.Severity == HitchSeverity.Severe ? severe : x.Severity == HitchSeverity.Medium ? medium : light,
                    ToolTip = $"{Fmt.Duration(x.Time)} · {x.Duration * 1000:0} ms",
                };
                Canvas.SetLeft(rect, x.Time / total * w);
                Canvas.SetBottom(rect, 0);
                canvas.Children.Add(rect);
            }
        }
        canvas.SizeChanged += (_, _) => Draw();
        return border;
    }

    private async void OnHitchAnalysis(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Info: { } info } item) return;
        _decodeCts?.Cancel();
        _decodeCts = new CancellationTokenSource();
        HitchButton.IsEnabled = false;
        var progress = new Progress<double>(p => DecodeStatus.Text = L.T($"Suche Ruckler… {p:P0}", $"Searching for hitches… {p:P0}"));
        try
        {
            item.Hitches = await Task.Run(() => HitchAnalyzer.AnalyzeAsync(info, 0, progress, _decodeCts.Token));
            Render(item);
            DecodeStatus.Text = item.Hitches.Summary;
        }
        catch (OperationCanceledException) { DecodeStatus.Text = L.T("Abgebrochen.", "Cancelled."); }
        catch (Exception ex) { DecodeStatus.Text = L.T("Fehler: ", "Error: ") + ex.Message; }
        finally { HitchButton.IsEnabled = true; }
    }

    private void OnSmooth(object sender, RoutedEventArgs e) => StartQuick(PresetId.SmoothFrameGen60);

    private void OnDonate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        App.OpenUrl(e.Uri.AbsoluteUri);
        e.Handled = true;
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
