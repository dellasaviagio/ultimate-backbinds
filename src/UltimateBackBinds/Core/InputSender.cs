using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using UltimateBackBinds.UI.Localization;

namespace UltimateBackBinds.Core;

/// <summary>Synthesizes keyboard and mouse input with SendInput.</summary>
public static class InputSender
{
    private const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001, KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_UNICODE = 0x0004, KEYEVENTF_SCANCODE = 0x0008;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004, MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010,
        MOUSEEVENTF_MIDDLEDOWN = 0x0020, MOUSEEVENTF_MIDDLEUP = 0x0040, MOUSEEVENTF_XDOWN = 0x0080, MOUSEEVENTF_XUP = 0x0100, MOUSEEVENTF_WHEEL = 0x0800,
        MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_HWHEEL = 0x1000;
    private const uint XBUTTON1 = 1, XBUTTON2 = 2;
    private const int VK_RETURN = 0x0D;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion U; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    internal static extern uint MapVirtualKey(uint uCode, uint uMapType);

    private const uint MAPVK_VK_TO_VSC_EX = 4;

    /// <summary>
    /// Keys that share their scan code with a numeric-keypad key and differ only by the "extended"
    /// (E0) flag. MapVirtualKey(MAPVK_VK_TO_VSC_EX) does not report E0 for them, so without this list
    /// Left/Right/Up/Down, Home, End, Page Up/Down, Insert and Delete would be sent (and named) as
    /// Num 4/6/8/2, Num 7, Num 1, Num 9/3, Num 0 and Num Del.
    /// </summary>
    private static readonly HashSet<int> ExtendedKeys = new()
    {
        0x21, 0x22, 0x23, 0x24,       // Page Up, Page Down, End, Home
        0x25, 0x26, 0x27, 0x28,       // Left, Up, Right, Down
        0x2D, 0x2E,                   // Insert, Delete
        0x5B, 0x5C, 0x5D,             // Left/Right Windows, Applications
        0x6F, 0x90,                   // Numpad Divide, Num Lock
        0xA3, 0xA5,                   // Right Ctrl, Right Alt
    };

    /// <summary>Scan code (low byte) of a virtual key and whether it is an extended key.</summary>
    internal static uint ScanCode(int vk, out bool extended)
    {
        uint sc = MapVirtualKey((uint)vk, MAPVK_VK_TO_VSC_EX);
        extended = (sc & 0xFF00) == 0xE000 || ExtendedKeys.Contains(vk); // E1 (Pause) is not "extended"
        return sc & 0xFF;
    }

