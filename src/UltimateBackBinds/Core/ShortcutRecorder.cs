using System.Collections.Generic;
using System.Linq;

namespace UltimateBackBinds.Core;

/// <summary>What a key event did to the recording.</summary>
public enum ShortcutRecorderResult { Ignored, Changed, Finished, Cancelled }

/// <summary>
/// Turns key events into a keyboard shortcut ("Gravar atalho", spec §2 "Shortcut capture"). The
/// modifiers come first, folded to their generic codes, in the order Ctrl, Shift, Alt, Win. Every other
/// key follows in the order it was first pressed, so a shortcut can combine any keys: B + C, F11 + F12,
/// Ctrl + K + C. A modifier-only shortcut (just Shift) is allowed. The recording finishes on the first
/// release after a press, and Esc cancels it. No Win32 or WPF here; the capture dialog feeds it.
/// </summary>
public sealed class ShortcutRecorder
{
    public const int VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12, VkLeftWin = 0x5B, VkEscape = 0x1B;

    private readonly SortedSet<int> _modifiers = new(Comparer<int>.Create((a, b) => Order(a).CompareTo(Order(b))));
    private readonly List<int> _keys = new();
    private bool _anyPressed;

    /// <summary>The shortcut so far: modifiers, then the other keys in press order.</summary>
    public IReadOnlyList<int> Keys => _modifiers.Concat(_keys).ToList();

    /// <summary>At least one key that is not a modifier was pressed.</summary>
    public bool HasMainKey => _keys.Count > 0;

    /// <summary>Applies a key event (virtual-key code; left/right modifier variants allowed).</summary>
    public ShortcutRecorderResult Key(int vk, bool down)
    {
        if (vk == 0) return ShortcutRecorderResult.Ignored;
        if (down)
        {
            if (vk == VkEscape) return ShortcutRecorderResult.Cancelled;
            _anyPressed = true;
            if (ModifierVk(vk) is int modifier)
            {
                if (!_modifiers.Add(modifier)) return ShortcutRecorderResult.Ignored; // auto-repeat
            }
            else if (_keys.Contains(vk))
            {
                return ShortcutRecorderResult.Ignored; // auto-repeat of a key already recorded
            }
            else
            {
                _keys.Add(vk);
            }
            return ShortcutRecorderResult.Changed;
        }

        // Record on the first release after something was pressed here. A key held before the capture
        // started and released while only modifiers are down does not finish it.
        if (!_anyPressed) return ShortcutRecorderResult.Ignored;
        return HasMainKey || ModifierVk(vk) != null ? ShortcutRecorderResult.Finished : ShortcutRecorderResult.Ignored;
    }

    /// <summary>The shortcut so far with Esc added ("Usar Esc").</summary>
    public List<int> WithEscape() => Keys.Append(VkEscape).ToList();

    /// <summary>Forgets the partial shortcut (the capture paused).</summary>
    public void Clear()
    {
        _modifiers.Clear();
        _keys.Clear();
        _anyPressed = false;
    }

    private static int Order(int vk) => vk switch
    {
        VkControl => 0,
        VkShift => 1,
        VkMenu => 2,
        VkLeftWin => 3,
        _ => 9,
    };

    /// <summary>Folds left/right variants into the generic modifier codes used in the configuration.</summary>
    public static int? ModifierVk(int vk) => vk switch
    {
        0x11 or 0xA2 or 0xA3 => VkControl,
        0x10 or 0xA0 or 0xA1 => VkShift,
        0x12 or 0xA4 or 0xA5 => VkMenu,
        0x5B or 0x5C => VkLeftWin,
        _ => null,
    };
}
