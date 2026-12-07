using System;
using System.Windows.Markup;

namespace UltimateBackBinds.UI.Localization;

/// <summary>
/// XAML access to the string tables: <c>Text="{loc:Localize Common.Settings}"</c>. The language is
/// fixed for the session (resolved before any window is created), so the text is resolved once.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocalizeExtension : MarkupExtension
{
    public LocalizeExtension()
    {
    }

    public LocalizeExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => Localizer.Get(Key);
}