    private static void Send(params INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) != inputs.Length)
            Log.Write($"SendInput falhou (erro {Marshal.GetLastWin32Error()}). A janela em foco pode estar rodando como administrador.");
    }

    /// <summary>Mouse-mode motion is sent about 125 times per second: a failure is logged at most this often.</summary>
    private static readonly TimeSpan MotionFailureLogInterval = TimeSpan.FromSeconds(10);
    private static long _lastMotionFailureLog = long.MinValue;

    /// <summary>
    /// One relative pointer move plus wheel amounts in a single SendInput (mouse mode, spec §3): pixels
    /// are relative (Windows pointer speed and "Enhance pointer precision" still apply); a positive
    /// wheel scrolls up, a positive horizontal wheel scrolls right. Zero parts are left out.
    /// </summary>
    public static void MouseMotion(int dx, int dy, int wheel, int horizontalWheel)
    {
        var inputs = new List<INPUT>(3);
        if (dx != 0 || dy != 0)
            inputs.Add(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = MOUSEEVENTF_MOVE } } });
        if (wheel != 0) inputs.Add(Mouse(MOUSEEVENTF_WHEEL, unchecked((uint)wheel)));
        if (horizontalWheel != 0) inputs.Add(Mouse(MOUSEEVENTF_HWHEEL, unchecked((uint)horizontalWheel)));
        if (inputs.Count == 0) return;
        if (SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>()) == inputs.Count) return;
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastMotionFailureLog) < MotionFailureLogInterval.TotalMilliseconds) return;
        Interlocked.Exchange(ref _lastMotionFailureLog, now);
        Log.Write($"SendInput falhou no modo mouse (erro {Marshal.GetLastWin32Error()}). A janela em foco pode estar rodando como administrador.");
    }

    // Media / browser / volume keys only work as virtual keys; everything else is sent as a
    // scan code because many games read raw scan codes and ignore virtual-key-only input.
    // Pause/Break (0x13) has a two-part E1 scan sequence that a single SendInput scan code cannot
    // express, so it is sent as a virtual key too.
    private static bool IsVirtualOnly(int vk) => vk is (>= 0xA6 and <= 0xB7) or 0x13;

    private static INPUT Key(int vk, bool up)
    {
        var ki = new KEYBDINPUT { wVk = (ushort)vk };
        uint sc = ScanCode(vk, out bool extended);
        if (IsVirtualOnly(vk) || sc == 0)
        {
            ki.dwFlags = KEYEVENTF_EXTENDEDKEY;
        }
        else
        {
            ki.wVk = 0;
            ki.wScan = (ushort)sc;
            ki.dwFlags = KEYEVENTF_SCANCODE;
            if (extended) ki.dwFlags |= KEYEVENTF_EXTENDEDKEY;
        }
        if (up) ki.dwFlags |= KEYEVENTF_KEYUP;
        return new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = ki } };
    }

    private static INPUT Unicode(char c, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0) } },
    };

    private static INPUT Mouse(uint flags, uint data = 0) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion { mi = new MOUSEINPUT { dwFlags = flags, mouseData = data } },
    };

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, out uint value, uint winIni);

    private const uint SPI_GETKEYBOARDSPEED = 0x000A, SPI_GETKEYBOARDDELAY = 0x0016;

    /// <summary>
    /// Windows keyboard repeat settings: delay before the first repeat (0–3 → 250–1000 ms) and the
    /// interval between repeats (speed 0–31 → about 2.5–30 per second). Defaults: 500 ms and ~33 ms.
    /// </summary>
    public static (int DelayMs, int PeriodMs) TypematicTiming()
    {
        int delay = SystemParametersInfo(SPI_GETKEYBOARDDELAY, 0, out uint d, 0) ? (int)(Math.Min(d, 3) + 1) * 250 : 500;
        double perSecond = SystemParametersInfo(SPI_GETKEYBOARDSPEED, 0, out uint s, 0) ? 2.5 + Math.Min(s, 31) * (27.5 / 31) : 30;
        return (delay, Math.Max(30, (int)Math.Round(1000 / perSecond)));
    }

    /// <summary>Re-sends a held key as key-down only, like a keyboard's auto-repeat.</summary>
    public static void KeyRepeat(int vk) => Send(Key(vk, up: false));

    public static void ChordDown(IReadOnlyList<int> keys)
    {
        var list = new INPUT[keys.Count];
        for (int i = 0; i < keys.Count; i++) list[i] = Key(keys[i], up: false);
        Send(list);
    }

    public static void ChordUp(IReadOnlyList<int> keys)
    {
        var list = new INPUT[keys.Count];
        for (int i = 0; i < keys.Count; i++) list[i] = Key(keys[keys.Count - 1 - i], up: true);
        Send(list);
    }

    public static void Chord(IReadOnlyList<int> keys)
    {
        ChordDown(keys);
        ChordUp(keys);
    }

    public static void TypeText(string text)
    {
        var list = new List<INPUT>();
        foreach (char c in text)
        {
            if (c == '\r') continue;
            if (c == '\n') { list.Add(Key(VK_RETURN, false)); list.Add(Key(VK_RETURN, true)); continue; }
            list.Add(Unicode(c, false));
            list.Add(Unicode(c, true));
        }
        Send(list.ToArray());
    }

    public static void Media(MediaKey key)
    {
        int vk = key switch
        {
            MediaKey.PlayPause => 0xB3,
            MediaKey.Next => 0xB0,
            MediaKey.Previous => 0xB1,
            MediaKey.Stop => 0xB2,
            MediaKey.VolumeUp => 0xAF,
            MediaKey.VolumeDown => 0xAE,
            MediaKey.Mute => 0xAD,
            _ => 0,
        };
        if (vk != 0) Send(Key(vk, false), Key(vk, true));
    }

    public static void MouseDown(MouseAction a) { var i = MouseButton(a, up: false); if (i.HasValue) Send(i.Value); }
    public static void MouseUp(MouseAction a) { var i = MouseButton(a, up: true); if (i.HasValue) Send(i.Value); }

    public static void MouseClick(MouseAction a)
    {
        switch (a)
        {
            case MouseAction.WheelUp: Send(Mouse(MOUSEEVENTF_WHEEL, 120)); break;
            case MouseAction.WheelDown: Send(Mouse(MOUSEEVENTF_WHEEL, unchecked((uint)-120))); break;
            default:
                var down = MouseButton(a, false); var up = MouseButton(a, true);
                if (down.HasValue && up.HasValue) Send(down.Value, up.Value);
                break;
        }
    }

    private static INPUT? MouseButton(MouseAction a, bool up) => a switch
    {
        MouseAction.Left => Mouse(up ? MOUSEEVENTF_LEFTUP : MOUSEEVENTF_LEFTDOWN),
        MouseAction.Right => Mouse(up ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_RIGHTDOWN),
        MouseAction.Middle => Mouse(up ? MOUSEEVENTF_MIDDLEUP : MOUSEEVENTF_MIDDLEDOWN),
        MouseAction.Back => Mouse(up ? MOUSEEVENTF_XUP : MOUSEEVENTF_XDOWN, XBUTTON1),
        MouseAction.Forward => Mouse(up ? MOUSEEVENTF_XUP : MOUSEEVENTF_XDOWN, XBUTTON2),
        _ => null,
    };
}

