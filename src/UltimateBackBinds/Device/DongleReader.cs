using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UltimateBackBinds.Core;
using UltimateBackBinds.UI.Localization;

namespace UltimateBackBinds.Device;

public enum ConnectionState { Searching, Connected, NoResponse }

/// <summary>How the controller is connected, i.e. which input path is active.</summary>
public enum ConnectionMode
{
    /// <summary>Vendor path: 2.4G dongle in XInput mode or USB-C cable (vendor channel available).</summary>
    XInput,
    /// <summary>Game-pad report path through the 2.4G dongle in DirectInput mode (read-only).</summary>
    DirectInput,
    /// <summary>Game-pad report path over Bluetooth LE (read-only).</summary>
    Bluetooth,
}

/// <param name="Firmware">Firmware reported by the identify query on the vendor path: the dongle's
/// firmware when connected through the dongle, the controller's own firmware over the cable; null on
/// the game-pad path.</param>
public sealed record DeviceInfo(string Model, ushort SubPid, double? Firmware, ConnectionMode Mode)
{
    /// <summary>Sub-PID the controller itself answers with over the USB-C cable (the 2.4G dongle
    /// answers 0x6013).</summary>
    public const ushort ControllerSubPid = 0x6012;

    /// <summary>The vendor channel is open: the controller config ("Botão do controle") can be read and written.</summary>
    public bool HasVendorChannel => Mode == ConnectionMode.XInput;

    /// <summary>Vendor path over the USB-C cable rather than through the 2.4G dongle.</summary>
    public bool IsCable => Mode == ConnectionMode.XInput && SubPid == ControllerSubPid;
}

/// <summary>
/// Reads the extra buttons of an 8BitDo Ultimate 2 Wireless on one device thread through one of two
/// input paths (spec §3 Device layer), never both at once:
/// <list type="bullet">
/// <item><b>Vendor path</b> (preferred; 2.4G dongle in XInput mode or USB-C cable): the vendor HID
/// interface (usage page 0xFF7A, 64-byte reports) with the same queries the official 8BitDo
/// software uses:
///   identify : 81 04 00 01           -> 02 04 04 00 00 01 ... fw@[18..19], sub-PID@[22..23]
///   read keys: 81 04 03 00 23 01     -> 02 04 04 00 03 00 len ... u32 button mask @[18..21]
/// LT/RT come from the analog triggers of the same reply (<see cref="AnalogTriggerButtons"/>).</item>
/// <item><b>Game-pad report path</b> (only while no vendor interface exists; DirectInput via the
/// dongle or Bluetooth LE): the standard game-pad report, opened read-only and never written
/// (<see cref="GamepadReportReader"/>, decoded by <see cref="GamepadReport"/>). While it is active
/// the vendor interface is looked for every ~1.25 s; when it appears the mask is reset to 0 and the
/// reader switches to it.</item>
/// </list>
/// Both paths publish the same "read keys" mask through <see cref="MaskChanged"/> (only on change;
/// 0 on loss and on a path switch) and the connection through <see cref="StateChanged"/>. They also
/// keep the latest analog sticks in <see cref="Sticks"/> (mouse mode), taken from the same replies and
/// reports — nothing extra is sent — and centred whenever the mask is reset to 0 there, after a
/// vendor poll that got no reply and while a controller config operation pauses the polling.
/// Controller config reads/writes (the "Botão do controle" contract, spec §3 Controller remap) run
/// only as operations queued with <see cref="RunConfigOperation{T}"/>: they execute on this device
/// thread between two "read keys" polls of the vendor path, polling pauses meanwhile and the mask is
/// not updated. On the game-pad path and while searching they get no channel.
/// </summary>
public sealed class DongleReader : IDisposable
{
    private const ushort VendorId = 0x2DC8;
    private const ushort VendorUsagePage = 0xFF7A;
    private const int ReportLength = 64;
    private const int PollIntervalMs = 8;
    internal const int IoTimeoutMs = 250;

    /// <summary>Game-pad path: no report for this long means the path is not in use (before the first
    /// report) or the DirectInput controller is gone. Over Bluetooth a connected controller's silence is
    /// not a loss: a switched-off one fails the read and its interface leaves the device list (Bluetooth
    /// probe 2026-12-06), while reports were seen to pause with the controller on (app log 2026-12-06).</summary>
    private const int GamepadLostAfterMs = 1000;

