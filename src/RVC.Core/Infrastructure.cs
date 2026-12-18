using System.Text.Json;
using System.Text.Json.Serialization;

namespace RVC.Core;

public static class AppPaths
{
    public static string RoamingDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RVC");
    public static string LocalDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RVC");
    public static string LogDir => Path.Combine(LocalDataDir, "logs");
    public const string Version = "1.0.0";
}

public static class OutputNaming
{
    /// <summary>Builds "&lt;name&gt;&lt;suffix&gt;.ext" in the target folder, never colliding with existing files or the source.</summary>
    public static string BuildOutputPath(string input, string? outputDir, string suffix, string extension)
    {
        var dir = string.IsNullOrWhiteSpace(outputDir) ? Path.GetDirectoryName(Path.GetFullPath(input))! : outputDir;
        var name = Path.GetFileNameWithoutExtension(input) + suffix;
        return MakeUnique(Path.Combine(dir, name + extension), input);
    }

    public static string MakeUnique(string path, string? source = null)
    {
        var dir = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var candidate = path;
        int i = 2;
        while (File.Exists(candidate) ||
               (source != null && string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase)))
        {
            candidate = Path.Combine(dir, $"{stem} ({i++}){ext}");
        }
        return candidate;
    }
}

public enum OutputFolderMode { SameAsSource, Custom }

public sealed class AppSettings
{
    public OutputFolderMode OutputMode { get; set; } = OutputFolderMode.SameAsSource;
    public string CustomOutputFolder { get; set; } = "";
    public string LastOutputFolder { get; set; } = "";
    public bool OpenFolderWhenDone { get; set; }
    public bool ShowNotifications { get; set; } = true;
    /// <summary>UI language: "auto" (Windows language), "de" or "en". Applied on next start.</summary>
    public string Language { get; set; } = "auto";
    public bool LowPriority { get; set; } = true;
    public EncoderPreference Encoder { get; set; } = EncoderPreference.Auto;
    public bool AllowCpuFallback { get; set; } = true;
    public PresetId LastPreset { get; set; } = PresetId.PremiereReady60;
    public ConversionSettings Custom { get; set; } = new() { Preset = PresetId.Custom, TargetFps = 0, Suffix = "_RVC" };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string FilePath => Path.Combine(AppPaths.RoamingDir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOpts) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            Logger.Warn(L.T("Einstellungen konnten nicht gelesen werden: ", "Could not read settings: ") + ex.Message);
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.RoamingDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Warn(L.T("Einstellungen konnten nicht gespeichert werden: ", "Could not save settings: ") + ex.Message);
        }
    }

    /// <summary>Settings for a preset with the user's global encoder choices applied.</summary>
    public ConversionSettings BuildSettings(PresetId id)
    {
        var s = Presets.Create(id, Custom);
        if (id != PresetId.Custom && s.Encoder != EncoderPreference.Cpu) s.Encoder = Encoder;
        s.AllowCpuFallback = AllowCpuFallback;
        Presets.Normalize(s);
        return s;
    }

    /// <summary>Resolves the output folder for a source file (null = same folder).</summary>
    public string? ResolveOutputDir()
    {
        if (OutputMode == OutputFolderMode.Custom && !string.IsNullOrWhiteSpace(CustomOutputFolder))
        {
            Directory.CreateDirectory(CustomOutputFolder);
            return CustomOutputFolder;
        }
        return null;
    }
}

public static class Logger
{
    private static readonly object Lock = new();
    public static event Action<string>? LineLogged;

    public static string CurrentFile => Path.Combine(AppPaths.LogDir, $"rvc-{DateTime.Now:yyyyMMdd}.log");

    public static void Info(string msg) => Write("INFO ", msg);
    public static void Warn(string msg) => Write("WARN ", msg);
    public static void Error(string msg) => Write("ERROR", msg);

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss} {level} {msg}";
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.LogDir);
                File.AppendAllText(CurrentFile, line + Environment.NewLine);
            }
            catch { /* logging must never crash the app */ }
        }
        LineLogged?.Invoke(line);
    }

    /// <summary>Deletes log files older than the given number of days.</summary>
    public static void Cleanup(int days = 14)
    {
        try
        {
            if (!Directory.Exists(AppPaths.LogDir)) return;
            foreach (var f in Directory.GetFiles(AppPaths.LogDir, "rvc-*.log"))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-days)) File.Delete(f);
        }
        catch { }
    }
}
