namespace UltimateBackBinds.Device;

/// <summary>
/// Derives the LT/RT bits of the vendor "read keys" mask from the analog triggers of the same reply
/// (spec §3 Device layer, LT/RT fix): the dongle never sets <c>0x4000</c>/<c>0x8000</c> itself, so a
/// trigger counts as pressed from <see cref="PressThreshold"/> and as released below
/// <see cref="ReleaseThreshold"/> (hysteresis, so a trigger resting near the threshold does not
/// flicker). One instance per vendor session; not thread-safe (device thread only). Pure: no Win32.
/// </summary>
public sealed class AnalogTriggerButtons
{
    /// <summary>Reply byte of the right trigger (0..255).</summary>
    public const int RightTriggerOffset = 26;

    /// <summary>Reply byte of the left trigger (0..255).</summary>
    public const int LeftTriggerOffset = 27;

    public const byte PressThreshold = 0x80;
    public const byte ReleaseThreshold = 0x60;

    public const uint LeftTriggerBit = 0x4000;
    public const uint RightTriggerBit = 0x8000;

    private bool _left, _right;

    /// <summary>
    /// The mask with LT/RT added while the corresponding trigger counts as pressed. Bits the reply
    /// already carries are kept.
    /// </summary>
    public uint Apply(uint mask, byte rightTrigger, byte leftTrigger)
    {
        _left = Next(_left, leftTrigger);
        _right = Next(_right, rightTrigger);
        if (_left) mask |= LeftTriggerBit;
        if (_right) mask |= RightTriggerBit;
        return mask;
    }

    /// <summary>The mask of a readKeys reply buffer (64-byte report; u32 LE at byte 18, triggers at
    /// bytes 26/27).</summary>
    public uint Apply(uint mask, byte[] reply) =>
        Apply(mask, reply[RightTriggerOffset], reply[LeftTriggerOffset]);

    /// <summary>Forgets both triggers (e.g. when the mask is reset to 0 after missed replies).</summary>
    public void Reset() => _left = _right = false;

    private static bool Next(bool pressed, byte value) =>
        pressed ? value >= ReleaseThreshold : value >= PressThreshold;
}