/// <summary>Mouse-mode input through SendInput (the app's <see cref="IMouseModeOutput"/>).</summary>
public sealed class SystemMouseModeOutput : IMouseModeOutput
{
    public void ButtonDown(MouseModeButton button) => InputSender.MouseDown(ToAction(button));

    public void ButtonUp(MouseModeButton button) => InputSender.MouseUp(ToAction(button));

    public void Motion(int dx, int dy, int wheel, int horizontalWheel) => InputSender.MouseMotion(dx, dy, wheel, horizontalWheel);

    private static MouseAction ToAction(MouseModeButton button) => button switch
    {
        MouseModeButton.Right => MouseAction.Right,
        MouseModeButton.Middle => MouseAction.Middle,
        _ => MouseAction.Left,
    };
}

/// <summary>Human-readable names for virtual-key codes: localised names for the arrows, Page Up/Down,
/// Pause, Print Screen and media keys, the keyboard layout's names for the rest.</summary>
public static class KeyNames
{
    public const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetKeyNameText(int lParam, StringBuilder lpString, int cchSize);

    /// <summary>Ctrl, Shift, Alt or Windows, generic or left/right specific.</summary>
    public static bool IsModifier(int vk) => vk is VK_SHIFT or VK_CONTROL or VK_MENU or VK_LWIN or 0x5C or (>= 0xA0 and <= 0xA5);

    public static string Format(IEnumerable<int> keys) => string.Join(" + ", Map(keys));

    private static IEnumerable<string> Map(IEnumerable<int> keys)
    {
        foreach (var k in keys) yield return Name(k);
    }

    public static string Name(int vk)
    {
        switch (vk)
        {
            case VK_CONTROL: return "Ctrl";
            case VK_SHIFT: return "Shift";
            case VK_MENU: return "Alt";
            case VK_LWIN: return "Win";
            case 0x25: return Localizer.Get("Key.Left");
            case 0x27: return Localizer.Get("Key.Right");
            case 0x26: return Localizer.Get("Key.Up");
            case 0x28: return Localizer.Get("Key.Down");
            case 0x21: return Localizer.Get("Key.PageUp");
            case 0x22: return Localizer.Get("Key.PageDown");
            case 0x13: return Localizer.Get("Key.Pause");
            case 0x2C: return Localizer.Get("Key.PrintScreen");
            case 0xAD: return Labels.Media(MediaKey.Mute);
            case 0xAE: return Labels.Media(MediaKey.VolumeDown);
            case 0xAF: return Labels.Media(MediaKey.VolumeUp);
            case 0xB0: return Labels.Media(MediaKey.Next);
            case 0xB1: return Labels.Media(MediaKey.Previous);
            case 0xB2: return Labels.Media(MediaKey.Stop);
            case 0xB3: return Labels.Media(MediaKey.PlayPause);
        }
        uint sc = InputSender.ScanCode(vk, out bool extended);
        if (sc != 0)
        {
            int lParam = (int)(sc << 16);
            if (extended) lParam |= 1 << 24;
            var sb = new StringBuilder(64);
            if (GetKeyNameText(lParam, sb, sb.Capacity) > 0)
            {
                var s = sb.ToString();
                return s.Length > 1 ? char.ToUpper(s[0]) + s.Substring(1).ToLowerInvariant() : s;
            }
        }
        return System.Windows.Input.KeyInterop.KeyFromVirtualKey(vk).ToString();
    }
}
