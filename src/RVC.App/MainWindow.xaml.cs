using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RVC.Core;

namespace RVC.App;

public partial class MainWindow : Window, IFileReceiver
{
    private readonly ConversionController _ctl = new();
    private bool _loading = true;
    private bool _closeAfterCancel;
    private readonly Queue<string> _logLines = new();

    public MainWindow(PresetId preset)
    {
        InitializeComponent();
        Native.ApplyDarkTitleBar(this);

        QueueList.ItemsSource = _ctl.Items;
        _ctl.SettingsProvider = BuildSettings;
        _ctl.PropertyChanged += (_, _) => UpdateStatus();
        _ctl.Items.CollectionChanged += (_, _) => UpdateStatus();
        _ctl.Finished += OnFinished;

        Logger.LineLogged += OnLogLine;
        Closed += (_, _) => Logger.LineLogged -= OnLogLine;
        Closing += OnClosing;

        InitOptions(preset);
        _loading = false;
        ApplyPresetUi();
        UpdateStatus();

        Loaded += async (_, _) =>
        {
            UpdateRegisterButton();
            var caps = await _ctl.EnsureCapsAsync();
            ShowCaps(caps);
            _ctl.RefreshTargets();
        };
    }

    public void AddFiles(IReadOnlyList<string> files)
    {
        var videos = files.Where(f => CommandLine.IsVideoFile(f) || File.Exists(f)).ToList();
        if (videos.Count == 0) return;
        _ctl.Add(videos);
    }

    // ------------------------------------------------------------------ options

    private static Option[] Opts<T>(params (T Value, string Label)[] xs) where T : notnull =>
        xs.Select(x => new Option(x.Value, x.Label)).ToArray();

    private void InitOptions(PresetId preset)
    {
        var st = App.Settings;
        PresetBox.ItemsSource = Presets.All.Select(p => new Option(p.Id, p.Name)).ToArray();
        PresetBox.SelectedValue = preset;

        CodecBox.ItemsSource = Opts((VideoCodecChoice.H264, "H.264"), (VideoCodecChoice.H265, "H.265 / HEVC"),
            (VideoCodecChoice.ProRes422LT, "ProRes 422 LT"), (VideoCodecChoice.ProRes422HQ, "ProRes 422 HQ"));
        ContainerBox.ItemsSource = Opts((ContainerChoice.Mp4, "MP4"), (ContainerChoice.Mov, "MOV"), (ContainerChoice.Mkv, "MKV"));
        FpsBox.ItemsSource = Opts((0.0, L.T("Original-Framerate (CFR)", "Original frame rate (CFR)")), (-1.0, L.T("Original-Timing beibehalten (kein CFR)", "Keep original timing (no CFR)")),
            (24.0, "24 fps CFR"), (25.0, "25 fps CFR"), (30.0, "30 fps CFR"), (50.0, "50 fps CFR"), (60.0, "60 fps CFR"),
            (120.0, "120 fps CFR"), (144.0, "144 fps CFR"));
        HeightBox.ItemsSource = Opts((0, "Original"), (2160, "2160p (max.)"), (1440, "1440p (max.)"), (1080, "1080p (max.)"), (720, "720p (max.)"));
        AudioBox.ItemsSource = Opts((AudioChoice.Aac, "AAC"), (AudioChoice.Pcm, L.T("PCM (unkomprimiert)", "PCM (uncompressed)")), (AudioChoice.Copy, L.T("Kopieren (ohne Neukodierung)", "Copy (no re-encode)")), (AudioChoice.None, L.T("Kein Audio", "No audio")));
        AudioRateBox.ItemsSource = Opts((128, "128 kbit/s"), (192, "192 kbit/s"), (256, "256 kbit/s"), (320, "320 kbit/s"));
        EncoderBox.ItemsSource = Opts((EncoderPreference.Auto, L.T("Automatisch (GPU bevorzugt)", "Automatic (prefer GPU)")), (EncoderPreference.Amf, "AMD AMF"),
            (EncoderPreference.Nvenc, "NVIDIA NVENC"), (EncoderPreference.Qsv, "Intel Quick Sync"), (EncoderPreference.Cpu, "CPU (libx264 / libx265)"));

        var c = st.Custom;
        CodecBox.SelectedValue = c.Codec;
        ContainerBox.SelectedValue = c.Container;
        FpsBox.SelectedValue = c.TargetFps;
        if (FpsBox.SelectedIndex < 0) FpsBox.SelectedIndex = 0;
        HeightBox.SelectedValue = c.TargetHeight;
        if (HeightBox.SelectedIndex < 0) HeightBox.SelectedIndex = 0;
        AudioBox.SelectedValue = c.Audio;
        AudioRateBox.SelectedValue = c.AudioBitrateK;
        if (AudioRateBox.SelectedIndex < 0) AudioRateBox.SelectedValue = 320;
        QualitySlider.Value = c.Quality;
        QualityValue.Text = c.Quality.ToString();
        SuffixBox.Text = c.Suffix;
        FrameGenCheck.IsChecked = c.FrameGeneration;
        FooterText.Text = $"© 2026 Rabbit DoesStuff – Raphael Busse · v{AppPaths.Version}";

        EncoderBox.SelectedValue = st.Encoder;
        FallbackCheck.IsChecked = st.AllowCpuFallback;
        PriorityCheck.IsChecked = st.LowPriority;
        SameFolderRadio.IsChecked = st.OutputMode == OutputFolderMode.SameAsSource;
        CustomFolderRadio.IsChecked = st.OutputMode == OutputFolderMode.Custom;
        FolderBox.Text = string.IsNullOrEmpty(st.CustomOutputFolder) ? st.LastOutputFolder : st.CustomOutputFolder;
        OpenFolderCheck.IsChecked = st.OpenFolderWhenDone;
        NotifyCheck.IsChecked = st.ShowNotifications;

        LanguageBox.ItemsSource = Opts(("auto", "Automatisch / Automatic"), ("de", "Deutsch"), ("en", "English"));
        LanguageBox.SelectedValue = string.IsNullOrEmpty(st.Language) ? "auto" : st.Language;
        if (LanguageBox.SelectedIndex < 0) LanguageBox.SelectedIndex = 0;
    }

