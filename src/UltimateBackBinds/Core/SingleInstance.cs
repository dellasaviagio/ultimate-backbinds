using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace UltimateBackBinds.Core;

/// <summary>
/// Single-instance guard plus "show your window" and "exit" signals (the exit signal lets the
/// installer and uninstaller close a running copy through its normal exit path). The kernel objects get an explicit
/// security descriptor so a normal instance can still reach an elevated one (and vice versa);
/// with the default descriptor an elevated instance's objects are unreachable from a normal one.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = "UltimateBackBinds.SingleInstance";
    private const string ShowEventName = "UltimateBackBinds.ShowWindow";
    private const string ExitEventName = "UltimateBackBinds.Exit";

    /// <summary>Command-line switch: ask a running copy to exit and wait for it (installer use).</summary>
    public const string ExitArg = "--exit";

    // Authenticated users: full access; mandatory label Medium (no-write-up) so medium-integrity
    // processes may signal objects created by an elevated instance.
    private const string Sddl = "D:(A;;GA;;;AU)(A;;GA;;;SY)S:(ML;;NW;;;ME)";

    private const int ErrorAlreadyExists = 183;

    private SafeWaitHandle? _mutex;
    private readonly NativeEvent _showEvent;
    private readonly NativeEvent _exitEvent;

    private SingleInstance(SafeWaitHandle? mutex, NativeEvent showEvent, NativeEvent exitEvent)
    {
        _mutex = mutex;
        _showEvent = showEvent;
        _exitEvent = exitEvent;
    }

    /// <summary>True when this process owns the instance; false when another one is running.</summary>
    public bool IsFirst => _mutex != null;

    /// <summary>Auto-reset event the running instance waits on to show its window.</summary>
    public WaitHandle ShowRequested => _showEvent;

    /// <summary>Auto-reset event the running instance waits on to exit normally.</summary>
    public WaitHandle ExitRequested => _exitEvent;

    /// <summary>
    /// Claims the instance. With <paramref name="waitForPrevious"/>, keeps retrying for up to
    /// 20 s so a relaunch (e.g. elevated) can take over from the instance that is exiting.
    /// </summary>
    public static SingleInstance Acquire(bool waitForPrevious)
    {
        var deadline = DateTime.UtcNow.AddSeconds(waitForPrevious ? 20 : 0);
        SafeWaitHandle? mutex;
        while (true)
        {
            mutex = Create(isMutex: true, MutexName, out bool existed);
            if (mutex != null && !existed) break;
            mutex?.Dispose();
            mutex = null;
            if (DateTime.UtcNow >= deadline) break;
            Thread.Sleep(250);
        }

        var ev = Create(isMutex: false, ShowEventName, out _);
        var exit = Create(isMutex: false, ExitEventName, out _);
        return new SingleInstance(mutex,
            new NativeEvent(ev ?? new SafeWaitHandle(IntPtr.Zero, false)),
            new NativeEvent(exit ?? new SafeWaitHandle(IntPtr.Zero, false)));
    }

    /// <summary>
    /// Asks the running instance (if any) to exit through its normal exit path and waits until it
    /// has released the instance, up to <paramref name="timeout"/>. True when no instance is left.
    /// </summary>
    public static bool RequestExit(TimeSpan timeout)
    {
        if (!InstanceExists()) return true;
        // Open only: creating the objects here could make a copy starting right now believe another
        // instance is running and quit.
        using (var exit = OpenEventW(EventModifyState, false, ExitEventName))
        {
            if (exit.IsInvalid) return false; // a copy without the exit signal (older version)
            SetEvent(exit);
        }
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            Thread.Sleep(250);
            if (!InstanceExists()) return true;
        }
        return false;
    }

    private static bool InstanceExists()
    {
        using var mutex = OpenMutexW(Synchronize, false, MutexName);
        return !mutex.IsInvalid || Marshal.GetLastWin32Error() == ErrorAccessDenied;
    }

    /// <summary>Asks the running instance to show its window.</summary>
    public void SignalShow()
    {
        if (!_showEvent.SafeWaitHandle.IsInvalid) SetEvent(_showEvent.SafeWaitHandle);
    }

    /// <summary>Lets a replacing instance take over before this process has fully exited.</summary>
    public void Release()
    {
        _mutex?.Dispose();
        _mutex = null;
    }

    public void Dispose()
    {
        Release();
        _showEvent.Dispose();
        _exitEvent.Dispose();
    }

    // ------------------------------------------------------------------ native

    private const int ErrorAccessDenied = 5;
    private const uint Synchronize = 0x00100000;
    private const uint EventModifyState = 0x0002;

    /// <summary>Parsed once and kept for the process lifetime.</summary>
    private static readonly IntPtr Descriptor =
        ConvertStringSecurityDescriptorToSecurityDescriptorW(Sddl, 1, out var sd, IntPtr.Zero) ? sd : IntPtr.Zero;

    /// <summary>
    /// Creates or opens a named mutex/event. Tries the explicit descriptor first and falls back to
    /// the default one. Access denied means the object exists but belongs to an instance we cannot
    /// open (e.g. an older elevated version): reported as existing, with no handle.
    /// </summary>
    private static SafeWaitHandle? Create(bool isMutex, string name, out bool existed)
    {
        foreach (var descriptor in new[] { Descriptor, IntPtr.Zero })
        {
            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                lpSecurityDescriptor = descriptor,
                bInheritHandle = false,
            };
            var handle = isMutex ? CreateMutexW(ref sa, false, name) : CreateEventW(ref sa, false, false, name);
            int error = Marshal.GetLastWin32Error();
            if (!handle.IsInvalid)
            {
                existed = error == ErrorAlreadyExists;
                return handle;
            }
            handle.Dispose();
            if (error == ErrorAccessDenied)
            {
                existed = true;
                return null;
            }
        }
        existed = false;
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public bool bInheritHandle;
    }

    private sealed class NativeEvent : WaitHandle
    {
        public NativeEvent(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out IntPtr descriptor, IntPtr size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateMutexW(ref SECURITY_ATTRIBUTES attributes, bool initialOwner, string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateEventW(ref SECURITY_ATTRIBUTES attributes, bool manualReset, bool initialState, string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle OpenMutexW(uint desiredAccess, bool inheritHandle, string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle OpenEventW(uint desiredAccess, bool inheritHandle, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetEvent(SafeWaitHandle handle);
}
