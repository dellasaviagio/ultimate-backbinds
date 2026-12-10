using System;
using System.Diagnostics;
using System.Threading;
using UltimateBackBinds.Device;

namespace UltimateBackBinds.Core;

/// <summary>Mouse buttons mouse mode presses: A = left, B = right, scroll-stick click = middle.</summary>
public enum MouseModeButton { Left, Right, Middle }

/// <summary>Where mouse mode sends its input. The app uses SendInput (<c>SystemMouseModeOutput</c>);
/// the offline check records the calls.</summary>
public interface IMouseModeOutput
{
    void ButtonDown(MouseModeButton button);
    void ButtonUp(MouseModeButton button);

    /// <summary>Relative pointer pixels and wheel units (positive wheel = up, positive horizontal
    /// wheel = right), sent together.</summary>
    void Motion(int dx, int dy, int wheel, int horizontalWheel);
}

/// <summary>
/// "Modo mouse" (spec §2 "Modo mouse", §3 "Mouse mode"): while active, the pointer stick moves the
/// pointer, the other stick scrolls, A/B press and release the left/right mouse button and clicking the
/// scroll stick (L3 or R3, whichever stick scrolls) presses and releases the middle button.
/// <para>Active while the active profile has it on, the controller is connected (any mode), "Pausar
/// atalhos" is off and no combination is being recorded. Whenever it stops — for any of those
/// reasons, the setting turned off, a different active profile, a fault of its loop or
/// <see cref="Dispose"/> — it releases the buttons it holds, clears its accumulators and stops moving;
/// after <see cref="Dispose"/> no input is sent. A fault is terminal for the session.</para>
/// <para>It only reads: the stick snapshot the device layer keeps (stale data counts as centred,
/// <see cref="StickSnapshot.FreshForMs"/>) and the published "read keys" mask. It never talks to the
/// controller. Clicks are tracked here, not by the bindings, and are not suppressed while our own
/// window is focused (so the app can be used with the controller). A button already held when mouse
/// mode starts does not click until it is pressed again (only press edges press).</para>
/// A background thread ticks every ~8 ms while active and waits on an event while inactive. All state
/// is guarded by one lock; input is sent under it, so nothing is sent once a stop has been applied.
/// No Win32 or WPF here: output, log and clock are injected.
/// </summary>
public sealed class MouseModeController : IDisposable
{
    /// <summary>Tick of the motion loop while active.</summary>
    private const int TickMs = 8;

    /// <summary>A longer gap (e.g. the thread was starved) is counted as this much, so the pointer
    /// never jumps.</summary>
    private const double MaxTickSeconds = 0.05;

    /// <summary>"Read keys" mask bits of A and B (spec §3 Device layer; Xbox naming).</summary>
    public const uint ButtonA = 0x2000;
    public const uint ButtonB = 0x1000;

    /// <summary>"Read keys" mask bits of the stick clicks L3 and R3 (same bits on both device paths).</summary>
    public const uint LeftStickClick = 0x2;
    public const uint RightStickClick = 0x4;

    private readonly object _gate = new();
    private readonly Func<StickSnapshot> _readSticks;
    private readonly IMouseModeOutput _output;
    private readonly Action<string> _log;
    private readonly Func<long> _clockMs;
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly MouseMotionProcessor _motion = new();
    private Thread? _thread;

    private MouseModeSettings _settings = new();
    private string? _profileId;
    private bool _connected, _paused, _recording, _disposed, _faulted;
    private bool _active;
    private uint _lastMask;
    private bool _leftHeld, _rightHeld, _middleHeld;

    /// <summary>Under the lock: the click bit of the stick that scrolls.</summary>
    private uint ScrollStickClick => _settings.PointerStick == MouseStick.Right ? LeftStickClick : RightStickClick;

