using System;
using System.Windows;
using Microsoft.Win32;
using UltimateBackBinds.Core;

namespace UltimateBackBinds.UI;

/// <summary>
/// Applies the light or dark look: WPF's Fluent theme for the standard controls plus our own
/// palette dictionary (UI/Themes/*.xaml, referenced through DynamicResource). "System" follows the
/// Windows app theme and reacts when it changes.
/// </summary>
internal static class ThemeManager
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static AppTheme _mode = AppTheme.System;
    private static ResourceDictionary? _palette;
    private static bool _listening;

    public static void Apply(AppTheme mode)
    {
        _mode = mode;
        if (!_listening)
        {
            _listening = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
        Update();
    }

    public static void Shutdown()
    {
        if (!_listening) return;
        _listening = false;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || _mode != AppTheme.System) return;
        Application.Current?.Dispatcher.BeginInvoke(Update);
    }

    private static bool SystemUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int v && v != 0;
        }
        catch
        {
            return false;
        }
    }

    private static void Update()
    {
        var app = Application.Current;
        if (app == null) return;

        bool light = _mode == AppTheme.Light || (_mode == AppTheme.System && SystemUsesLightTheme());
        app.ThemeMode = light ? ThemeMode.Light : ThemeMode.Dark;

        var palette = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/UI/Themes/{(light ? "Light" : "Dark")}.xaml", UriKind.Absolute),
        };
        var merged = app.Resources.MergedDictionaries;
        if (_palette != null) merged.Remove(_palette);
        merged.Add(palette);
        _palette = palette;
    }
}
