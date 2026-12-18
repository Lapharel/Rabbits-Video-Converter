using System.Windows;
using RVC.Core;

namespace RVC.App;

/// <summary>"Convert to…": choose format and destination, then hand over to the small progress window.</summary>
public partial class ConvertToWindow : Window, IFileReceiver
{
    private readonly List<string> _files = new();

    public ConvertToWindow()
    {
        InitializeComponent();
        Native.ApplyDarkTitleBar(this);
        PresetList.ItemsSource = Presets.All;
        PresetList.SelectedItem = Presets.Get(App.Settings.LastPreset);

        var last = App.Settings.LastOutputFolder;
        if (!string.IsNullOrWhiteSpace(last) && Directory.Exists(last))
        {
            LastRadio.Content = L.T("Zuletzt verwendet: ", "Last used: ") + last;
            LastRadio.ToolTip = last;
        }
        else LastRadio.Visibility = Visibility.Collapsed;
    }

    public void AddFiles(IReadOnlyList<string> files)
    {
        foreach (var f in files)
            if (!_files.Contains(f, StringComparer.OrdinalIgnoreCase)) _files.Add(f);
        FilesText.Text = _files.Count == 1 ? Path.GetFileName(_files[0]) : L.T($"{_files.Count} Dateien ausgewählt", $"{_files.Count} files selected");
        FilesText.ToolTip = string.Join("\n", _files);
    }

    private void OnStart(object sender, RoutedEventArgs e)
    {
        if (PresetList.SelectedItem is not PresetDescriptor preset || _files.Count == 0) return;

        string? dir = null;
        if (LastRadio.IsChecked == true) dir = App.Settings.LastOutputFolder;
        else if (ChooseRadio.IsChecked == true)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Zielordner wählen", "Choose output folder") };
            if (dlg.ShowDialog(this) != true) return;
            dir = dlg.FolderName;
        }
        if (dir != null) App.Settings.LastOutputFolder = dir;
        App.Settings.LastPreset = preset.Id;
        App.Settings.Save();

        Window next;
        if (preset.Id == PresetId.Custom)
        {
            // custom settings need the full window
            if (dir != null)
            {
                App.Settings.OutputMode = OutputFolderMode.Custom;
                App.Settings.CustomOutputFolder = dir;
            }
            next = new MainWindow(PresetId.Custom);
        }
        else next = new QuickWindow(preset.Id, dir);

        next.Show();
        ((IFileReceiver)next).AddFiles(_files.ToList());
        ((App)Application.Current).SetReceiver((IFileReceiver)next);
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
