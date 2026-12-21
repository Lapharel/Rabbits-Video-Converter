using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace RVC.Core;

/// <summary>
/// Registers the cascading Explorer context menu per user (HKCU – no admin rights, no shell extension DLL,
/// no background process). On Windows 11 the entries appear in the classic menu ("Weitere Optionen anzeigen").
/// </summary>
[SupportedOSPlatform("windows")]
public static class ShellIntegration
{
    public const string VerbKey = "RabbitsVideoConverter";
    private const string ClassesRoot = @"Software\Classes\SystemFileAssociations\";
    private const int SeparatorBefore = 0x20; // ECF_SEPARATORBEFORE

    private sealed record Entry(string Key, string Text, string Args, string Icon, int Flags = 0);

    private static Entry[] Entries(string exe) => new[]
    {
        new Entry("a_quick60", "Convert here – Premiere Ready (60 FPS)", "--quick premiere60", $"\"{exe}\",0"),
        new Entry("b_quick30", "Convert here – Premiere Ready (30 FPS)", "--quick premiere30", $"\"{exe}\",0"),
        new Entry("bb_smooth60", "Smooth – Frame Generation (60 FPS)", "--quick smooth60", $"\"{exe}\",0"),
        new Entry("c_convertto", "Convert to…", "--convert-to", "shell32.dll,-16801", SeparatorBefore),
        new Entry("d_custom", "Custom Settings", "--custom", "shell32.dll,-16826"),
        new Entry("e_analyze", "Analyze Video", "--analyze", "imageres.dll,-5323"),
    };

    public static void Register(string? exePath = null)
    {
        string exe = exePath ?? Environment.ProcessPath ?? throw new InvalidOperationException(L.T("Pfad der Anwendung unbekannt.", "Application path unknown."));
        foreach (var ext in CommandLine.VideoExtensions)
        {
            using var verb = Registry.CurrentUser.CreateSubKey(ClassesRoot + ext + @"\shell\" + VerbKey, writable: true);
            verb.SetValue("MUIVerb", "Rabbit’s Video Converter");
            verb.SetValue("Icon", $"\"{exe}\",0");
            verb.SetValue("SubCommands", "");             // cascading menu → entries come from the nested "shell" key
            verb.SetValue("MultiSelectModel", "Player");  // show for any number of selected files

            using var shell = verb.CreateSubKey("shell", writable: true);
            foreach (var e in Entries(exe))
            {
                using var item = shell.CreateSubKey(e.Key, writable: true);
                item.SetValue("MUIVerb", e.Text);
                item.SetValue("Icon", e.Icon);
                item.SetValue("MultiSelectModel", "Player");
                if (e.Flags != 0) item.SetValue("CommandFlags", e.Flags, RegistryValueKind.DWord);
                using var cmd = item.CreateSubKey("command", writable: true);
                cmd.SetValue("", $"\"{exe}\" {e.Args} \"%1\"");
            }
        }
        NotifyShell();
        Logger.Info(L.T($"Kontextmenü registriert für {CommandLine.VideoExtensions.Length} Dateitypen ({exe}).", $"Context menu registered for {CommandLine.VideoExtensions.Length} file types ({exe})."));
    }

    public static void Unregister()
    {
        foreach (var ext in CommandLine.VideoExtensions)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(ClassesRoot + ext + @"\shell\" + VerbKey, throwOnMissingSubKey: false); }
            catch (Exception ex) { Logger.Warn($"Registry-Eintrag {ext} nicht entfernt: {ex.Message}"); }
        }
        NotifyShell();
        Logger.Info(L.T("Kontextmenü entfernt.", "Context menu removed."));
    }

    public static bool IsRegistered()
    {
        using var k = Registry.CurrentUser.OpenSubKey(ClassesRoot + @".mp4\shell\" + VerbKey + @"\shell\a_quick60\command");
        return k != null;
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    private static void NotifyShell()
    {
        try { SHChangeNotify(0x08000000 /*SHCNE_ASSOCCHANGED*/, 0x0000 /*SHCNF_IDLIST*/, IntPtr.Zero, IntPtr.Zero); } catch { }
    }
}
