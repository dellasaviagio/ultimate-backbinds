namespace UltimateBackBinds.Core;

/// <summary>
/// Detects the profile-switch combination in the stream of button masks (spec §3 Profile switching).
/// The named buttons held must be exactly the combination (another named button held prevents it);
/// after <see cref="HoldMs"/> of holding it fires once, and fires again only after at least one of
/// its buttons was released. Time is passed in (milliseconds of a monotonic clock), so the rules
/// are pure and testable; the caller schedules a <see cref="Tick"/> at <see cref="DueAt"/>.
/// </summary>
public sealed class ControllerComboDetector
{
    public const long HoldMs = 1000;

    private uint _combo;
    private long? _holdStart;
    private bool _armed = true;

    public uint Combo => _combo;

    /// <summary>When the current hold reaches the threshold, or null when nothing is pending.</summary>
    public long? DueAt => _holdStart is long start && _armed ? start + HoldMs : null;

    /// <summary>Changes the combination (0 = off). If it is already held, it must be released first.</summary>
    public void SetCombo(uint combo, uint currentMask)
    {
        _combo = ControllerButtonMask.NormalizeCombo(combo);
        _holdStart = null;
        _armed = _combo == 0 || (ControllerButtonMask.Known(currentMask) & _combo) != _combo;
    }

    /// <summary>Feeds a new mask. Returns when to call <see cref="Tick"/>, or null.</summary>
    public long? OnMask(uint mask, long now)
    {
        if (_combo == 0)
        {
            _holdStart = null;
            return null;
        }
        uint known = ControllerButtonMask.Known(mask);
        if (known == _combo)
        {
            if (_armed && _holdStart == null) _holdStart = now;
            return DueAt;
        }
        _holdStart = null;
        if ((known & _combo) != _combo) _armed = true; // one of its buttons released: may fire again
        return null;
    }

    /// <summary>True exactly once per hold, when the combination has been held for <see cref="HoldMs"/>.</summary>
    public bool Tick(long now)
    {
        if (DueAt is not long due || now < due) return false;
        _armed = false;
        _holdStart = null;
        return true;
    }
}

public enum ComboRecordingState { Recording, Finished }

/// <summary>
/// Records a profile-switch combination ("Gravar combinação"): the buttons held together, i.e. the
/// largest set of named buttons held at the same time during the recording (on a tie, the latest).
/// Buttons tapped one after the other do not add up. It finishes once every button has been
/// released for <see cref="ReleaseMs"/> (after something was pressed) or after <see cref="MaxMs"/>;
/// the result needs at least <see cref="ControllerButtonMask.MinComboButtons"/> buttons. Unknown
/// bits are ignored. Esc (cancel) is handled by the caller. Pure: time is passed in.
/// </summary>
public sealed class ControllerComboRecorder
{
    public const long ReleaseMs = 1000;
    public const long MaxMs = 6000;

    private readonly long _start;
    private uint _largest;
    private long? _releasedSince;

    public ControllerComboRecorder(long now, uint currentMask)
    {
        _start = now;
        OnMask(currentMask, now);
    }

    /// <summary>The largest set of named buttons held together so far.</summary>
    public uint Recorded => _largest;

    /// <summary>The recorded combination, or 0 when it has fewer than 2 named buttons.</summary>
    public uint Result => ControllerButtonMask.NormalizeCombo(_largest);

    public ComboRecordingState OnMask(uint mask, long now)
    {
        uint known = ControllerButtonMask.Known(mask);
        if (known != 0 && ControllerButtonMask.CountKnown(known) >= ControllerButtonMask.CountKnown(_largest))
            _largest = known; // a tie keeps the latest set
        if (known != 0) _releasedSince = null;
        else if (_largest != 0 && _releasedSince == null) _releasedSince = now;
        return Tick(now);
    }

    public ComboRecordingState Tick(long now)
    {
        if (now - _start >= MaxMs) return ComboRecordingState.Finished;
        if (_releasedSince is long released && now - released >= ReleaseMs) return ComboRecordingState.Finished;
        return ComboRecordingState.Recording;
    }
}
