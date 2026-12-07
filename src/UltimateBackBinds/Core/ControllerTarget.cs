using System;
using System.Collections.Generic;
using System.Linq;

namespace UltimateBackBinds.Core;

/// <summary>
/// Standard controller buttons an extra button can be remapped to ("Botão do controle"), in Xbox
/// naming. The names are stored in config.json; the firmware codes live in
/// <see cref="Device.ControllerConfigLayout"/>.
/// </summary>
public enum ControllerTarget { A, B, X, Y, LB, RB, LT, RT, L3, R3, View, Menu, Up, Down, Left, Right }

public static class ControllerTargets
{
    public static readonly ControllerTarget[] All = Enum.GetValues<ControllerTarget>();

    /// <summary>Short label shown on the toggle buttons and chips (arrows for the D-pad).</summary>
    public static string Label(ControllerTarget t) => t switch
    {
        ControllerTarget.Up => "↑",
        ControllerTarget.Down => "↓",
        ControllerTarget.Left => "←",
        ControllerTarget.Right => "→",
        _ => t.ToString(),
    };

    /// <summary>Known names in canonical order, without duplicates; unknown names are dropped.</summary>
    public static List<string> Normalize(IEnumerable<string?>? names) =>
        Parse(names).Select(t => t.ToString()).ToList();

    /// <summary>Targets named in the list (case-insensitive), in canonical order, unknown names ignored.</summary>
    public static List<ControllerTarget> Parse(IEnumerable<string?>? names)
    {
        var set = new HashSet<ControllerTarget>();
        if (names != null)
            foreach (var name in names)
                if (name != null && ByName.TryGetValue(name.Trim(), out var t))
                    set.Add(t);
        return All.Where(set.Contains).ToList();
    }

    // Exact names only (Enum.TryParse would also accept numbers and "A, B").
    private static readonly Dictionary<string, ControllerTarget> ByName =
        All.ToDictionary(t => t.ToString(), StringComparer.OrdinalIgnoreCase);

    /// <summary>"L3 + R3".</summary>
    public static string Format(IEnumerable<string?>? names) => string.Join(" + ", Parse(names).Select(Label));
}
