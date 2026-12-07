using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UltimateBackBinds.Device;
using UltimateBackBinds.UI.Localization;

namespace UltimateBackBinds.Core;

/// <summary><see cref="UnsupportedLayout"/>: the controller's config is not in the recognised layout;
/// "Botão do controle" is not applied for the rest of the session.</summary>
public enum ControllerRemapStatus { Idle, Applying, Applied, Failed, Restoring, UnsupportedLayout }

/// <summary>Result of "Restaurar configuração original do controle".</summary>
public sealed record ControllerRestoreResult(bool Success, string Message);

/// <summary>
/// Keeps the controller's extras in line with the "Botão do controle" bindings of the active
/// profile (spec §3 Controller remap). Applies run one at a time on a worker; each one is a single
/// device-thread operation (read, plan, backup, write, verify, one full retry). A newer request
/// supersedes a queued one. Nothing runs while the official 8BitDo software is open or the
/// controller is not connected through the vendor path (XInput via dongle or cable); it runs as soon
/// as possible after that. In DirectInput and Bluetooth (game-pad report path, no vendor channel) no
/// apply, slot check or restore runs: the stored targets are kept and applied on the next XInput
/// connection (spec §2 "Botão do controle", v0.7).
/// </summary>
public sealed class ControllerRemap : IDisposable
{
    private static readonly TimeSpan SlotCheckInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FailureNoticeInterval = TimeSpan.FromSeconds(30);
    private const int DebounceMs = 300;

    private static string NotConnectedMessage => Localizer.Get("Remap.NotConnected");
    private static string UnavailableMessage => Localizer.Get("Remap.UnavailableHint");
    private static string LayoutUnsupportedMessage => Localizer.Get("Remap.LayoutUnsupported");
    private static string OfficialRunningMessage => Localizer.Get("Remap.OfficialRunning");
    private static string ClosingMessage => Localizer.Get("Remap.Closing");

    private readonly BindingEngine _engine;
    private readonly DongleReader _reader;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private Timer? _slotTimer;
    private Task? _worker;

    // All guarded by _gate. _connected = connected with the vendor channel (the only state in which
    // config I/O runs); _withoutChannel = connected on the read-only game-pad report path.
    private bool _connected, _withoutChannel, _officialRunning, _applyPending, _slotCheckDue, _busy, _disposed;
    private int _faultStreak;
    private const int MaxConsecutiveFaults = 3;
    private bool _autoApplySuppressed; // after a restore, until a profile switch, binding change or retry
    private bool _layoutRejected;      // recognised-layout gate failed: no apply or slot check until restart
    private bool _layoutAnnounced;     // ... and the user was told (only once "Botão do controle" is in use)
    private TaskCompletionSource<ControllerRestoreResult>? _restore;
    private ushort? _knownSlot;
    private string? _activeProfileId;
    private uint[]? _observedDesired;
    private ControllerRemapStatus _status = ControllerRemapStatus.Idle;
    private DateTime _lastFailureNotice = DateTime.MinValue;

    /// <summary>Status or backup changed (any thread).</summary>
    public event Action? StatusChanged;

    /// <summary>An apply failed after its retry (any thread; at most once per 30 s).</summary>
    public event Action? ApplyFailed;

    /// <summary>The recognised-layout gate stopped the apply for this session (any thread; once).</summary>
    public event Action? LayoutRejected;

    public ControllerRemap(BindingEngine engine, DongleReader reader)
    {
        _engine = engine;
        _reader = reader;
    }

    public ControllerRemapStatus Status
    {
        get { lock (_gate) return _status; }
    }

    // ------------------------------------------------------------------ triggers