    /// <summary>Bluetooth: a connected controller silent this long gets its held input released (it stays
    /// connected and resumes with the next report).</summary>
    private const int GamepadReleaseAfterSilenceMs = 5000;

    /// <summary>Game-pad path: how often to look for the (preferred) vendor interface.</summary>
    private const int VendorCheckIntervalMs = 1250;

    /// <summary>Product id of the game-pad path; its model name is the vendor path's (spec §3
    /// "Game-pad report path", connection info).</summary>
    private const ushort GamepadProductId = 0x6012;

    private static readonly byte[] IdentifyCmd = Cmd(0x81, 0x04, 0x00, 0x01);
    private static readonly byte[] ReadKeysCmd = Cmd(0x81, 0x04, 0x03, 0x00, 0x23, 0x01);

    private Thread? _thread;
    private volatile bool _stop;
    private volatile bool _operationRunning;
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly ConcurrentQueue<Action<ControllerConfigChannel?>> _operations = new();
    private uint _lastMask;
    /// <summary>Latest <see cref="StickPosition"/> as <see cref="StickPosition.Packed"/> (lock-free snapshot).</summary>
    private int _sticks = unchecked((int)StickPosition.Centre.Packed);
    /// <summary>Environment.TickCount64 of the last stick update from an accepted reply/report.</summary>
    private long _sticksUpdatedAt = long.MinValue;
    /// <summary>Game-pad paths that went silent or failed, tried after the others (device thread only).</summary>
    private readonly HashSet<string> _silentGamepadPaths = new(StringComparer.OrdinalIgnoreCase);

    private enum GamepadSessionEnd { Stopped, VendorAppeared, Silent, DeviceError }
    private ConnectionState _state = ConnectionState.Searching;
    private DeviceInfo? _info;

    public event Action<uint>? MaskChanged;
    public event Action<ConnectionState, DeviceInfo?>? StateChanged;

    public ConnectionState State => _state;
    public DeviceInfo? Info => _info;

    /// <summary>The analog sticks of the latest accepted reply/report and when they arrived; centred
    /// when there is no input (searching, lost, not responding, Bluetooth silence). The reader of the
    /// snapshot applies <see cref="StickSnapshot.FreshForMs"/>. Safe to read from any thread.</summary>
    public StickSnapshot Sticks => new(
        StickPosition.FromPacked(unchecked((uint)Volatile.Read(ref _sticks))),
        Volatile.Read(ref _sticksUpdatedAt));

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

    public void Start()
    {
        if (_thread != null) return;
        _stop = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "DongleReader", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Stop()
    {
        _stop = true;
        _wake.Set();
        // Let a config write that is already running finish (it is bounded by its own timeouts).
        if (_thread != null && !_thread.Join(2000) && _operationRunning) _thread.Join(8000);
        _thread = null;
        FailPendingOperations();
        CentreSticks();
    }

    public void Dispose() => Stop();

    /// <summary>
    /// Queues a controller config operation. It runs on the device thread between two polls with a
    /// channel to the open dongle, or with null when no controller session is open (or the reader
    /// stops). Exceptions thrown by the operation fault the returned task; a device error during it
    /// also reopens the session.
    /// </summary>
    public Task<T> RunConfigOperation<T>(Func<ControllerConfigChannel?, T> operation)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _operations.Enqueue(channel =>
        {
            try { completion.TrySetResult(operation(channel)); }
            catch (Exception ex) { completion.TrySetException(ex); }
        });
        if (_stop || _thread == null) FailPendingOperations();
        return completion.Task;
    }

    private void FailPendingOperations()
    {
        while (_operations.TryDequeue(out var operation)) operation(null);
    }

    private void RunOperation(FileStream stream, Action<ControllerConfigChannel?> operation)
    {
        var channel = new ControllerConfigChannel(stream, () => _stop);
        _operationRunning = true;
        try
        {
            operation(channel);
        }
        finally
        {
            channel.Close();
            _operationRunning = false;
        }
        if (channel.Faulted) throw new IOException("Falha de comunicação durante a configuração do controle.");
    }

    private static byte[] Cmd(params byte[] prefix)
    {
        var b = new byte[ReportLength];
        prefix.CopyTo(b, 0);
        return b;
    }

    private void SetState(ConnectionState state, DeviceInfo? info)
    {
        if (state == _state && Equals(info, _info)) return;
        _state = state;
        _info = info;
        StateChanged?.Invoke(state, info);
    }

