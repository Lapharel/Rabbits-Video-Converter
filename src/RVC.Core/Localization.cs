using System.Globalization;

namespace RVC.Core;

/// <summary>Minimal bilingual text helper (German / English). The language is fixed at startup.</summary>
public static class L
{
    public static bool German { get; private set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";

    /// <summary>"auto", "de" or "en".</summary>
    public static void Apply(string? language)
    {
        German = language?.ToLowerInvariant() switch
        {
            "de" => true,
            "en" => false,
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de",
        };
    }

    public static string T(string de, string en) => German ? de : en;
}