    private PresetId SelectedPreset => PresetBox.SelectedValue is PresetId p ? p : PresetId.PremiereReady60;

    /// <summary>Reads the UI into the app settings and returns the settings for the selected preset.</summary>
    private ConversionSettings BuildSettings()
    {
        var st = App.Settings;
        if (!_loading)
        {
            var c = st.Custom;
            if (CodecBox.SelectedValue is VideoCodecChoice codec) c.Codec = codec;
            if (ContainerBox.SelectedValue is ContainerChoice cont) c.Container = cont;
            if (FpsBox.SelectedValue is double fps) c.TargetFps = fps;
            if (HeightBox.SelectedValue is int h) c.TargetHeight = h;
            if (AudioBox.SelectedValue is AudioChoice a) c.Audio = a;
            if (AudioRateBox.SelectedValue is int ar) c.AudioBitrateK = ar;
            c.Quality = (int)QualitySlider.Value;
            c.FrameGeneration = FrameGenCheck.IsChecked == true;
            c.Suffix = string.IsNullOrWhiteSpace(SuffixBox.Text) ? "_RVC" : SanitizeSuffix(SuffixBox.Text);
            c.Encoder = EncoderBox.SelectedValue is EncoderPreference ep ? ep : EncoderPreference.Auto;
            Presets.Normalize(c);

            if (EncoderBox.SelectedValue is EncoderPreference pref) st.Encoder = pref;
            st.AllowCpuFallback = FallbackCheck.IsChecked == true;
            st.LowPriority = PriorityCheck.IsChecked == true;
            st.OutputMode = CustomFolderRadio.IsChecked == true ? OutputFolderMode.Custom : OutputFolderMode.SameAsSource;
            st.CustomOutputFolder = FolderBox.Text;
            st.OpenFolderWhenDone = OpenFolderCheck.IsChecked == true;
            st.ShowNotifications = NotifyCheck.IsChecked == true;
            st.LastPreset = SelectedPreset;
        }
        return st.BuildSettings(SelectedPreset);
    }

