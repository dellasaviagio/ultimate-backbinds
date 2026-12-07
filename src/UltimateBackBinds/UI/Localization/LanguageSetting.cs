using System;
using System.Globalization;

namespace UltimateBackBinds.UI.Localization;

/// <summary>
/// The "Idioma" setting as stored in config.json ("System", "pt", "en" or "es") and its resolution
/// to a UI language and culture (spec §2 Language).
/// </summary>
public static class LanguageSetting
{
    public const string System = "System";
    public const string Portuguese = "pt";
    public const string English = "en";
    public const string Spanish = "es";

    /// <summary>Settings in the order of the "Idioma" drop-down.</summary>
    public static readonly string[] All = { System, Portuguese, English, Spanish };

    /// <summary>A known setting (case-insensitive) in its stored form; anything else is "System".</summary>
    public static string Normalize(string? value)
    {
        var trimmed = (value ?? "").Trim();
        foreach (var setting in All)
            if (setting.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                return setting;
        return System;
    }

    /// <summary>
    /// The language for a setting. "System" follows the Windows display language:
    /// pt* → Portuguese, es* → Spanish, en* and every other language → English.
    /// </summary>
    public static AppLanguage Resolve(string? setting, CultureInfo windowsUiCulture) => Normalize(setting) switch
    {
        Portuguese => AppLanguage.Portuguese,
        English => AppLanguage.English,
        Spanish => AppLanguage.Spanish,
        _ => FromCulture(windowsUiCulture),
    };

    private static AppLanguage FromCulture(CultureInfo culture) => culture.TwoLetterISOLanguageName switch
    {
        "pt" => AppLanguage.Portuguese,
        "es" => AppLanguage.Spanish,
        _ => AppLanguage.English,
    };

    /// <summary>Two-letter code of a language ("pt", "en", "es").</summary>
    public static string Code(AppLanguage language) => language switch
    {
        AppLanguage.English => English,
        AppLanguage.Spanish => Spanish,
        _ => Portuguese,
    };

    /// <summary>
    /// Culture used for dates and numbers: the user's own regional culture when it is of the same
    /// language (keeps their regional format), otherwise a representative culture of the language.
    /// </summary>
    public static CultureInfo CultureFor(AppLanguage language, CultureInfo userCulture)
    {
        if (userCulture.TwoLetterISOLanguageName == Code(language) && !userCulture.IsNeutralCulture) return userCulture;
        string name = language switch
        {
            AppLanguage.English => "en-US",
            AppLanguage.Spanish => "es-419",
            _ => "pt-BR",
        };
        try
        {
            return CultureInfo.GetCultureInfo(name);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.GetCultureInfo(Code(language));
        }
    }
}
