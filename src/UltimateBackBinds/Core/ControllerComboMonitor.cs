using System;
using System.Threading;

namespace UltimateBackBinds.Core;

/// <summary>
/// Watches the full "read keys" mask (device thread) for the profile-switch combination and records
/// a new one ("Gravar combinação"). The rules live in <see cref="ControllerComboDetector"/> and
/// <see cref="ControllerComboRecorder"/>; this class adds the lock, the clock and the timers. Nothing
/// is sent to the dongle. Events are raised on device or timer threads, outside the lock; the
/// listener marshals them to the UI thread.
/// </summary>
public sealed class ControllerComboMonitor : IDisposable
{
    private static readonly TimeSpan RecordingTick = TimeSpan.FromMilliseconds(50);

    private readonly object _gate = new();
    private readonly ControllerComboDetector _detector = new();
    private readonly Timer _holdTimer;
    private ControllerComboRecorder? _recorder;
    private Timer? _recordingTimer;
    private uint _mask;
    private volatile bool _recording;
    private int _session; // id of the current (or last) recording
    private bool _disposed;

    /// <summary>The combination was held for 1 s (once per hold).</summary>
    public event Action? ComboHeld;

    /// <summary>The buttons recorded so far changed: recording id and the largest set held together.</summary>
    public event Action<int, uint>? RecordingProgress;

    /// <summary>Recording ended by release or time limit: recording id and the combination (0 = fewer
    /// than 2 buttons). Not raised when the recording is cancelled.</summary>
    public event Action<int, uint>? RecordingFinished;

    /// <summary>"Gravar combinação" started (true) or ended for any reason — finished or cancelled
    /// (false). Not raised by <see cref="Dispose"/>.</summary>
    public event Action<bool>? RecordingChanged;

    public ControllerComboMonitor(uint combo)
    {
        _holdTimer = new Timer(_ => OnHoldTimer(), null, Timeout.Infinite, Timeout.Infinite);
        _detector.SetCombo(combo, 0);
    }

    /// <summary>True while "Gravar combinação" is listening (physical presses then only record).</summary>
    public bool IsRecording => _recording;

    private static long Now => Environment.TickCount64;

    public void SetCombo(uint combo)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _detector.SetCombo(combo, _mask);
            _holdTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    /// <summary>New mask from the device thread (also 0 on disconnect).</summary>
    public void OnMask(uint mask)
    {
        uint? progress = null;
        bool finished = false;
        uint result = 0;
        int session;
        lock (_gate)
        {
            if (_disposed) return;
            _mask = mask;
            session = _session;
            if (_recorder != null)
            {
                uint before = _recorder.Recorded;
                finished = _recorder.OnMask(mask, Now) == ComboRecordingState.Finished;
                if (_recorder.Recorded != before) progress = _recorder.Recorded;
                if (finished) result = EndRecording();
            }
            else if (_detector.OnMask(mask, Now) is long due)
            {
                Schedule(due);
            }
            else
            {
                _holdTimer.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
        if (progress is uint recorded) RecordingProgress?.Invoke(session, recorded);
        if (finished)
        {
            RecordingChanged?.Invoke(false);
            RecordingFinished?.Invoke(session, result);
        }
    }

    private void Schedule(long due) =>
        _holdTimer.Change(Math.Max(1, due - Now), Timeout.Infinite);

    private void OnHoldTimer()
    {
        bool fire;
        lock (_gate)
        {
            if (_disposed || _recorder != null) return;
            fire = _detector.Tick(Now);
            if (!fire && _detector.DueAt is long due) Schedule(due); // woke up a little early
        }
        if (fire) ComboHeld?.Invoke();
    }

    /// <summary>Starts recording a new combination (detection pauses meanwhile) and returns its id,
    /// which its events carry; 0 when the monitor is disposed.</summary>
    public int StartRecording()
    {
        uint recorded;
        int session;
        lock (_gate)
        {
            if (_disposed) return 0;
            _holdTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _recordingTimer?.Dispose();
            session = ++_session;
            _recorder = new ControllerComboRecorder(Now, _mask);
            recorded = _recorder.Recorded;
            _recording = true;
            _recordingTimer = new Timer(_ => OnRecordingTimer(), null, RecordingTick, RecordingTick);
        }
        RecordingChanged?.Invoke(true);
        RecordingProgress?.Invoke(session, recorded);
        return session;
    }

    /// <summary>Esc / leaving the settings: nothing is recorded.</summary>
    public void CancelRecording()
    {
        bool ended = false;
        lock (_gate)
        {
            if (_recorder != null)
            {
                EndRecording();
                ended = true;
            }
        }
        if (ended) RecordingChanged?.Invoke(false);
    }

    private void OnRecordingTimer()
    {
        uint result;
        int session;
        lock (_gate)
        {
            if (_disposed || _recorder == null || _recorder.Tick(Now) != ComboRecordingState.Finished) return;
            session = _session;
            result = EndRecording();
        }
        RecordingChanged?.Invoke(false);
        RecordingFinished?.Invoke(session, result);
    }

    /// <summary>Under the lock: stops recording and returns its result. The combination in use must be
    /// released before it can fire again.</summary>
    private uint EndRecording()
    {
        uint result = _recorder?.Result ?? 0;
        _recorder = null;
        _recording = false;
        _recordingTimer?.Dispose();
        _recordingTimer = null;
        _detector.SetCombo(_detector.Combo, _mask);
        return result;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _recorder = null;
            _recording = false;
            _recordingTimer?.Dispose();
            _holdTimer.Dispose();
        }
    }
}