    /// <param name="readSticks">Latest stick snapshot of the device layer (thread-safe).</param>
    /// <param name="output">Where clicks and motion go.</param>
    /// <param name="log">Log sink (Portuguese messages).</param>
    /// <param name="clockMs">Millisecond tick of the same clock as the snapshot's time
    /// (default <see cref="Environment.TickCount64"/>).</param>
    public MouseModeController(Func<StickSnapshot> readSticks, IMouseModeOutput output, Action<string> log, Func<long>? clockMs = null)
    {
        _readSticks = readSticks;
        _output = output;
        _log = log;
        _clockMs = clockMs ?? (() => Environment.TickCount64);
    }

    /// <summary>Mouse mode started (true) or stopped (false). Raised outside the lock, on the thread
    /// that caused the change.</summary>
    public event Action<bool>? ActiveChanged;

    public bool IsActive
    {
        get { lock (_gate) return _active; }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _thread != null) return;
            _thread = new Thread(Run) { IsBackground = true, Name = "MouseMode", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
    }

    // ------------------------------------------------------------------ state

    /// <summary>The active profile and its settings (at start, on a profile switch, an import or a
    /// settings change). A different profile always releases the held buttons.</summary>
    public void SetProfile(string profileId, MouseModeSettings settings)
    {
        var copy = MouseModeSettings.Normalize(settings.Clone());
        Update(() =>
        {
            bool otherProfile = _profileId != null && _profileId != profileId;
            bool otherStick = copy.PointerStick != _settings.PointerStick;
            _profileId = profileId;
            _settings = copy;
            if (otherProfile)
            {
                ReleaseButtons();
                _motion.Clear();
            }
            else if (otherStick)
            {
                _motion.Clear(); // the sticks swapped roles
                ReleaseMiddle(); // its release would come from the other stick's bit now
            }
        });
    }

    /// <summary>Controller connected in any mode (false while searching or not responding).</summary>
    public void SetConnected(bool connected) => Update(() => _connected = connected);

    /// <summary>"Pausar atalhos".</summary>
    public void SetPaused(bool paused) => Update(() => _paused = paused);

    /// <summary>"Gravar combinação" is listening (presses then only record).</summary>
    public void SetRecording(bool recording) => Update(() => _recording = recording);

    private bool ShouldBeActive => !_disposed && !_faulted && _settings.Enabled && _connected && !_paused && !_recording;

    /// <summary>Applies a change under the lock; a stop releases the buttons and clears the motion.</summary>
    private void Update(Action change)
    {
        bool? changed;
        lock (_gate)
        {
            if (_disposed) return;
            change();
            changed = ApplyActiveState();
        }
        _wake.Set();
        if (changed is bool now) ActiveChanged?.Invoke(now);
    }

    /// <summary>Under the lock: brings <see cref="_active"/> in line with the rules. Returns the new
    /// state when it changed.</summary>
    private bool? ApplyActiveState()
    {
        bool active = ShouldBeActive;
        if (active == _active) return null;
        _active = active;
        if (!active)
        {
            ReleaseButtons();
            _motion.Clear();
        }
        _log(active
            ? $"Modo mouse ativo (ponteiro no analógico {(_settings.PointerStick == MouseStick.Right ? "direito" : "esquerdo")})."
            : "Modo mouse parado.");
        return active;
    }

    // ------------------------------------------------------------------ clicks

    /// <summary>New "read keys" mask from the device thread (also 0 on loss and silence): A, B and
    /// scroll-stick-click edges press and release the left/right/middle button while active. The mask is
    /// always remembered, so a button already held when mouse mode starts does not click until it is
    /// pressed again.</summary>
    public void OnMask(uint mask)
    {
        lock (_gate)
        {
            if (_disposed) return;
            uint previous = _lastMask;
            _lastMask = mask;
            try
            {
                Edge(previous, mask, ButtonA, ref _leftHeld, MouseModeButton.Left);
                Edge(previous, mask, ButtonB, ref _rightHeld, MouseModeButton.Right);
                Edge(previous, mask, ScrollStickClick, ref _middleHeld, MouseModeButton.Middle);
            }
            catch (Exception ex)
            {
                _log("Erro no clique do modo mouse: " + ex.Message);
            }
        }
    }

