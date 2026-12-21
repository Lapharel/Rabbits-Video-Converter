using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using RVC.Core;

namespace RVC.App;

/// <summary>Windows that can receive additional files (Explorer multi-selection, drag &amp; drop on the exe).</summary>
public interface IFileReceiver
{
    void AddFiles(IReadOnlyList<string> files);
}

public partial class App : Application
{
    internal static AppSettings Settings { get; private set; } = new();

    private SingleInstance? _instance;
    private IFileReceiver? _receiver;
    private readonly List<string> _buffer = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Logger.Error("Unbehandelt: " + ex.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, ex) => { Logger.Error("Task: " + ex.Exception); ex.SetObserved(); };

        Logger.Cleanup();
        var cl = CommandLine.Parse(e.Args);
        Settings = AppSettings.Load();
        L.Apply(Settings.Language);

        // ---------------- installer hooks
        if (cl.Mode is LaunchMode.Register or LaunchMode.Unregister)
        {
            int code = 0;
            try
            {
                if (cl.Mode == LaunchMode.Register) ShellIntegration.Register();
                else ShellIntegration.Unregister();
                if (!cl.Silent)
                    MessageBox.Show(cl.Mode == LaunchMode.Register ? L.T("Kontextmenü registriert.", "Context menu registered.") : L.T("Kontextmenü entfernt.", "Context menu removed."),
                        "Rabbit’s Video Converter", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                code = 1;
                Logger.Error("Registry: " + ex);
                if (!cl.Silent) MessageBox.Show(ex.Message, "Rabbit’s Video Converter", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            Shutdown(code);
            return;
        }

        // ---------------- multi-selection: Explorer starts one process per file → merge into the first one
        _instance = new SingleInstance(cl.InstanceKey);
        if (!_instance.IsPrimary)
        {
            if (await _instance.ForwardAsync(cl.Files))
            {
                Shutdown(0);
                return;
            }
            Logger.Warn(L.T("Primäre Instanz nicht erreichbar – starte eigenständig.", "Primary instance not reachable – starting standalone."));
        }

        if (!FfTools.TryLocate(out var err))
        {
            MessageBox.Show(err + L.T("\n\nBitte RVC neu installieren (FFmpeg wird mitgeliefert).", "\n\nPlease reinstall RVC (FFmpeg is included)."), "Rabbit’s Video Converter",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _instance.FilesReceived += files => Dispatcher.InvokeAsync(() => Receive(files));
        _instance.StartServer();
        _buffer.AddRange(cl.Files);

        // give the sibling processes of a multi-selection a moment to hand over their files
        if (cl.Mode != LaunchMode.Main) await Task.Delay(450);

        Window window = cl.Mode switch
        {
            LaunchMode.Quick => new QuickWindow(cl.Preset, null),
            LaunchMode.ConvertTo => new ConvertToWindow(),
            LaunchMode.Custom => new MainWindow(PresetId.Custom),
            LaunchMode.Analyze => new AnalyzeWindow(),
            _ => new MainWindow(Settings.LastPreset),
        };
        _receiver = (IFileReceiver)window;
        window.Show();
        ShutdownMode = ShutdownMode.OnLastWindowClose;

        var initial = CommandLine.ExpandFiles(_buffer);
        _buffer.Clear();
        if (initial.Count > 0) _receiver.AddFiles(initial);
    }

    /// <summary>Lets a window take over file hand-over (e.g. Convert to… → quick window).</summary>
    internal void SetReceiver(IFileReceiver receiver) => _receiver = receiver;

    private void Receive(IReadOnlyList<string> files)
    {
        if (_receiver == null)
        {
            _buffer.AddRange(files);
            return;
        }
        var expanded = CommandLine.ExpandFiles(files);
        if (expanded.Count > 0) _receiver.AddFiles(expanded);
        if (_receiver is Window w)
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Settings.Save();
        _instance?.Dispose();
        base.OnExit(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Logger.Error("UI: " + e.Exception);
        MessageBox.Show(L.T("Unerwarteter Fehler:\n", "Unexpected error:\n") + e.Exception.Message + L.T("\n\nDetails im Log: ", "\n\nDetails in the log: ") + Logger.CurrentFile,
            "Rabbit’s Video Converter", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    // ---------------------------------------------------------------- helpers shared by the windows

    internal static void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
        }
        catch (Exception ex) { Logger.Warn("Explorer: " + ex.Message); }
    }

    public const string DonateUrl = "https://www.paypal.com/paypalme/raphaelbusse";

    internal static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Warn("URL: " + ex.Message); }
    }

    internal static void OpenLogFolder()
    {
        Directory.CreateDirectory(AppPaths.LogDir);
        RevealInExplorer(File.Exists(Logger.CurrentFile) ? Logger.CurrentFile : AppPaths.LogDir);
    }

    /// <summary>Notification + optional "open output folder" after a batch.</summary>
    internal static void AnnounceFinished(RunSummary s)
    {
        if (s.Total == 0) return;
        if (Settings.ShowNotifications)
        {
            string title = s.Failed > 0 ? L.T("RVC – Konvertierung mit Fehlern", "RVC – conversion finished with errors") : s.Cancelled > 0 ? L.T("RVC – abgebrochen", "RVC – cancelled") : L.T("RVC – Konvertierung fertig", "RVC – conversion finished");
            string text = L.T($"{s.Succeeded} von {s.Total} Datei(en) fertig", $"{s.Succeeded} of {s.Total} file(s) done") +
                          (s.Warnings > 0 ? L.T($", {s.Warnings} mit Hinweisen", $", {s.Warnings} with notes") : "") +
                          (s.Failed > 0 ? L.T($", {s.Failed} fehlgeschlagen", $", {s.Failed} failed") : "") +
                          $" · {Fmt.Eta(s.Elapsed)}";
            Notifier.Show(title, text, s.LastOutput, s.Failed > 0);
        }
        if (Settings.OpenFolderWhenDone && s.LastOutput != null && s.Cancelled == 0)
            RevealInExplorer(s.LastOutput);
    }
}
