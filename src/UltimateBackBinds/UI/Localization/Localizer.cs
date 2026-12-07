using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Markup;

namespace UltimateBackBinds.UI.Localization;

/// <summary>
/// Looks up user-facing text in the string tables (<see cref="PortugueseStrings"/>,
/// <see cref="EnglishStrings"/>, <see cref="SpanishStrings"/>). The language is resolved once at
/// start, before any window or tray text exists; a key missing from a table falls back to
/// Portuguese and never shows the key name. The tables are immutable, so lookups are thread-safe.
/// </summary>
public static class Localizer
{
    private static readonly IReadOnlyDictionary<string, string> PortugueseTable = Build(PortugueseStrings.Entries);
    private static readonly IReadOnlyDictionary<string, string> EnglishTable = Build(EnglishStrings.Entries);
    private static readonly IReadOnlyDictionary<string, string> SpanishTable = Build(SpanishStrings.Entries);

    private static bool _initialized;

    /// <summary>Language of this session.</summary>
    public static AppLanguage Language { get; private set; } = AppLanguage.Portuguese;

    /// <summary>The Windows display language at start, before this app changed the thread culture
    /// ("Seguir o Windows" is resolved against it).</summary>
    public static CultureInfo WindowsUiCulture { get; private set; } = CultureInfo.CurrentUICulture;

    /// <summary>
    /// Resolves the session language from the "Idioma" setting and applies its culture to this
    /// thread, new threads and WPF elements. Call once, on the UI thread, before any UI is created.
    /// </summary>
    public static void Initialize(string? setting)
    {
        if (_initialized) return;
        _initialized = true;
        WindowsUiCulture = CultureInfo.CurrentUICulture;
        Language = LanguageSetting.Resolve(setting, WindowsUiCulture);

        var culture = LanguageSetting.CultureFor(Language, CultureInfo.CurrentCulture);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        try
        {
            // WPF formats bound values with the element's Language (en-US by default); it is inherited,
            // so text elements (Run…) follow their parent.
            FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
                new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(culture.IetfLanguageTag)));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Cosmetic only: the app formats its own text with the thread culture set above.
        }
    }

    /// <summary>Text of <paramref name="key"/> in the session language.</summary>
    public static string Get(string key) => GetIn(Language, key);

    /// <summary>Text of <paramref name="key"/> in <paramref name="language"/> (Portuguese when that
    /// table lacks it; empty, never the key name, when no table has it). Named apart from
    /// Get(key) so a language can never be taken for a format argument.</summary>
    public static string GetIn(AppLanguage language, string key)
    {
        if (Table(language).TryGetValue(key, out var text)) return text;
        return PortugueseTable.TryGetValue(key, out var reference) ? reference : "";
    }

    /// <summary>Formatted text of <paramref name="key"/> ({0}, {1}… placeholders) in the session language.</summary>
    public static string Format(string key, params object?[] args) => FormatIn(Language, key, args);

    /// <summary>Formatted text of <paramref name="key"/> in <paramref name="language"/>.</summary>
    public static string FormatIn(AppLanguage language, string key, params object?[] args)
    {
        try
        {
            return string.Format(CultureInfo.CurrentCulture, GetIn(language, key), args);
        }
        catch (FormatException)
        {
            // A broken translation must not take a dialog down: use the reference text.
            try { return string.Format(CultureInfo.CurrentCulture, GetIn(AppLanguage.Portuguese, key), args); }
            catch (FormatException) { return GetIn(AppLanguage.Portuguese, key); }
        }
    }

    /// <summary>The fixed base profile (stored as "Padrão") as shown in the session language.</summary>
    public static string DefaultProfileName => Get("Profile.DefaultName");

    /// <summary>
    /// True when <paramref name="name"/> is one of the default profile's display names in any
    /// language ("Padrão", "Default", "Predeterminado"), ignoring case: no other profile may use them.
    /// </summary>
    public static bool IsReservedProfileName(string name) =>
        Enum.GetValues<AppLanguage>()
            .Select(language => GetIn(language, "Profile.DefaultName"))

            .Any(reserved => reserved.Equals(name.Trim(), StringComparison.CurrentCultureIgnoreCase));

    private static IReadOnlyDictionary<string, string> Table(AppLanguage language) => language switch
    {
        AppLanguage.English => EnglishTable,
        AppLanguage.Spanish => SpanishTable,
        _ => PortugueseTable,
    };

    /// <summary>First entry wins for a duplicated key (LocalizationCheck reports duplicates).</summary>
    private static IReadOnlyDictionary<string, string> Build((string Key, string Value)[] entries)
    {
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
            if (!string.IsNullOrEmpty(value)) table.TryAdd(key, value);
        return table;
    }
}