    private static string SanitizeSuffix(string s)
    {
        foreach (var ch in Path.GetInvalidFileNameChars()) s = s.Replace(ch.ToString(), "");
        return s.Trim();
    }

    private void ApplyPresetUi()
    {
        var p = SelectedPreset;
        PresetDescription.Text = Presets.Get(p).Description;
        CustomPanel.Visibility = p == PresetId.Custom ? Visibility.Visible : Visibility.Collapsed;
        bool prores = p is PresetId.ProRes422HQ or PresetId.ProRes422LT ||
                      (p == PresetId.Custom && CodecBox.SelectedValue is VideoCodecChoice.ProRes422HQ or VideoCodecChoice.ProRes422LT);
        EncoderBox.IsEnabled = !prores;
        QualitySlider.IsEnabled = !prores;
    }

    private void OnSettingChanged(object sender, SelectionChangedEventArgs e) => SettingsChanged();

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageBox.SelectedValue is not string lang) return;
        App.Settings.Language = lang;
        App.Settings.Save();
        LanguageHint.Visibility = Visibility.Visible;
    }
    private void OnOptionClicked(object sender, RoutedEventArgs e) => SettingsChanged();
    private void OnSuffixChanged(object sender, RoutedEventArgs e) => SettingsChanged();

    private void OnQualityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (QualityValue != null) QualityValue.Text = ((int)e.NewValue).ToString();
        SettingsChanged();
    }

    private void SettingsChanged()
    {
        if (_loading) return;
        ApplyPresetUi();
        BuildSettings();
        App.Settings.Save();
        _ctl.RefreshTargets();
    }

    private void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = L.T("Zielordner wählen", "Choose output folder"),
            InitialDirectory = Directory.Exists(FolderBox.Text) ? FolderBox.Text : "",
        };
        if (dlg.ShowDialog(this) == true)
        {
            FolderBox.Text = dlg.FolderName;
            App.Settings.LastOutputFolder = dlg.FolderName;
            CustomFolderRadio.IsChecked = true;
            SettingsChanged();
        }
    }

    // ------------------------------------------------------------------ queue

    private void OnBrowseFiles(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("Videos auswählen", "Select videos"),
            Multiselect = true,
            Filter = "Videos|" + string.Join(";", CommandLine.VideoExtensions.Select(x => "*" + x)) + L.T("|Alle Dateien|*.*", "|All files|*.*"),
        };
        if (dlg.ShowDialog(this) == true) AddFiles(dlg.FileNames);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        DropRect.Stroke = e.Effects == DragDropEffects.Copy ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("Surface3Brush");
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropRect.Stroke = (Brush)FindResource("Surface3Brush");
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            AddFiles(CommandLine.ExpandFiles(paths));
    }

    private static QueueItem? ItemOf(object sender) => (sender as FrameworkElement)?.Tag as QueueItem;

    private void OnAnalyzeItem(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        var w = new AnalyzeWindow { Owner = this };
        w.Show();
        w.AddFiles(new[] { item.Path });
    }

    private void OnRevealItem(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender)?.OutputPath is { } p) App.RevealInExplorer(p);
    }

    private void OnRemoveItem(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) _ctl.Remove(item);
    }

    private void OnClearFinished(object sender, RoutedEventArgs e) => _ctl.ClearFinished();

    private void OnClearAll(object sender, RoutedEventArgs e)
    {
        foreach (var i in _ctl.Items.Where(i => i.State != ItemState.Converting).ToList()) _ctl.Remove(i);
    }

    // ------------------------------------------------------------------ run

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        BuildSettings();
        App.Settings.Save();
        if (CustomFolderRadio.IsChecked == true && string.IsNullOrWhiteSpace(FolderBox.Text))
        {
            OnChooseFolder(sender, e);
            if (string.IsNullOrWhiteSpace(FolderBox.Text)) return;
        }
        if (!_ctl.Items.Any(i => i.State is ItemState.Ready or ItemState.Analyzing or ItemState.Pending))
        {
            // allow converting finished items again with other settings
            foreach (var i in _ctl.Items.Where(i => i.Info != null && i.IsFinished).ToList())
            {
                i.State = ItemState.Ready; i.Progress = 0; i.OutputPath = null; i.Result = null;
                i.StatusText = L.T("Bereit", "Ready"); i.WarningText = "";
            }
            _ctl.RefreshTargets();
        }
        await _ctl.RunAsync();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        _ctl.Cancel();
        CancelButton.IsEnabled = false;
        TotalText.Text = L.T("Breche ab…", "Cancelling…");
    }

    private void OnFinished(RunSummary s)
    {
        if (_closeAfterCancel)
        {
            Close();
            return;
        }
        App.AnnounceFinished(s);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_ctl.IsRunning) return;
        var r = MessageBox.Show(this, L.T("Eine Konvertierung läuft noch. Abbrechen und schließen?", "A conversion is still running. Cancel and close?"), "Rabbit’s Video Converter",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        e.Cancel = true;
        if (r == MessageBoxResult.Yes)
        {
            _closeAfterCancel = true;
            _ctl.Cancel();
        }
    }

    private void UpdateStatus()
    {
        int n = _ctl.Items.Count;
        EmptyHint.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueHeader.Text = n == 0 ? L.T("WARTESCHLANGE", "QUEUE") : L.T($"WARTESCHLANGE · {n}", $"QUEUE · {n}");
        TotalText.Text = _ctl.TotalText;
        SpeedText.Text = _ctl.SpeedText;
        TotalBar.Value = _ctl.TotalProgress;
        StartButton.IsEnabled = !_ctl.IsRunning && n > 0;
        CancelButton.IsEnabled = _ctl.IsRunning;
        PresetBox.IsEnabled = !_ctl.IsRunning;
        Title = _ctl.IsRunning ? $"{_ctl.TotalProgress:P0} · Rabbit’s Video Converter" : "Rabbit’s Video Converter";
    }

    private void ShowCaps(EncoderCapabilities caps)
    {
        EncoderText.Text = caps.Summary;
        EncoderDot.Fill = caps.HardwareFamilies().Any() ? (Brush)FindResource("SuccessBrush") : (Brush)FindResource("WarningBrush");
        EncoderText.ToolTip = caps.FfmpegVersion;
    }

    private async void OnRedetect(object sender, RoutedEventArgs e)
    {
        EncoderText.Text = L.T("Encoder werden erkannt…", "Detecting encoders…");
        EncoderDetector.ResetCache();
        try
        {
            var caps = await Task.Run(() => EncoderDetector.DetectAsync(forceRefresh: true));
            ShowCaps(caps);
        }
        catch (Exception ex) { EncoderText.Text = L.T("Erkennung fehlgeschlagen: ", "Detection failed: ") + ex.Message; }
    }

    // ------------------------------------------------------------------ system

    private void UpdateRegisterButton()
    {
        bool reg = false;
        try { reg = ShellIntegration.IsRegistered(); } catch { }
        RegisterButton.Content = reg ? L.T("Kontextmenü entfernen", "Remove context menu") : L.T("Kontextmenü registrieren", "Register context menu");
    }

    private void OnToggleRegistration(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShellIntegration.IsRegistered()) ShellIntegration.Unregister();
            else ShellIntegration.Register();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Rabbit’s Video Converter", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        UpdateRegisterButton();
    }

    private void OnOpenLogs(object sender, RoutedEventArgs e) => App.OpenLogFolder();

    private void OnDonate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        App.OpenUrl(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    private void OnToggleLog(object sender, RoutedEventArgs e) =>
        LogPanel.Visibility = LogPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void OnLogLine(string line)
    {
        Dispatcher.InvokeAsync(() =>
        {
            _logLines.Enqueue(line);
            while (_logLines.Count > 400) _logLines.Dequeue();
            LogBox.Text = string.Join(Environment.NewLine, _logLines);
            LogBox.ScrollToEnd();
            if (line.Contains(" ERROR ") || line.Contains("FFmpeg-Fehler") || line.Contains("FFmpeg error")) LogButton.Content = "Log ●";
        });
    }
}
