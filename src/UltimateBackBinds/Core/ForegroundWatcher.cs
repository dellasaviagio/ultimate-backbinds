using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace UltimateBackBinds.Core;

/// <summary>
/// Reports the process of the foreground window once it has been stable for 300 ms (spec §3 Profile
/// switching). Uses <c>SetWinEventHook(EVENT_SYSTEM_FOREGROUND, WINEVENT_OUTOFCONTEXT)</c> — no
/// polling, no hook DLL — so it must be created and started on the UI thread (the callback arrives
/// through its message loop), and <see cref="ForegroundChanged"/> is raised there.
/// </summary>
public sealed class ForegroundWatcher : IDisposable
{
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    private readonly WinEventProc _proc; // kept alive while the hook exists
    private readonly DispatcherTimer _debounce = new() { Interval = Debounce };
    private IntPtr _hook;

    /// <summary>Process file name of the stable foreground window (null when it could not be read)
    /// and whether it is this app. Raised on the UI thread.</summary>
    public event Action<string?, bool>? ForegroundChanged;

    public ForegroundWatcher()
    {
        _proc = OnWinEvent;
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Report();
        };
    }

    public bool IsRunning => _hook != IntPtr.Zero;

    public void Start()
    {
        if (_hook != IntPtr.Zero) return;
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
        if (_hook == IntPtr.Zero) Log.Write("Troca automática de perfil: não deu para acompanhar a janela em foco.");
        Restart(); // evaluate the current foreground too
    }

    public void Stop()
    {
        _debounce.Stop();
        if (_hook == IntPtr.Zero) return;
        UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_hook == IntPtr.Zero || eventType != EVENT_SYSTEM_FOREGROUND) return; // a late callback after Stop
        Restart();
    }

    /// <summary>Alt+Tab passes through other windows: only a foreground kept for 300 ms counts.</summary>
    private void Restart()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    private void Report()
    {
        try
        {
            // No foreground window (e.g. while the foreground changes, or a minimized game) is not
            // "leaving the program": nothing is reported. Null is kept for an unreadable process.
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return;
            uint pid = WindowProcesses.ProcessIdOf(hwnd);
            if (pid == 0) return;
            bool own = pid == (uint)Environment.ProcessId;
            ForegroundChanged?.Invoke(own ? null : WindowProcesses.ImageName(pid), own);
        }
        catch (Exception ex)
        {
            Log.Write("Troca automática de perfil: erro ao avaliar a janela em foco: " + ex.Message);
        }
    }

    public void Dispose() => Stop();

    private delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventProc lpfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
}

/// <summary>A program with a visible window ("Adicionar programa…").</summary>
public sealed record RunningProgram(string Name, string WindowTitle);

/// <summary>Process names of windows (Win32).</summary>
public static class WindowProcesses
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int GW_OWNER = 4;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x80;
    private const int DWMWA_CLOAKED = 14;

    public static uint ProcessIdOf(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }

    /// <summary>
    /// Executable file name of a process (e.g. "game.exe"), or null when it cannot be read (e.g. a
    /// protected process), which the switching rules treat as "no match".
    /// </summary>
    public static string? ImageName(uint pid)
    {
        if (pid == 0) return null;
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            int size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? ProgramNames.Normalize(buffer.ToString(0, size)) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>Programs (other than this app) with a visible top-level window, one entry per name,
    /// sorted by name.</summary>
    public static IReadOnlyList<RunningProgram> ListVisible()
    {
        var found = new Dictionary<string, RunningProgram>(StringComparer.OrdinalIgnoreCase);
        uint own = (uint)Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            try
            {
                if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;
                if ((GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) != 0) return true;
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
                int length = GetWindowTextLength(hwnd);
                if (length == 0) return true;
                uint pid = ProcessIdOf(hwnd);
                if (pid == own) return true;
                var title = new StringBuilder(length + 1);
                GetWindowText(hwnd, title, title.Capacity);
                if (ImageName(pid) is string name && !found.ContainsKey(name))
                    found[name] = new RunningProgram(name, title.ToString());
            }
            catch (Exception)
            {
                // a window that went away meanwhile
            }
            return true;
        }, IntPtr.Zero);
        return found.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, int cmd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
