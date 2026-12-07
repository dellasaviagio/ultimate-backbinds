using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace UltimateBackBinds.Device;

/// <summary>
/// HID access for the game-pad report path (spec §3 "Game-pad report path"): locates the
/// controller's game-pad collection in DirectInput (2.4G dongle) or over Bluetooth LE and reads its
/// input reports. The interface is opened <b>read-only</b> (GENERIC_READ, shared, overlapped) and
/// nothing is ever written to it: no output or feature reports, no vendor commands. Every read is
/// bounded by a timeout. Decoding lives in <see cref="GamepadReport"/>; the session loop, state and
/// mask publishing live in <see cref="DongleReader"/>, which owns the single device thread.
/// </summary>
internal static class GamepadReportReader
{
    private const ushort GenericDesktopPage = 0x01;
    private const ushort GamePadUsage = 0x05;
    internal const int InputReportLength = 34;

    /// <summary>Dongle in DirectInput mode: <c>\\?\hid#vid_2dc8&amp;pid_6012…</c>.</summary>
    private const string DonglePathMarker = "vid_2dc8&pid_6012";

    /// <summary>Bluetooth LE HID-over-GATT: <c>{00001812-…}_dev_vid&amp;&lt;src&gt;2dc8_pid&amp;6012…</c>.</summary>
    private const string BluetoothPathMarker = "2dc8_pid&6012";

    /// <summary>
    /// Every game-pad collection of the controller and how it is connected, in enumeration order.
    /// Several can exist at once (e.g. a paired but switched-off Bluetooth controller stays enumerated
    /// next to the dongle in DirectInput), so the caller tries them in turn.
    /// </summary>
    public static List<(string Path, ConnectionMode Mode)> FindInterfaces()
    {
        var found = new List<(string, ConnectionMode)>();
        foreach (var path in HidNative.EnumerateHidPaths())
        {
            ConnectionMode mode;
            if (path.Contains(DonglePathMarker, StringComparison.OrdinalIgnoreCase)) mode = ConnectionMode.DirectInput;
            else if (path.Contains(BluetoothPathMarker, StringComparison.OrdinalIgnoreCase)) mode = ConnectionMode.Bluetooth;
            else continue;
            if (HidNative.TryGetCaps(path, out var caps) &&
                caps.UsagePage == GenericDesktopPage &&
                caps.Usage == GamePadUsage &&
                caps.InputReportByteLength == InputReportLength)
                found.Add((path, mode));
        }
        return found;
    }

    /// <summary>Opens the collection for reading only (shared with Windows and games).</summary>
    public static FileStream OpenReadOnly(string path)
    {
        var handle = HidNative.CreateFile(path,
            HidNative.GENERIC_READ,
            HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
            IntPtr.Zero, HidNative.OPEN_EXISTING, HidNative.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return new FileStream(handle, FileAccess.Read, bufferSize: 0, isAsync: true);
    }

    /// <summary>
    /// Reads one input report into <paramref name="buffer"/> (at least <see cref="InputReportLength"/>
    /// bytes). Returns its length, or 0 when none arrived within <paramref name="timeoutMs"/>.
    /// Throws <see cref="IOException"/> when the device is gone.
    /// </summary>
    public static int ReadReport(FileStream stream, byte[] buffer, int timeoutMs)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            int n = stream.ReadAsync(buffer, 0, InputReportLength, cts.Token).GetAwaiter().GetResult();
            if (n == 0) throw new IOException("Dispositivo fechado.");
            return n;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
    }
}
