using System;
using System.Collections.Generic;
using System.Linq;
using UltimateBackBinds.Core;

// ShortcutRecorderCheck — offline assertions for the "Gravar atalho" capture rules (spec §2 "Shortcut
// capture", configuration schema Keys). Pure computation on Core/ShortcutRecorder.cs.
// Exit code 0 only if every assertion passes.
static class Program
{
    private static int _failures;
    private static int _checks;

    private const int Ctrl = 0x11, Shift = 0x10, Alt = 0x12, Win = 0x5B, Esc = 0x1B;
    private const int LCtrl = 0xA2, RShift = 0xA1, RWin = 0x5C;
    private const int B = 0x42, C = 0x43, K = 0x4B, F11 = 0x7A, F12 = 0x7B, Tab = 0x09;

    private static void Check(string name, bool ok, string detail = "")
    {
        _checks++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  -- " + detail : "")}");
        if (!ok) _failures++;
    }

    private static string Show(IEnumerable<int> keys) => string.Join(" + ", keys.Select(k => $"0x{k:X2}"));

    /// <summary>Feeds (vk, down) events; returns the keys at Finished, or null when cancelled/unfinished.</summary>
    private static (List<int>? Keys, ShortcutRecorderResult Last) Run(params (int Vk, bool Down)[] events)
    {
        var r = new ShortcutRecorder();
        var last = ShortcutRecorderResult.Ignored;
        foreach (var (vk, down) in events)
        {
            last = r.Key(vk, down);
            if (last == ShortcutRecorderResult.Finished) return (r.Keys.ToList(), last);
            if (last == ShortcutRecorderResult.Cancelled) return (null, last);
        }
        return (null, last);
    }

    private static void Expect(string name, int[] expected, params (int Vk, bool Down)[] events)
    {
        var (keys, last) = Run(events);
        Check(name, keys != null && keys.SequenceEqual(expected), keys == null ? $"no result ({last})" : Show(keys));
    }

    private static (int, bool) D(int vk) => (vk, true);
    private static (int, bool) U(int vk) => (vk, false);

    private static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        // Classic shortcuts still record as before.
        Expect("modifier + key: Ctrl + C", new[] { Ctrl, C }, D(LCtrl), D(C), U(C), U(LCtrl));
        Expect("modifiers are ordered Ctrl, Shift, Alt, Win whatever the press order", new[] { Ctrl, Shift, Alt, Win, Tab },
            D(RWin), D(Alt), D(RShift), D(LCtrl), D(Tab), U(Tab));
        Expect("modifier only: Shift", new[] { Shift }, D(RShift), U(RShift));
        Expect("modifiers only: Ctrl + Alt", new[] { Ctrl, Alt }, D(Ctrl), D(Alt), U(Alt));
        Expect("single key: F11", new[] { F11 }, D(F11), U(F11));

        // Any keys combine (user request 2026-12-08).
        Expect("two letters: B + C", new[] { B, C }, D(B), D(C), U(B));
        Expect("press order is kept: C + B", new[] { C, B }, D(C), D(B), U(C));
        Expect("function keys: F11 + F12", new[] { F11, F12 }, D(F11), D(F12), U(F12));
        Expect("modifier + two keys: Ctrl + K + C", new[] { Ctrl, K, C }, D(Ctrl), D(K), D(C), U(C));
        Expect("a modifier pressed after the keys still comes first", new[] { Shift, B, C }, D(B), D(C), D(Shift), U(B));
        Expect("auto-repeat of a held key is not recorded twice", new[] { B, C }, D(B), D(B), D(B), D(C), D(C), U(C));
        Expect("left and right Ctrl together give one Ctrl", new[] { Ctrl, B }, D(LCtrl), D(0xA3), D(B), U(B));
        Expect("auto-repeat of a held modifier is not recorded twice", new[] { Ctrl, B }, D(LCtrl), D(LCtrl), D(Ctrl), D(B), U(B));

        // Finishing and cancelling.
        var (escKeys, escLast) = Run(D(B), D(Esc));
        Check("Esc cancels even with keys held", escKeys == null && escLast == ShortcutRecorderResult.Cancelled, escLast.ToString());
        var (preKeys, preLast) = Run(U(B));
        Check("a release before any press is ignored", preKeys == null && preLast == ShortcutRecorderResult.Ignored, preLast.ToString());
        var (heldKeys, heldLast) = Run(D(Ctrl), U(B));
        Check("releasing a key held before the capture, with only modifiers down, does not finish",
            heldKeys == null && heldLast == ShortcutRecorderResult.Ignored, heldLast.ToString());

        var r = new ShortcutRecorder();
        r.Key(Ctrl, true);
        r.Key(B, true);
        Check("\"Usar Esc\" adds Esc after the held keys", r.WithEscape().SequenceEqual(new[] { Ctrl, B, Esc }), Show(r.WithEscape()));
        r.Clear();
        Check("Clear forgets the partial shortcut", r.Keys.Count == 0 && !r.HasMainKey);
        Check("after Clear a release does not finish", r.Key(B, false) == ShortcutRecorderResult.Ignored);
        Check("vk 0 is ignored", r.Key(0, true) == ShortcutRecorderResult.Ignored && r.Keys.Count == 0);
        r.Key(Shift, true);
        Check("only modifiers so far: no main key", !r.HasMainKey && r.Keys.SequenceEqual(new[] { Shift }));
        Check("a key press reports Changed", r.Key(F12, true) == ShortcutRecorderResult.Changed && r.HasMainKey);
        Check("ModifierVk folds the left/right variants",
            ShortcutRecorder.ModifierVk(0xA3) == Ctrl && ShortcutRecorder.ModifierVk(0xA0) == Shift &&
            ShortcutRecorder.ModifierVk(0xA5) == Alt && ShortcutRecorder.ModifierVk(RWin) == Win && ShortcutRecorder.ModifierVk(B) == null);

        Console.WriteLine();
        if (_failures == 0)
        {
            Console.WriteLine($"ALL PASS ({_checks} checks)");
            return 0;
        }
        Console.WriteLine($"{_failures} of {_checks} checks FAILED");
        return 1;
    }
}
