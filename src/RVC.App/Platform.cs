using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using RVC.Core;

namespace RVC.App;

/// <summary>
/// One process per menu entry: later processes forward their file paths through a named pipe
/// and exit immediately. No permanent background process – the pipe lives only as long as the window.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    public bool IsPrimary { get; }
    public event Action<List<string>>? FilesReceived;

    public SingleInstance(string key)
    {
        string user = new string(Environment.UserName.Where(char.IsLetterOrDigit).ToArray());
        _mutex = new Mutex(true, $@"Local\RVC_{user}_{key}", out bool created);
        IsPrimary = created;
        _pipeName = $"RVC_{user}_{key}";
    }

    public void StartServer()
    {
        if (IsPrimary) _ = Task.Run(ServerLoopAsync);
    }

    private async Task ServerLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(_pipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                var connected = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connected));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Logger.Warn("Pipe: " + ex.Message);
                await Task.Delay(200).ConfigureAwait(false);
            }
            finally
            {
                server?.Dispose();
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream stream)
    {
        try
        {
            using (stream)
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                var files = new List<string>();
                string? line;
                while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                    if (line.Length > 0) files.Add(line);
                if (files.Count > 0) FilesReceived?.Invoke(files);
            }
        }
        catch (Exception ex) { Logger.Warn("Pipe-Client: " + ex.Message); }
    }

    public async Task<bool> ForwardAsync(IEnumerable<string> files)
    {
        var list = files.Select(f => { try { return Path.GetFullPath(f); } catch { return f; } }).ToList();
        var until = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < until)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                await client.ConnectAsync(1000);
                using var writer = new StreamWriter(client, new UTF8Encoding(false));
                foreach (var f in list) await writer.WriteLineAsync(f);
                await writer.FlushAsync();
                return true;
            }
            catch
            {
                await Task.Delay(150);
            }
        }
        return false;
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (IsPrimary)
        {
            try { _mutex.ReleaseMutex(); } catch { /* not owned by this thread */ }
        }
        _mutex.Dispose();
    }
}

internal static class Native
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Dark title bar (Win10 20H1+) and anthracite caption colour (Win11).</summary>
    public static void ApplyDarkTitleBar(Window w)
    {
        w.SourceInitialized += (_, _) =>
        {
            try
            {
                var h = new WindowInteropHelper(w).Handle;
                int on = 1;
                if (DwmSetWindowAttribute(h, 20, ref on, sizeof(int)) != 0)
                    DwmSetWindowAttribute(h, 19, ref on, sizeof(int));
                int caption = 0x00211D1C; // COLORREF 0x00BBGGRR → #1C1D21
                DwmSetWindowAttribute(h, 35, ref caption, sizeof(int));
            }
            catch { /* older Windows: default title bar */ }
        };
    }
}

/// <summary>Windows notification via a temporary tray icon (shown as toast on Windows 10/11, no background process).</summary>
internal static class Notifier
{
    public static void Show(string title, string text, string? revealPath, bool error)
    {
        try
        {
            var icon = new System.Windows.Forms.NotifyIcon
            {
                Icon = LoadIcon(),
                Visible = true,
                Text = "Rabbit’s Video Converter",
            };
            icon.BalloonTipClicked += (_, _) => { if (revealPath != null) App.RevealInExplorer(revealPath); };
            icon.ShowBalloonTip(6000, title, text, error ? System.Windows.Forms.ToolTipIcon.Error : System.Windows.Forms.ToolTipIcon.Info);

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                icon.Visible = false;
                icon.Dispose();
            };
            timer.Start();
            Application.Current.Exit += (_, _) => { try { icon.Visible = false; icon.Dispose(); } catch { } };
        }
        catch (Exception ex)
        {
            Logger.Warn("Benachrichtigung: " + ex.Message);
        }
    }

    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (path != null)
            {
                var ico = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (ico != null) return ico;
            }
        }
        catch { }
        return System.Drawing.SystemIcons.Application;
    }
}

/// <summary>Value/label pair for combo boxes.</summary>
public sealed record Option(object Value, string Label);

/// <summary>XAML text in two languages: Text="{l:T De='Hallo', En='Hello'}".</summary>
[System.Windows.Markup.MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : System.Windows.Markup.MarkupExtension
{
    public string De { get; set; } = "";
    public string En { get; set; } = "";
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(De, En);
}