    /// <summary>Call once, on the UI thread, preferably before the reader starts.</summary>
    public void Start()
    {
        if (_worker != null || _disposed) return;
        var activeId = _engine.ActiveProfile.Id;
        var desired = Desired();
        // Subscribe before reading the connection state so a connection in between is not missed.
        _reader.StateChanged += OnConnectionChanged;
        _engine.ProfilesChanged += OnProfilesChanged;
        _engine.ControllerBindingChanged += OnControllerBindingChanged;
        lock (_gate)
        {
            _activeProfileId = activeId;
            _observedDesired = desired;
            SetConnection(_reader.State, _reader.Info);
        }
        _worker = Task.Run(WorkerLoop);
        _slotTimer = new Timer(_ => OnSlotTimer(), null, SlotCheckInterval, SlotCheckInterval);
        RequestApply(userInitiated: false); // app start
    }

    /// <summary>"Tentar de novo".</summary>
    public void Retry() => RequestApply(userInitiated: true);

    public void SetOfficialSoftwareRunning(bool running)
    {
        bool closed;
        lock (_gate)
        {
            closed = _officialRunning && !running;
            _officialRunning = running;
        }
        // The official app may have changed the controller meanwhile: apply again once it closes.
        if (closed) RequestApply(userInitiated: false);
    }

    /// <summary>A switch from the game-pad report path to the vendor path (Connected → Connected with
    /// another mode) counts as a new connection.</summary>
    private void OnConnectionChanged(ConnectionState state, DeviceInfo? info)
    {
        bool becameConnected;
        lock (_gate)
        {
            bool wasConnected = _connected;
            SetConnection(state, info);
            becameConnected = _connected && !wasConnected;
        }
        if (becameConnected) RequestApply(userInitiated: false);
    }

    /// <summary>Under the lock.</summary>
    private void SetConnection(ConnectionState state, DeviceInfo? info)
    {
        bool connected = state == ConnectionState.Connected;
        _connected = connected && info?.HasVendorChannel == true;
        _withoutChannel = connected && info is { HasVendorChannel: false };
        if (!_connected) _knownSlot = null;
    }

    /// <param name="reason">Not used: manual and automatic switches apply the same way.</param>
    private void OnProfilesChanged(ProfileChangeReason reason)
    {
        var id = _engine.ActiveProfile.Id;
        var desired = Desired();
        bool switched, changed;
        lock (_gate)
        {
            switched = id != _activeProfileId;
            changed = _observedDesired == null || !_observedDesired.SequenceEqual(desired);
            _activeProfileId = id;
            _observedDesired = desired;
        }
        // A profile switch always applies; other profile edits (e.g. "Desvincular todos") only when
        // they change what the controller should do.
        if (switched || changed) RequestApply(userInitiated: true);
    }

    private void OnControllerBindingChanged()
    {
        var desired = Desired(); // engine lock first, never inside _gate
        lock (_gate) _observedDesired = desired;
        RequestApply(userInitiated: true);
    }

    private void OnSlotTimer()
    {
        lock (_gate)
        {
            if (_disposed || _layoutRejected || !_connected || _officialRunning || _busy || _applyPending || _restore != null) return;
            _slotCheckDue = true;
        }
        Signal();
    }

    /// <param name="userInitiated">Profile switch, binding change or retry: also ends the pause that
    /// follows a restore. Automatic triggers (start, connect, slot change, official app closed)
    /// respect that pause.</param>
    private void RequestApply(bool userInitiated)
    {
        bool rejected;
        lock (_gate)
        {
            if (_disposed) return;
            rejected = _layoutRejected;
            if (!rejected)
            {
                if (userInitiated) _autoApplySuppressed = false;
                if (!_autoApplySuppressed) _applyPending = true;
            }
        }
        if (rejected)
        {
            // The gate stops applies for the session; a target added meanwhile is announced (once).
            AnnounceLayoutRejectionIfInUse(Desired()); // engine lock first, never inside _gate
            return;
        }
        Signal(); // also wakes a request that was waiting for this connection
    }