    /// <summary>Under the lock.</summary>
    private void Edge(uint previous, uint mask, uint bit, ref bool held, MouseModeButton button)
    {
        bool now = (mask & bit) != 0, was = (previous & bit) != 0;
        if (now == was) return;
        if (now && _active && !held)
        {
            held = true;
            _output.ButtonDown(button);
        }
        else if (!now && held)
        {
            held = false;
            _output.ButtonUp(button);
        }
    }

    /// <summary>Under the lock: releases the buttons this mode holds.</summary>
    private void ReleaseButtons()
    {
        bool left = _leftHeld, right = _rightHeld;
        _leftHeld = _rightHeld = false;
        try
        {
            if (left) _output.ButtonUp(MouseModeButton.Left);
        }
        catch (Exception ex)
        {
            _log("Erro ao soltar o clique do modo mouse: " + ex.Message);
        }
        try
        {
            if (right) _output.ButtonUp(MouseModeButton.Right);
        }
        catch (Exception ex)
        {
            _log("Erro ao soltar o clique do modo mouse: " + ex.Message);
        }
        ReleaseMiddle();
    }

    /// <summary>Under the lock: releases the middle button if this mode holds it.</summary>
    private void ReleaseMiddle()
    {
        if (!_middleHeld) return;
        _middleHeld = false;
        try
        {
            _output.ButtonUp(MouseModeButton.Middle);
        }
        catch (Exception ex)
        {
            _log("Erro ao soltar o clique do modo mouse: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ motion loop

    private void Run()
    {
        try
        {
            long last = Stopwatch.GetTimestamp();
            while (true)
            {
                _wake.Reset(); // before reading the state: a change after this wakes the wait below
                bool active;
                lock (_gate)
                {
                    if (_disposed) return;
                    active = _active;
                }
                if (!active)
                {
                    _wake.Wait(); // no busy loop while inactive
                    last = Stopwatch.GetTimestamp();
                    continue;
                }

                Thread.Sleep(TickMs);
                long now = Stopwatch.GetTimestamp();
                double seconds = Math.Clamp((now - last) / (double)Stopwatch.Frequency, 0, MaxTickSeconds);
                last = now;
                var snapshot = _readSticks();
                var sticks = snapshot.PositionAt(_clockMs()); // stale data counts as centred

                lock (_gate)
                {
                    if (!_active || _disposed) continue; // stopped meanwhile: send nothing
                    var pointer = _settings.PointerStick == MouseStick.Right ? sticks.Right : sticks.Left;
                    var scroll = _settings.PointerStick == MouseStick.Right ? sticks.Left : sticks.Right;
                    var output = _motion.Step(pointer.X, pointer.Y, scroll.X, scroll.Y,
                        _settings.PointerSpeed, _settings.ScrollSpeed, seconds);
                    if (!output.IsEmpty)
                        _output.Motion(output.Dx, output.Dy, output.Wheel, output.HorizontalWheel);
                }
            }
        }
        catch (Exception ex)
        {
            Fault(ex);
        }
    }

    /// <summary>The loop failed: mouse mode turns off for the rest of the session (logged once), its
    /// buttons are released and the status stops showing it.</summary>
    private void Fault(Exception ex)
    {
        bool? changed;
        lock (_gate)
        {
            if (_disposed || _faulted) return;
            _faulted = true;
            _log("Modo mouse desligado até reiniciar o app por causa de um erro: " + ex);
            changed = ApplyActiveState();
        }
        if (changed is bool now) ActiveChanged?.Invoke(now);
    }

    /// <summary>Stops for good: releases held buttons, stops the loop; no input is sent afterwards.</summary>
    public void Dispose()
    {
        Thread? thread;
        bool wasActive;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            wasActive = _active;
            _active = false;
            ReleaseButtons();
            _motion.Clear();
            thread = _thread;
            _thread = null;
        }
        _wake.Set();
        if (thread != null && thread != Thread.CurrentThread) thread.Join(1000);
        if (wasActive) _log("Modo mouse parado.");
    }
}