    private void PublishMask(uint mask)
    {
        if (mask == _lastMask) return;
        _lastMask = mask;
        MaskChanged?.Invoke(mask);
    }

    /// <summary>Stick bytes of an accepted reply/report: stored with the time they arrived.</summary>
    private void PublishSticks(StickPosition sticks)
    {
        Volatile.Write(ref _sticks, unchecked((int)sticks.Packed));
        Volatile.Write(ref _sticksUpdatedAt, Environment.TickCount64);
    }

    private void CentreSticks() => Volatile.Write(ref _sticks, unchecked((int)StickPosition.Centre.Packed));

    private void Run()
    {
        timeBeginPeriod(1);
        try
        {
            while (!_stop)
            {
                FailPendingOperations(); // no session: config operations get no channel
                var path = FindVendorInterface();
                if (path == null)
                {
                    // The game-pad report path is used only while no vendor interface is present.
                    if (NextGamepadCandidate() is { } gamepad)
                    {
                        var end = RunGamepadPath(gamepad.Path, gamepad.Mode);
                        // A path that went silent (or failed to open/read) is tried last at the next
                        // rescan, so another candidate (e.g. the dongle next to a switched-off
                        // Bluetooth pairing) gets its turn.
                        if (end is GamepadSessionEnd.Silent or GamepadSessionEnd.DeviceError) _silentGamepadPaths.Add(gamepad.Path);
                        PublishMask(0); // nothing stays "held" after a loss or a path switch
                        CentreSticks();
                        FailPendingOperations();
                        if (end == GamepadSessionEnd.VendorAppeared) continue; // straight to the vendor path
                        SetState(ConnectionState.Searching, null);
                        _wake.Wait(1000);
                        continue;
                    }
                    SetState(ConnectionState.Searching, null);
                    _wake.Wait(1500);
                    continue;
                }

                try
                {
                    using var stream = Open(path);
                    Session(stream);
                }
                catch (Exception ex) when (IsDeviceError(ex))
                {
                    Log.Write("Conexão com o dongle perdida: " + ex.Message);
                }

                PublishMask(0); // make sure nothing stays "held" after a disconnect
                CentreSticks();
                SetState(ConnectionState.Searching, null);
                FailPendingOperations();
                _wake.Wait(1000);
            }
        }
        catch (Exception ex)
        {
            Log.Write("Leitor do dongle parou com erro: " + ex);
        }
        finally
        {
            FailPendingOperations();
            timeEndPeriod(1);
        }
    }

    /// <summary>
    /// The game-pad path to try now (device thread only): the first candidate that has not gone
    /// silent (or failed) since it last delivered reports; when all of them have, the first one again.
    /// Null when there is none.
    /// </summary>
    private (string Path, ConnectionMode Mode)? NextGamepadCandidate()
    {
        var candidates = GamepadReportReader.FindInterfaces();
        // Forget paths that are gone; once every candidate went silent, start over in order.
        _silentGamepadPaths.IntersectWith(candidates.Select(c => c.Path));
        if (candidates.Count == 0) return null;
        foreach (var candidate in candidates)
            if (!_silentGamepadPaths.Contains(candidate.Path))
                return candidate;
        _silentGamepadPaths.Clear();
        return candidates[0];
    }

    private static bool IsDeviceError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ObjectDisposedException or Win32Exception or InvalidOperationException;

    private static string? FindVendorInterface()
    {
        foreach (var path in HidNative.EnumerateHidPaths())
        {
            if (!path.Contains("vid_2dc8", StringComparison.OrdinalIgnoreCase)) continue;
            if (HidNative.TryGetCaps(path, out var caps) &&
                caps.UsagePage == VendorUsagePage &&
                caps.OutputReportByteLength == ReportLength &&
                caps.InputReportByteLength == ReportLength)
                return path;
        }
        return null;
    }

