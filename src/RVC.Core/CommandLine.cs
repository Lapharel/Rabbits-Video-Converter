namespace RVC.Core;

public enum LaunchMode { Main, Quick, ConvertTo, Custom, Analyze, Register, Unregister }

/// <summary>
/// Command line of RVC.exe:
///   RVC.exe [files…]                         → main window (also drag &amp; drop onto the exe)
///   RVC.exe --quick premiere60|premiere30 f   → small progress window, convert next to source
///   RVC.exe --convert-to f                    → preset + target folder picker
///   RVC.exe --custom f                        → main window with custom settings
///   RVC.exe --analyze f                       → analysis window
///   RVC.exe --register | --unregister [--silent]
/// </summary>
public sealed class CommandLine
{
    public LaunchMode Mode { get; private set; } = LaunchMode.Main;
    public PresetId Preset { get; private set; } = PresetId.PremiereReady60;
    public List<string> Files { get; } = new();
    public bool Silent { get; private set; }

    /// <summary>Key for the single-instance group: all Explorer invocations of the same menu entry are merged.</summary>
    public string InstanceKey => Mode == LaunchMode.Quick ? $"quick-{Presets.Get(Preset).CliName}" : Mode.ToString().ToLowerInvariant();

    public static CommandLine Parse(IReadOnlyList<string> args)
    {
        var c = new CommandLine();
        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i];
            switch (a.ToLowerInvariant())
            {
                case "--quick":
                    c.Mode = LaunchMode.Quick;
                    if (i + 1 < args.Count && Presets.FromCli(args[i + 1]) is { } p) { c.Preset = p; i++; }
                    break;
                case "--convert-to": c.Mode = LaunchMode.ConvertTo; break;
                case "--custom": c.Mode = LaunchMode.Custom; c.Preset = PresetId.Custom; break;
                case "--analyze": c.Mode = LaunchMode.Analyze; break;
                case "--register": c.Mode = LaunchMode.Register; break;
                case "--unregister": c.Mode = LaunchMode.Unregister; break;
                case "--silent": c.Silent = true; break;
                default:
                    if (!a.StartsWith("--")) c.Files.Add(a);
                    break;
            }
        }
        return c;
    }

    public static readonly string[] VideoExtensions =
    {
        ".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v", ".wmv", ".flv", ".ts", ".mts", ".m2ts",
        ".mpg", ".mpeg", ".3gp", ".ogv", ".vob", ".mxf", ".f4v", ".divx", ".asf"
    };

    public static bool IsVideoFile(string path) =>
        VideoExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Expands folders (top level) and filters to existing video files.</summary>
    public static List<string> ExpandFiles(IEnumerable<string> paths)
    {
        var result = new List<string>();
        foreach (var p in paths)
        {
            try
            {
                if (Directory.Exists(p))
                    result.AddRange(Directory.EnumerateFiles(p).Where(IsVideoFile).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                else if (File.Exists(p))
                    result.Add(Path.GetFullPath(p));
            }
            catch { /* inaccessible */ }
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
