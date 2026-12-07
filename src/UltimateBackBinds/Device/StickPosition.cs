using System;

namespace UltimateBackBinds.Device;

/// <summary>
/// The four analog stick bytes of one reply/report (spec §3 Device layer "Sticks" and "Mouse mode";
/// evidence <c>research/dongle-protocol.md</c> "Analog sticks", probe 2026-12-07): u8 0..255, X grows
/// to the right, Y grows downward, centre ≈ 0x7F/0x80. Read from data the app already receives; no
/// command is sent for it. Pure: no Win32, no WPF.
/// </summary>
public readonly record struct StickPosition(byte LeftX, byte LeftY, byte RightX, byte RightY)
{
    /// <summary>Vendor path: offset of LX in the "read keys" reply (LX, LY, RX, RY at 22..25).</summary>
    public const int VendorReplyOffset = 22;

    /// <summary>Game-pad report path: offset of LX in the input report (LX, LY, RX, RY at 2..5).</summary>
    public const int GamepadReportOffset = 2;

    /// <summary>Half of the u8 range: the exact middle between 0 and 255.</summary>
    public const double AxisMiddle = 127.5;

    /// <summary>Both sticks released (the vendor path's idle bytes <c>80 7F 80 7F</c>); used whenever
    /// the input is reset (loss, no response, path switch, silence).</summary>
    public static readonly StickPosition Centre = new(0x80, 0x7F, 0x80, 0x7F);

    /// <summary>Left stick, normalized: X positive = right, Y positive = down (the screen direction).</summary>
    public (double X, double Y) Left => (Normalize(LeftX), Normalize(LeftY));

    /// <summary>Right stick, normalized: X positive = right, Y positive = down (the screen direction).</summary>
    public (double X, double Y) Right => (Normalize(RightX), Normalize(RightY));

    /// <summary>One axis byte as (v − 127.5) / 127.5, clamped to [−1, 1].</summary>
    public static double Normalize(byte value) => Math.Clamp((value - AxisMiddle) / AxisMiddle, -1.0, 1.0);

    /// <summary>The sticks of a vendor "read keys" reply (bytes 22..25). False when it is too short.</summary>
    public static bool TryFromVendorReply(ReadOnlySpan<byte> reply, out StickPosition position) =>
        TryRead(reply, VendorReplyOffset, out position);

    /// <summary>The sticks of a game-pad input report (bytes 2..5). False for a report the decoder
    /// ignores (wrong report id or shorter than <see cref="GamepadReport.MinLength"/>).</summary>
    public static bool TryFromGamepadReport(ReadOnlySpan<byte> report, out StickPosition position)
    {
        position = Centre;
        if (report.Length < GamepadReport.MinLength || report[0] != GamepadReport.ReportId) return false;
        return TryRead(report, GamepadReportOffset, out position);
    }

    private static bool TryRead(ReadOnlySpan<byte> data, int offset, out StickPosition position)
    {
        position = Centre;
        if (data.Length < offset + 4) return false;
        position = new StickPosition(data[offset], data[offset + 1], data[offset + 2], data[offset + 3]);
        return true;
    }

    /// <summary>The four bytes in one 32-bit value (LX in the low byte), for a lock-free snapshot.</summary>
    public uint Packed => (uint)(LeftX | LeftY << 8 | RightX << 16 | RightY << 24);

    public static StickPosition FromPacked(uint packed) =>
        new((byte)packed, (byte)(packed >> 8), (byte)(packed >> 16), (byte)(packed >> 24));
}

/// <summary>
/// The latest stick bytes and when they were last updated from an accepted reply/report (a
/// millisecond tick, e.g. <see cref="Environment.TickCount64"/>). Stick data counts only while it is
/// fresh: a snapshot older than <see cref="FreshForMs"/> is treated as centred, so a link that drops
/// while a stick is tilted never keeps the pointer moving. This rule affects only the sticks — not the
/// button mask, held buttons or the connection state. Pure.
/// </summary>
public readonly record struct StickSnapshot(StickPosition Position, long UpdatedAtMs)
{
    /// <summary>How long stick data stays valid without a new reply/report.</summary>
    public const long FreshForMs = 250;

    /// <summary>No data yet (centred, never fresh).</summary>
    public static readonly StickSnapshot None = new(StickPosition.Centre, long.MinValue);

    /// <summary>Updated at most <see cref="FreshForMs"/> before <paramref name="nowMs"/>. A time a
    /// little ahead of "now" (the two values are read separately) counts as fresh.</summary>
    public bool IsFresh(long nowMs) => UpdatedAtMs != long.MinValue && nowMs - UpdatedAtMs <= FreshForMs;

    /// <summary>The position to use at <paramref name="nowMs"/>: the stored one while fresh, else centred.</summary>
    public StickPosition PositionAt(long nowMs) => IsFresh(nowMs) ? Position : StickPosition.Centre;
}