    private static FileStream Open(string path)
    {
        var handle = HidNative.CreateFile(path,
            HidNative.GENERIC_READ | HidNative.GENERIC_WRITE,
            HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
            IntPtr.Zero, HidNative.OPEN_EXISTING, HidNative.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return new FileStream(handle, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);
    }

    private static bool IsReply(byte[] r, byte cmdLo, byte cmdHi) =>
        r[0] == 0x02 && r[1] == 0x04 && r[2] == 0x04 && r[3] == 0x00 && r[4] == cmdLo && r[5] == cmdHi;

    /// <summary>Writes one request and waits for the matching reply (other replies are skipped).
    /// Every step has a timeout, because the dongle silently stalls on requests it does not understand.</summary>
    internal static byte[]? Transfer(FileStream stream, byte[] request, byte cmdLo, byte cmdHi,
        int timeoutMs = IoTimeoutMs, int maxReplies = 8)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            stream.WriteAsync(request, 0, ReportLength, cts.Token).GetAwaiter().GetResult();
            for (int i = 0; i < maxReplies; i++)
            {
                var reply = new byte[ReportLength];
                int n = stream.ReadAsync(reply, 0, ReportLength, cts.Token).GetAwaiter().GetResult();
                if (n == 0) throw new IOException("Dispositivo fechado.");
                if (n >= 22 && IsReply(reply, cmdLo, cmdHi)) return reply;
            }
        }
        catch (OperationCanceledException)
        {
        }
        return null;
    }

    /// <summary>Writes one request without waiting for a reply (bounded by the I/O timeout).</summary>
    internal static bool Send(FileStream stream, byte[] request)
    {
        using var cts = new CancellationTokenSource(IoTimeoutMs);
        try
        {
            stream.WriteAsync(request, 0, ReportLength, cts.Token).GetAwaiter().GetResult();
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Discards replies that arrive within <paramref name="timeoutMs"/> (e.g. a late answer
    /// to a request that already timed out).</summary>
    internal static void DrainInput(FileStream stream, int timeoutMs)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            for (int i = 0; i < 16; i++)
            {
                var reply = new byte[ReportLength];
                if (stream.ReadAsync(reply, 0, ReportLength, cts.Token).GetAwaiter().GetResult() == 0)
                    throw new IOException("Dispositivo fechado.");
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Session(FileStream stream)
    {
        byte[]? id = null;
        for (int attempt = 0; attempt < 5 && id == null && !_stop; attempt++)
            id = Transfer(stream, IdentifyCmd, 0x00, 0x01);
        if (id == null)
        {
            SetState(ConnectionState.NoResponse, null);
            Log.Write("O dongle não respondeu à identificação.");
            return;
        }

        ushort subPid = (ushort)(id[22] | id[23] << 8);
        double firmware = (id[18] | id[19] << 8) / 100.0;
        var info = new DeviceInfo(ModelName(subPid, Localizer.Language), subPid, firmware, ConnectionMode.XInput);
        Log.Write($"Conectado: {ModelName(subPid, AppLanguage.Portuguese)} (sub-PID 0x{subPid:X4}, firmware {firmware:0.00})");
        SetState(ConnectionState.Connected, info);

        var triggers = new AnalogTriggerButtons();
        int misses = 0;
        while (!_stop)
        {
            if (_operations.TryDequeue(out var operation))
            {
                CentreSticks(); // no fresh stick data while polling pauses: the pointer must not drift
                RunOperation(stream, operation); // polling pauses; the mask is not updated meanwhile
                continue;
            }

            var reply = Transfer(stream, ReadKeysCmd, 0x03, 0x00);
            if (reply == null)
            {
                misses++;
                CentreSticks(); // a timed-out poll has no stick data: the pointer must not keep drifting
                if (misses == 25) { SetState(ConnectionState.NoResponse, info); PublishMask(0); triggers.Reset(); }
                if (misses > 600) throw new IOException("Sem resposta do dongle por muito tempo.");
                Thread.Sleep(20);
                continue;
            }
            if (misses >= 25) SetState(ConnectionState.Connected, info);
            misses = 0;

            // The reply never sets the LT/RT bits: they come from the analog triggers (bytes 26/27).
            PublishMask(triggers.Apply(BitConverter.ToUInt32(reply, 18), reply));
            if (StickPosition.TryFromVendorReply(reply, out var sticks)) PublishSticks(sticks);
            Thread.Sleep(PollIntervalMs);
        }
    }

    /// <summary>
    /// One session on the game-pad report path (read-only: nothing is ever written to the interface).
    /// Connected once the first game-pad report arrives. No report for <see cref="GamepadLostAfterMs"/>
    /// ends it (<see cref="GamepadSessionEnd.Silent"/>), except for a connected Bluetooth controller, whose
    /// reports can pause while it is on: that session ends only on a device error or when its interface
    /// leaves the device list (checked while silent), and its held input is released after
    /// <see cref="GamepadReleaseAfterSilenceMs"/> of silence. Any session also ends on stop or when the
    /// vendor interface appears. Losses are logged only for a session that was connected.
    /// </summary>
    private GamepadSessionEnd RunGamepadPath(string path, ConnectionMode mode)
    {
        var info = new DeviceInfo(ModelName(GamepadProductId, Localizer.Language), GamepadProductId, null, mode);
        bool connected = false;
        try
        {
            using var stream = GamepadReportReader.OpenReadOnly(path);
            var buffer = new byte[GamepadReportReader.InputReportLength];
            long lastReport = Environment.TickCount64;
            long nextVendorCheck = lastReport + VendorCheckIntervalMs;
            bool releasedForSilence = false;
            bool silenceIsNotLoss = mode == ConnectionMode.Bluetooth;
            while (!_stop)
            {
                FailPendingOperations(); // no vendor channel on this path
                int n = GamepadReportReader.ReadReport(stream, buffer, IoTimeoutMs);
                long now = Environment.TickCount64;
                if (n > 0 && GamepadReport.TryDecode(buffer.AsSpan(0, n), out uint mask))
                {
                    if (connected && now - lastReport >= GamepadLostAfterMs)
                        Log.Write($"Controle via {ModeLogName(mode)}: relatórios pausados por {(now - lastReport) / 1000.0:0.0} s; conexão mantida.");
                    lastReport = now;
                    releasedForSilence = false;
                    if (!connected)
                    {
                        connected = true;
                        _silentGamepadPaths.Remove(path); // it delivers reports again
                        Log.Write($"Conectado: {ModelName(GamepadProductId, AppLanguage.Portuguese)} via {ModeLogName(mode)} (somente leitura, sem canal do fabricante).");
                        SetState(ConnectionState.Connected, info);
                    }
                    PublishMask(mask); // only on change (reports usually stream with the motion data)
                    if (StickPosition.TryFromGamepadReport(buffer.AsSpan(0, n), out var sticks)) PublishSticks(sticks);
                }
                else if (now - lastReport >= GamepadLostAfterMs && !(connected && silenceIsNotLoss))
                {
                    if (connected) Log.Write($"Controle via {ModeLogName(mode)}: sem relatórios por 1 s; procurando de novo.");
                    return GamepadSessionEnd.Silent;
                }
                else if (connected && silenceIsNotLoss && !releasedForSilence && now - lastReport >= GamepadReleaseAfterSilenceMs)
                {
                    releasedForSilence = true;
                    PublishMask(0); // nothing stays "held" through a long silence; the next report restores it
                    CentreSticks();
                }

                if (now >= nextVendorCheck)
                {
                    nextVendorCheck = now + VendorCheckIntervalMs;
                    // Presence only (no open): a switched-off Bluetooth controller leaves the device list.
                    if (connected && silenceIsNotLoss && now - lastReport >= GamepadLostAfterMs &&
                        !HidNative.EnumerateHidPaths().Exists(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)))
                    {
                        Log.Write($"Conexão via {ModeLogName(mode)} perdida: o controle saiu da lista de dispositivos.");
                        return GamepadSessionEnd.DeviceError;
                    }
                    if (FindVendorInterface() != null)
                    {
                        Log.Write($"Canal do fabricante encontrado; trocando de {ModeLogName(mode)} para XInput.");
                        return GamepadSessionEnd.VendorAppeared;
                    }
                }
            }
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            if (connected) Log.Write($"Conexão via {ModeLogName(mode)} perdida: " + ex.Message);
            return GamepadSessionEnd.DeviceError;
        }
        return GamepadSessionEnd.Stopped;
    }

    private static string ModeLogName(ConnectionMode mode) => mode switch
    {
        ConnectionMode.DirectInput => "DirectInput",
        ConnectionMode.Bluetooth => "Bluetooth",
        _ => "XInput",
    };

    /// <summary>Model shown to the user (in <paramref name="language"/>) and written to the log (Portuguese).</summary>
    private static string ModelName(ushort subPid, AppLanguage language) => subPid switch
    {
        0x6012 or 0x6013 => "8BitDo Ultimate 2 Wireless",
        _ => Localizer.FormatIn(language, "Device.UnknownModel", $"0x{subPid:X4}"),
    };

}
