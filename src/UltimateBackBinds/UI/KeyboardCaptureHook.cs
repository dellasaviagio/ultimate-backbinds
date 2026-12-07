using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace UltimateBackBinds.UI;

/// <summary>
/// Low-level keyboard hook used only while a shortcut is being recorded. It swallows physical key
/// presses system-wide, so combinations such as Win, Win+Tab or Alt+Tab are recorded instead of
/// opening the Start menu or switching windows. Secure combinations (Ctrl+Alt+Del, Win+L) are
/// handled by Windows before any hook and cannot be captured.
///
/// Safety rules: a key-up is swallowed only if its key-down was swallowed (so no key is left
/// "stuck" in the system), keys already held when the hook starts pass through untouched,
/// and injected input (including our own) is never touched. Must be created on a thread with a
/// message loop (the UI thread); the callback runs on that thread.
/// </summary>
internal sealed class KeyboardCaptureHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    private const uint LLKHF_INJECTED = 0x10;

    private readonly LowLevelKeyboardProc _proc; // kept alive for the lifetime of the hook
    private readonly HashSet<int> _swallowed = new();
    private readonly HashSet<int> _heldAtStart = new();
    private IntPtr _hook;
    private volatile bool _stopped;

    /// <summary>Raised for each swallowed key event: virtual-key code and whether it is a press.</summary>
    public event Action<int, bool>? KeyEvent;

    public KeyboardCaptureHook()
    {
        for (int vk = 1; vk < 256; vk++)
            if ((GetAsyncKeyState(vk) & 0x8000) != 0) _heldAtStart.Add(vk);

        _proc = Callback;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_stopped)
        {
            var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int vk = (int)data.vkCode;
            int msg = (int)wParam;
            bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            bool up = msg is WM_KEYUP or WM_SYSKEYUP;
            bool injected = (data.flags & LLKHF_INJECTED) != 0;

            if (!injected && (down || up))
            {
                if (_heldAtStart.Contains(vk))
                {
                    if (up) _heldAtStart.Remove(vk);
                }
                else if (down)
                {
                    _swallowed.Add(vk);
                    Raise(vk, true);
                    return (IntPtr)1;
                }
                else if (_swallowed.Remove(vk))
                {
                    Raise(vk, false);
                    return (IntPtr)1;
                }
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private void Raise(int vk, bool down)
    {
        // Never let an exception escape into the hook chain.
        try { KeyEvent?.Invoke(vk, down); }
        catch { }
    }

    public void Dispose()
    {
        _stopped = true; // from here on every key passes through, even before the unhook completes
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
