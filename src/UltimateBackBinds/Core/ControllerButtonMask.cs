using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace UltimateBackBinds.Core;

/// <summary>
/// Names of the bits in the dongle's 32-bit "read keys" button mask (post-mapping, spec §3 Profile
/// switching). Used to record and show the profile-switch combination. Pure: no Win32, no WPF.
/// </summary>
public static class ControllerButtonMask
{
    /// <summary>Known buttons in display order ("View + Menu", "L4 + R4").</summary>
    public static readonly IReadOnlyList<(string Name, uint Bit)> Buttons = new (string, uint)[]
    {
        ("A", 0x2000), ("B", 0x1000), ("X", 0x10), ("Y", 0x20),
        ("LB", 0x400), ("RB", 0x800), ("LT", 0x4000), ("RT", 0x8000),
        ("L3", 0x2), ("R3", 0x4), ("View", 0x8), ("Menu", 0x1),
        ("Share", 0x10000), ("Home", 0x20000),
        ("Up", 0x200), ("Down", 0x100), ("Left", 0x80), ("Right", 0x40),
        ("PR", 0x02000000), ("PL", 0x04000000), ("L4", 0x00200000), ("R4", 0x40000000),
    };

    /// <summary>Every bit that has a name; other bits are ignored.</summary>
    public static readonly uint KnownBits = Buttons.Aggregate(0u, (all, b) => all | b.Bit);

    /// <summary>Smallest number of buttons a profile-switch combination must have.</summary>
    public const int MinComboButtons = 2;

    /// <summary>Only the named bits of a mask.</summary>
    public static uint Known(uint mask) => mask & KnownBits;

    /// <summary>How many named buttons the mask has.</summary>
    public static int CountKnown(uint mask) => BitOperations.PopCount(Known(mask));

    /// <summary>
    /// A stored combination: its named bits, or 0 (off) when fewer than <see cref="MinComboButtons"/>
    /// named buttons remain.
    /// </summary>
    public static uint NormalizeCombo(uint mask) => CountKnown(mask) >= MinComboButtons ? Known(mask) : 0;

    /// <summary>Names of the named buttons in the mask, in display order.</summary>
    public static IReadOnlyList<string> Names(uint mask) =>
        Buttons.Where(b => (mask & b.Bit) != 0).Select(b => b.Name).ToList();

    /// <summary>"View + Menu"; empty for no named button.</summary>
    public static string Format(uint mask) => string.Join(" + ", Names(mask));
}