    /// <summary>
    /// After the recognised-layout gate failed: shows the status text and raises
    /// <see cref="LayoutRejected"/> (once per session) only when an apply would write something —
    /// a desired entry is non-zero or BackBinds owns the extras (the backup exists). Returns whether
    /// the rejection is (now or already) announced.
    /// </summary>
    private bool AnnounceLayoutRejectionIfInUse(uint[] desired)
    {
        bool inUse = desired.Any(d => d != 0) || ControllerBackup.Exists;
        lock (_gate)
        {
            if (_disposed || !_layoutRejected) return false;
            if (_layoutAnnounced) return true;
            if (!inUse) return false;
            _layoutAnnounced = true;
        }
        SetStatus(ControllerRemapStatus.UnsupportedLayout);
        LayoutRejected?.Invoke();
        return true;
    }

    /// <summary>
    /// "Restaurar configuração original do controle": writes back every range that differs from the
    /// (SHA-256 verified) backup and verifies the whole config.
    /// </summary>
    public Task<ControllerRestoreResult> RestoreAsync()
    {
        lock (_gate)
        {
            if (_disposed) return Task.FromResult(new ControllerRestoreResult(false, ClosingMessage));
            if (_restore != null) return _restore.Task;
            if (!_connected) return Task.FromResult(new ControllerRestoreResult(false, _withoutChannel ? UnavailableMessage : NotConnectedMessage));
            if (_officialRunning) return Task.FromResult(new ControllerRestoreResult(false, OfficialRunningMessage));
            _restore = new TaskCompletionSource<ControllerRestoreResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var task = _restore.Task;
            Signal();
            return task;
        }
    }

    private void Signal()
    {
        try { _signal.Release(); }
        catch (ObjectDisposedException) { }
        catch (SemaphoreFullException) { }
    }

    private uint[] Desired() => ControllerConfigLayout.DesiredExtras(_engine.ActiveControllerTargets());

    // ------------------------------------------------------------------ worker

    private enum Work { None, Apply, Restore, SlotCheck }

