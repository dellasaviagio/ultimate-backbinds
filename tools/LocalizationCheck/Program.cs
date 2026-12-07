using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UltimateBackBinds.UI.Localization;

// LocalizationCheck — offline assertions on the UI string tables (spec §2 Language, §3 Localisation).
// Pure computation on the linked table files plus a text scan of the app's source for key usage;
// it never touches Windows settings, the configuration, the log or a HID device.
// Usage: LocalizationCheck [path to src/UltimateBackBinds]  (found automatically when omitted).
// Exit code 0 only if every assertion passes.
static class Program
{
    private static int _failures;
    private static int _checks;

    private static void Check(string name, bool ok, string detail = "")
    {
        _checks++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  -- " + detail : "")}");
        if (!ok) _failures++;
    }

    private static readonly (string Name, (string Key, string Value)[] Entries)[] Tables =
    {
        ("pt", PortugueseStrings.Entries),
        ("en", EnglishStrings.Entries),
        ("es", SpanishStrings.Entries),
    };

    /// <summary>Stored name of the default profile (config contract, Core/Config.cs Profile.DefaultName).</summary>
    private const string StoredDefaultProfileName = "Padrão";

    private static readonly Regex KeyShape = new(@"^[A-Z][A-Za-z]*\.[A-Z][A-Za-z0-9]*$", RegexOptions.CultureInvariant);

    /// <summary>{0}, {1,5}, {0:d}… (escaped {{ }} are not placeholders).</summary>
    private static readonly Regex Placeholder = new(@"(?<!\{)\{(\d+)(,-?\d+)?(:[^{}]*)?\}(?!\})", RegexOptions.CultureInvariant);

    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var maps = new Dictionary<string, Dictionary<string, string>>();
        foreach (var (name, entries) in Tables) maps[name] = TableChecks(name, entries);

        var reference = maps["pt"];
        foreach (var (name, _) in Tables.Skip(1)) SameKeys(name, maps[name], reference);
        Placeholders(maps);
        DefaultProfileNames(maps);
        LanguageNames(maps);
        SourceUsage(reference, args.Length > 0 ? args[0] : null);

        Console.WriteLine();
        Console.WriteLine($"{reference.Count} keys × {Tables.Length} languages");
        if (_failures == 0)
        {
            Console.WriteLine($"ALL PASS ({_checks} checks)");
            return 0;
        }
        Console.WriteLine($"{_failures} of {_checks} checks FAILED");
        return 1;
    }

    // ------------------------------------------------------------------ per table

    private static Dictionary<string, string> TableChecks(string name, (string Key, string Value)[] entries)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var duplicates = new List<string>();
        foreach (var (key, value) in entries)
            if (!map.TryAdd(key, value)) duplicates.Add(key);
        Check($"{name}: no duplicate keys", duplicates.Count == 0, string.Join(", ", duplicates));

        var malformed = entries.Select(e => e.Key).Where(k => !KeyShape.IsMatch(k)).ToList();
        Check($"{name}: keys are Area.Name", malformed.Count == 0, string.Join(", ", malformed));

        var empty = entries.Where(e => string.IsNullOrWhiteSpace(e.Value)).Select(e => e.Key).ToList();
        Check($"{name}: no empty values", empty.Count == 0, string.Join(", ", empty));

        var untrimmed = entries.Where(e => e.Value != e.Value.Trim()).Select(e => e.Key).ToList();
        Check($"{name}: no leading/trailing spaces", untrimmed.Count == 0, string.Join(", ", untrimmed));

        // Every value must be usable with string.Format (balanced braces, valid placeholders).
        var broken = new List<string>();
        foreach (var (key, value) in entries)
        {
            int count = Placeholder.Matches(value).Select(m => int.Parse(m.Groups[1].Value) + 1).DefaultIfEmpty(0).Max();
            try { string.Format(value, Enumerable.Repeat((object)"x", Math.Max(count, 1)).ToArray()); }
            catch (FormatException) { broken.Add(key); }
        }
        Check($"{name}: every value is a valid format string", broken.Count == 0, string.Join(", ", broken));
        return map;
    }

    private static void SameKeys(string name, Dictionary<string, string> table, Dictionary<string, string> reference)
    {
        var missing = reference.Keys.Where(k => !table.ContainsKey(k)).ToList();
        var extra = table.Keys.Where(k => !reference.ContainsKey(k)).ToList();
        Check($"{name}: has every pt key", missing.Count == 0, string.Join(", ", missing));
        Check($"{name}: no key outside pt", extra.Count == 0, string.Join(", ", extra));
    }

    // ------------------------------------------------------------------ across tables

    private static string PlaceholderSignature(string value) =>
        string.Join(" ", Placeholder.Matches(value).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal));

    private static void Placeholders(Dictionary<string, Dictionary<string, string>> maps)
    {
        var reference = maps["pt"];
        foreach (var (name, _) in Tables.Skip(1))
        {
            var table = maps[name];
            var mismatched = reference.Keys
                .Where(k => table.ContainsKey(k) && PlaceholderSignature(table[k]) != PlaceholderSignature(reference[k]))
                .Select(k => $"{k} [{PlaceholderSignature(reference[k])}] vs [{PlaceholderSignature(table[k])}]")
                .ToList();
            Check($"{name}: placeholders identical to pt per key", mismatched.Count == 0, string.Join("; ", mismatched));
        }
        // Placeholders of a key are consecutive from {0}, so no argument is silently dropped.
        var gaps = reference
            .Where(kv =>
            {
                var used = Placeholder.Matches(kv.Value).Select(m => int.Parse(m.Groups[1].Value)).Distinct().OrderBy(i => i).ToList();
                return used.Count > 0 && (used[0] != 0 || used[^1] != used.Count - 1);
            })
            .Select(kv => kv.Key)
            .ToList();
        Check("pt: placeholders are consecutive from {0}", gaps.Count == 0, string.Join(", ", gaps));
    }

    private static void DefaultProfileNames(Dictionary<string, Dictionary<string, string>> maps)
    {
        var names = Tables.Select(t => maps[t.Name].GetValueOrDefault("Profile.DefaultName") ?? "").ToList();
        Check("default profile: display name in every language", names.All(n => n.Trim().Length > 0), string.Join(" / ", names));
        Check("default profile: display names distinct (ignoring case)",
            names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == names.Count, string.Join(" / ", names));
        Check("default profile: pt display name equals the stored name \"Padrão\"",
            maps["pt"].GetValueOrDefault("Profile.DefaultName") == StoredDefaultProfileName);
        Check("default profile: display names fit the 40-character profile name limit", names.All(n => n.Length <= 40));
    }

    /// <summary>Each language is named in its own language, identically in every table.</summary>
    private static void LanguageNames(Dictionary<string, Dictionary<string, string>> maps)
    {
        foreach (var key in new[] { "Language.Portuguese", "Language.English", "Language.Spanish" })
        {
            var values = Tables.Select(t => maps[t.Name].GetValueOrDefault(key) ?? "").Distinct().ToList();
            Check($"{key}: same in every table", values.Count == 1, string.Join(" / ", values));
        }
    }

    // ------------------------------------------------------------------ source usage

    /// <summary>A string literal shaped like a key ("Area.Name"); doc-comment cref="…" is not one.</summary>
    private static readonly Regex CSharpLiteral = new("(?<!cref=)\"([A-Z][A-Za-z]*\\.[A-Z][A-Za-z0-9]*)\"", RegexOptions.CultureInvariant);
    private static readonly Regex XamlUsage = new(@"\{loc:Localize\s+(?:Key=)?([A-Za-z]+\.[A-Za-z0-9]+)\s*\}", RegexOptions.CultureInvariant);
    /// <summary>Localizer.Get("key"…), Localizer.Format("key"…), Localizer.GetIn(language, "key"…),
    /// Localizer.FormatIn(language, "key"…).</summary>
    private static readonly Regex LocalizerCall =
        new("Localizer\\.(?:(?:Get|Format)\\(|(?:GetIn|FormatIn)\\([^,()]*,)\\s*\"([^\"]*)\"", RegexOptions.CultureInvariant);

    private static void SourceUsage(Dictionary<string, string> reference, string? root)
    {
        root ??= FindSourceRoot();
        bool found = root != null && File.Exists(Path.Combine(root, "UltimateBackBinds.csproj"));
        Check("app source found (src/UltimateBackBinds)", found, root ?? "not found; pass the path as the first argument");
        if (!found) return;

        var areas = reference.Keys.Select(k => k[..k.IndexOf('.')]).ToHashSet(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var callKeys = new HashSet<string>(StringComparer.Ordinal);
        var tableFiles = new[] { "PortugueseStrings.cs", "EnglishStrings.cs", "SpanishStrings.cs" };
        int files = 0;
        foreach (var file in Directory.EnumerateFiles(root!, "*.*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root!, file);
            var first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            if (first is "bin" or "obj") continue;
            var ext = Path.GetExtension(file);
            if (ext is not (".cs" or ".xaml")) continue;
            if (tableFiles.Contains(Path.GetFileName(file))) continue;
            files++;
            var text = File.ReadAllText(file);
            foreach (Match m in XamlUsage.Matches(text)) used.Add(m.Groups[1].Value);
            if (ext == ".cs")
            {
                foreach (Match m in CSharpLiteral.Matches(text))
                    if (areas.Contains(m.Groups[1].Value[..m.Groups[1].Value.IndexOf('.')])) used.Add(m.Groups[1].Value);
                foreach (Match m in LocalizerCall.Matches(text)) callKeys.Add(m.Groups[1].Value);
            }
        }
        Check("source files scanned", files > 0, $"{files} files");

        var missing = used.Concat(callKeys).Distinct().Where(k => !reference.ContainsKey(k)).OrderBy(k => k).ToList();
        Check("every key used in the source exists in pt", missing.Count == 0, string.Join(", ", missing));
        var unused = reference.Keys.Where(k => !used.Contains(k) && !callKeys.Contains(k)).OrderBy(k => k).ToList();
        Check("every pt key is used in the source", unused.Count == 0, string.Join(", ", unused));
    }

    /// <summary>Walks up from the tool's folder to the project root that holds src/UltimateBackBinds.</summary>
    private static string? FindSourceRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "UltimateBackBinds");
            if (File.Exists(Path.Combine(candidate, "UltimateBackBinds.csproj"))) return candidate;
        }
        return null;
    }
}