    private async Task WorkerLoop()
    {
        var token = _cts.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await _signal.WaitAsync(token).ConfigureAwait(false);
                while (!token.IsCancellationRequested)
                {
                    var work = NextWork(out var restore);
                    if (work == Work.None) break;
                    try
                    {
                        switch (work)
                        {
                            case Work.Restore: await RunRestore(restore!).ConfigureAwait(false); break;
                            case Work.Apply: await RunApply(token).ConfigureAwait(false); break;
                            case Work.SlotCheck: await RunSlotCheck().ConfigureAwait(false); break;
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        restore?.TrySetResult(new ControllerRestoreResult(false, ClosingMessage));
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Controle: erro inesperado na configuração: " + ex);
                        if (work == Work.Restore)
                        {
                            SetStatus(RestingStatus());
                            restore?.TrySetResult(new ControllerRestoreResult(false, Localizer.Get("Remap.RestoreUnexpected")));
                        }
                        if (work == Work.Apply) Finish(ControllerRemapStatus.Failed, notify: true);
                    }
                    finally
                    {
                        lock (_gate) _busy = false;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private Work NextWork(out TaskCompletionSource<ControllerRestoreResult>? restore)
    {
        restore = null;
        lock (_gate)
        {
            if (_restore != null)
            {
                var pending = _restore;
                _restore = null;
                if (!_connected) { pending.TrySetResult(new ControllerRestoreResult(false, _withoutChannel ? UnavailableMessage : NotConnectedMessage)); return Work.None; }
                if (_officialRunning) { pending.TrySetResult(new ControllerRestoreResult(false, OfficialRunningMessage)); return Work.None; }
                _applyPending = false;          // the restore supersedes a queued apply
                _autoApplySuppressed = true;    // and nothing is applied afterwards until the user acts
                _busy = true;
                restore = pending;
                return Work.Restore;
            }
            if (!_connected || _officialRunning) return Work.None; // postponed: runs when that changes
            if (_applyPending) { _busy = true; return Work.Apply; }
            if (_slotCheckDue) { _slotCheckDue = false; _busy = true; return Work.SlotCheck; }
            return Work.None;
        }
    }

    /// <summary>Status after a restore: keeps showing that the layout was not recognised, if it was not.</summary>
    private ControllerRemapStatus RestingStatus()
    {
        lock (_gate) return _layoutAnnounced ? ControllerRemapStatus.UnsupportedLayout : ControllerRemapStatus.Idle;
    }

    private void SetStatus(ControllerRemapStatus status)
    {
        lock (_gate)
        {
            if (_status == status) return;
            _status = status;
        }
        StatusChanged?.Invoke();
    }

    private void Finish(ControllerRemapStatus status, bool notify)
    {
        SetStatus(status);
        if (!notify) return;
        lock (_gate)
        {
            if (DateTime.UtcNow - _lastFailureNotice < FailureNoticeInterval) return;
            _lastFailureNotice = DateTime.UtcNow;
        }
        ApplyFailed?.Invoke();
    }

    // ---------------- apply

    /// <param name="Interrupted">Disconnected, device error or exit during the apply: keep it pending,
    /// no failure notice.</param>
    /// <param name="DeviceFault">The interruption came from a device I/O error (not a disconnect or exit).</param>
    /// <param name="LayoutRejected">The config read is not in the recognised layout: nothing was
    /// written, no backup; "Botão do controle" stops for this session.</param>
    private sealed record ApplyOutcome(bool Interrupted, bool Success, ushort? Slot, bool DeviceFault = false, bool LayoutRejected = false)
    {
        public static readonly ApplyOutcome Interruption = new(true, false, null);
        public static readonly ApplyOutcome FaultInterruption = new(true, false, null, DeviceFault: true);
        public static readonly ApplyOutcome UnrecognisedLayout = new(false, false, null, LayoutRejected: true);
        public static ApplyOutcome Failure(ushort? slot = null) => new(false, false, slot);
        public static ApplyOutcome Done(int slot) => new(false, true, (ushort)slot);
    }

    private async Task RunApply(CancellationToken token)
    {
        // Let a burst of changes (e.g. toggling several targets) settle into one apply.
        await Task.Delay(DebounceMs, token).ConfigureAwait(false);
        lock (_gate)
        {
            if (!_applyPending || !_connected || _officialRunning || _restore != null) return;
            _applyPending = false;
        }

        var previous = Status;
        SetStatus(ControllerRemapStatus.Applying);
        bool hadBackup = ControllerBackup.Exists;
        var desired = Desired(); // the latest state at the time it runs
        var subPid = _reader.Info?.SubPid;
        var outcome = await _reader.RunConfigOperation(channel => ApplyOnDevice(channel, desired, subPid)).ConfigureAwait(false);

        // A dongle that faults on every attempt would otherwise reopen and retry silently forever.
        bool faultLimit = false;
        lock (_gate)
        {
            _faultStreak = outcome.Interrupted && outcome.DeviceFault ? _faultStreak + 1 : 0;
            if (_faultStreak >= MaxConsecutiveFaults) { _faultStreak = 0; faultLimit = true; }
        }
        if (faultLimit)
        {
            Log.Write($"Controle: {MaxConsecutiveFaults} erros seguidos do dongle durante a aplicação; desistindo até nova tentativa.");
            Finish(ControllerRemapStatus.Failed, notify: true);
            return;
        }

        if (outcome.LayoutRejected)
        {
            // No retries for the rest of the session; PC actions are not affected.
            lock (_gate)
            {
                _layoutRejected = true;
                _applyPending = false;
                _slotCheckDue = false;
            }
            if (!AnnounceLayoutRejectionIfInUse(desired))
            {
                // Nothing would have been written: log only (users who never use "Botão do controle").
                Log.Write("Controle: nenhum botão do controle em uso; formato não reconhecido registrado só no log.");
                SetStatus(previous == ControllerRemapStatus.Applying ? ControllerRemapStatus.Idle : previous);
            }
            return;
        }

        if (outcome.Interrupted)
        {
            // Keep it queued; the next connection wakes the worker (nothing when exiting).
            lock (_gate) if (!_disposed) _applyPending = true;
            SetStatus(previous == ControllerRemapStatus.Applying ? ControllerRemapStatus.Idle : previous);
            return;
        }
        lock (_gate) if (outcome.Slot.HasValue) _knownSlot = outcome.Slot;
        if (!hadBackup && ControllerBackup.Exists) StatusChanged?.Invoke();
        Finish(outcome.Success ? ControllerRemapStatus.Applied : ControllerRemapStatus.Failed, notify: !outcome.Success);
    }

    /// <summary>Runs on the device thread.</summary>
    private ApplyOutcome ApplyOnDevice(ControllerConfigChannel? channel, uint[] desired, ushort? subPid)
    {
        if (channel == null) return ApplyOutcome.Interruption;
        _engine.ReleaseHeld(); // before the first read: the mask is frozen from here on
        try
        {
            return ApplyAttempts(channel, desired, subPid);
        }
        catch (Exception ex) when (channel.Faulted)
        {
            Log.Write("Controle: o controle sumiu durante a aplicação; ela fica pendente: " + ex.Message);
            return ApplyOutcome.FaultInterruption;
        }
    }

    private ApplyOutcome ApplyAttempts(ControllerConfigChannel channel, uint[] desired, ushort? subPid)
    {
        var wanted = string.Join(" ", desired.Select(d => $"0x{d:X}"));
        bool uncommitted = false; // an attempt sent chunks without a confirmed commit
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            if (channel.StopRequested) return ApplyOutcome.Interruption; // no new attempt after stop

            // 1. Full read; without it nothing is written.
            var config = channel.ReadConfig();
            if (config == null)
            {
                if (channel.StopRequested) return ApplyOutcome.Interruption;
                Log.Write("Controle: não consegui ler a configuração; nada foi gravado.");
                return ApplyOutcome.Failure();
            }
            // Recognised-layout gate: before any backup or write, on every full read used by the apply.
            if (ControllerConfigLayout.FindLayoutMismatch(config) is { } mismatch)
            {
                Log.Write($"Controle: formato de memória não reconhecido (primeira diferença {mismatch}); nada foi gravado " +
                          "e nenhuma cópia de segurança foi feita. O botão do controle fica desativado até reiniciar o app.");
                return ApplyOutcome.UnrecognisedLayout;
            }
            int currentSlot = ControllerConfigLayout.U16(config, ControllerConfigLayout.CurSlotOffset);

            // 3–4. Minimal plan; before BackBinds' first write an all-zero state writes nothing.
            bool ownsExtras = ControllerBackup.Exists;
            var plan = ControllerConfigLayout.PlanApply(config, desired, ownsExtras);
            if (plan.Patches.Count == 0)
            {
                if (!uncommitted)
                {
                    if (attempt == 1) Log.Write($"Controle: nada a gravar (perfil {plan.Slot}, extras {wanted}{(ownsExtras ? "" : ", ainda sem cópia de segurança")}).");
                    return ApplyOutcome.Done(plan.Slot);
                }
                // The bytes are there but the earlier commit was not confirmed: commit them now.
                var commit = channel.WritePatches(Array.Empty<ConfigPatch>(), out _);
                if (commit == ConfigWriteResult.Stopped) return ApplyOutcome.Interruption;
                if (commit == ConfigWriteResult.Committed)
                {
                    Log.Write("Controle: gravação confirmada (commit repetido).");
                    return ApplyOutcome.Done(plan.Slot);
                }
                Log.Write("Controle: commit repetido sem confirmação.");
                continue;
            }
            var outside = plan.Patches.Where(p => !ControllerConfigLayout.IsApplyWritable(p, plan)).ToList();
            if (outside.Count > 0)
            {
                Log.Write("Controle: plano fora dos campos permitidos; nada foi gravado: " + string.Join(", ", outside));
                return ApplyOutcome.Failure((ushort)currentSlot);
            }

            // 2. Backup before the first write ever (only when something will be written).
            if (!ownsExtras && !SaveBackup(channel, config, subPid))
                return channel.StopRequested ? ApplyOutcome.Interruption : ApplyOutcome.Failure((ushort)currentSlot);

            // 5. Write, commit, read back.
            Log.Write($"Controle: aplicando extras {wanted} no perfil {plan.Slot}{(plan.EnablesSlot ? " (ativando o perfil 0)" : "")}" +
                      $"{(attempt > 1 ? ", nova tentativa" : "")}: {string.Join(", ", plan.Patches)}");
            var result = channel.WritePatches(plan.Patches, out bool sentChunk);
            if (result == ConfigWriteResult.Stopped) return ApplyOutcome.Interruption;
            if (result == ConfigWriteResult.Committed)
            {
                uncommitted = false;
                var mismatches = channel.Verify(plan.Patches);
                if (mismatches.Count == 0)
                {
                    Log.Write("Controle: gravação conferida.");
                    return ApplyOutcome.Done(plan.Slot);
                }
                if (channel.StopRequested) return ApplyOutcome.Interruption;
                Log.Write("Controle: leitura de volta diferente em " + string.Join(", ", mismatches.Select(m => $"0x{m.Offset:X3}")));
            }
            else
            {
                uncommitted |= sentChunk;
                Log.Write("Controle: gravação sem confirmação.");
            }
        }
        Log.Write("Controle: não foi possível aplicar (a cópia de segurança não foi alterada).");
        return ApplyOutcome.Failure();
    }

    /// <summary>
    /// Saves this read as controller-backup.bin, but only if a second full read matches it, so a
    /// misread can never become the backup.
    /// </summary>
    private static bool SaveBackup(ControllerConfigChannel channel, byte[] config, ushort? subPid)
    {
        var again = channel.ReadConfig();
        if (again == null || !again.AsSpan().SequenceEqual(config))
        {
            if (!channel.StopRequested)
                Log.Write("Controle: duas leituras seguidas diferiram; cópia de segurança não criada, nada foi gravado.");
            return false;
        }
        return ControllerBackup.Save(config, subPid);
    }

    // ---------------- restore

    private async Task RunRestore(TaskCompletionSource<ControllerRestoreResult> restore)
    {
        var backup = ControllerBackup.LoadVerified(out var problem);
        if (backup == null)
        {
            restore.TrySetResult(new ControllerRestoreResult(false, problem ?? Localizer.Get("Remap.BackupUnavailable")));
            return;
        }
        // Recognised-layout gate, first half: the backup itself (the current read is checked on the device).
        if (ControllerConfigLayout.FindLayoutMismatch(backup) is { } mismatch)
        {
            Log.Write($"Controle: restaurar — a cópia de segurança não está no formato de memória reconhecido (primeira diferença {mismatch}); nada foi gravado.");
            restore.TrySetResult(new ControllerRestoreResult(false, LayoutUnsupportedMessage));
            return;
        }

        SetStatus(ControllerRemapStatus.Restoring);
        var (result, slot) = await _reader.RunConfigOperation(channel => RestoreOnDevice(channel, backup)).ConfigureAwait(false);
        lock (_gate) _knownSlot = slot;
        // The result (also a failure) is reported in Configurações; "tentar de novo" would re-apply.
        SetStatus(RestingStatus());
        if (result.Success) Log.Write("Controle: botões do controle não serão aplicados até trocar de perfil, mudar um botão ou tentar de novo.");
        restore.TrySetResult(result);
    }

    /// <summary>Runs on the device thread.</summary>
    private (ControllerRestoreResult Result, ushort? Slot) RestoreOnDevice(ControllerConfigChannel? channel, byte[] backup)
    {
        if (channel == null) return (new ControllerRestoreResult(false, Localizer.Get("Remap.Disconnected")), null);
        _engine.ReleaseHeld(); // before the first read
        try
        {
            return RestoreSteps(channel, backup);
        }
        catch (Exception ex) when (channel.Faulted)
        {
            Log.Write("Controle: o controle sumiu durante a restauração: " + ex.Message);
            return (new ControllerRestoreResult(false, Localizer.Get("Remap.DisconnectedDuringRestore")), null);
        }
    }

    private static (ControllerRestoreResult Result, ushort? Slot) RestoreSteps(ControllerConfigChannel channel, byte[] backup)
    {
        var current = channel.ReadConfig();
        if (current == null)
            return (new ControllerRestoreResult(false, channel.StopRequested ? ClosingMessage : Localizer.Get("Remap.ReadFailed")), null);
        // Recognised-layout gate, second half: the current read (before any write).
        if (ControllerConfigLayout.FindLayoutMismatch(current) is { } mismatch)
        {
            Log.Write($"Controle: restaurar — a configuração atual do controle não está no formato de memória reconhecido (primeira diferença {mismatch}); nada foi gravado.");
            return (new ControllerRestoreResult(false, LayoutUnsupportedMessage), null);
        }
        var patches = ControllerConfigLayout.RestorePatches(current, backup);
        ushort backupSlot = ControllerConfigLayout.U16(backup, ControllerConfigLayout.CurSlotOffset);
        if (patches.Count == 0)
        {
            Log.Write("Controle: restaurar — já igual à cópia de segurança.");
            return (new ControllerRestoreResult(true, Localizer.Get("Remap.AlreadyOriginal")), backupSlot);
        }
        Log.Write($"Controle: restaurando {patches.Count} trecho(s): {ControllerConfigLayout.DescribeDifferences(current, backup)}");
        var written = channel.WritePatches(patches, out _);
        if (written == ConfigWriteResult.Stopped) return (new ControllerRestoreResult(false, ClosingMessage), null);
        var after = channel.ReadConfig();
        if (after != null && after.AsSpan().SequenceEqual(backup))
        {
            Log.Write("Controle: configuração original restaurada e conferida byte a byte.");
            return (new ControllerRestoreResult(true, Localizer.Get("Remap.Restored")), backupSlot);
        }
        Log.Write($"Controle: restauração não conferiu (gravação {written}); diferenças: " +
                  (after == null ? "leitura falhou" : ControllerConfigLayout.DescribeDifferences(after, backup)));
        return (new ControllerRestoreResult(false, Localizer.Get("Remap.RestoreIncomplete")), null);
    }

    // ---------------- active profile of the controller

    private async Task RunSlotCheck()
    {
        var slot = await _reader.RunConfigOperation(channel =>
        {
            if (channel == null) return (ushort?)null;
            try { return channel.ReadCurrentSlot(); }
            catch (Exception) when (channel.Faulted) { return null; }
        }).ConfigureAwait(false);
        if (slot == null) return;
        bool changed;
        lock (_gate)
        {
            changed = _knownSlot.HasValue && _knownSlot != slot;
            _knownSlot = slot;
        }
        if (!changed) return;
        Log.Write($"Controle: perfil do controle mudou para {slot}.");
        RequestApply(userInitiated: false);
    }

    public void Dispose()
    {
        TaskCompletionSource<ControllerRestoreResult>? restore;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _applyPending = false;
            restore = _restore;
            _restore = null;
        }
        _reader.StateChanged -= OnConnectionChanged;
        _engine.ProfilesChanged -= OnProfilesChanged;
        _engine.ControllerBindingChanged -= OnControllerBindingChanged;
        _slotTimer?.Dispose();
        _cts.Cancel();
        restore?.TrySetResult(new ControllerRestoreResult(false, ClosingMessage));
    }
}
