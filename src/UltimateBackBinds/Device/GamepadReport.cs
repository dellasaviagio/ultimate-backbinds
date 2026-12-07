using System;

namespace UltimateBackBinds.Device;

/// <summary>
/// Decodes the controller's standard game-pad input report (DirectInput via the dongle and
/// Bluetooth LE, spec §3 "Game-pad report path"; evidence <c>research/dongle-protocol.md</c>, probe
/// 2026-12-02) into the same 32-bit "read keys" mask the vendor path delivers, so the binding engine,
/// the combination monitor and the figure work unchanged. Only bytes 0..10 are read; bytes 14 and
/// later (battery, motion) are ignored. Pure: no Win32, no WPF.
/// </summary>
public static class GamepadReport
{
    /// <summary>Report id of the game-pad input report.</summary>
    public const byte ReportId = 0x01;

    /// <summary>Shortest report accepted (report id through the extra-button byte and padding).</summary>
    public const int MinLength = 15;

    private const int HatOffset = 1;
    private const int ButtonsLowOffset = 8;
    private const int ButtonsHighOffset = 9;
    private const int ExtrasOffset = 10;

    // "read keys" mask bits (spec §3 Device layer; Xbox naming).
    private const uint A = 0x2000, B = 0x1000, X = 0x10, Y = 0x20, LB = 0x400, RB = 0x800;
    private const uint LT = 0x4000, RT = 0x8000, View = 0x8, Menu = 0x1, Home = 0x20000, L3 = 0x2, R3 = 0x4;
    private const uint Up = 0x200, Down = 0x100, Left = 0x80, Right = 0x40;
    private const uint PR = 0x02000000, PL = 0x04000000, L4 = 0x00200000, R4 = 0x40000000;

    /// <summary>(report bit, mask bit) of <c>data[8]</c>.</summary>
    private static readonly (byte Bit, uint Mask)[] ButtonsLow =
    {
        (0x01, A), (0x02, B), (0x04, PR), (0x08, X), (0x10, Y), (0x20, PL), (0x40, LB), (0x80, RB),
    };

    /// <summary>(report bit, mask bit) of <c>data[9]</c>.</summary>
    private static readonly (byte Bit, uint Mask)[] ButtonsHigh =
    {
        (0x01, LT), (0x02, RT), (0x04, View), (0x08, Menu), (0x10, Home), (0x20, L3), (0x40, R3),
    };

    /// <summary>(report bit, mask bit) of <c>data[10]</c>.</summary>
    private static readonly (byte Bit, uint Mask)[] Extras =
    {
        (0x01, L4), (0x02, R4),
    };

    /// <summary>
    /// The mask of one input report, or false when it is not a game-pad report (wrong report id or
    /// shorter than <see cref="MinLength"/>), in which case it must be ignored.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> report, out uint mask)
    {
        mask = 0;
        if (report.Length < MinLength || report[0] != ReportId) return false;
        mask = Map(report[ButtonsLowOffset], ButtonsLow)
             | Map(report[ButtonsHighOffset], ButtonsHigh)
             | Map(report[ExtrasOffset], Extras)
             | Hat(report[HatOffset]);
        return true;
    }

    /// <summary>D-pad bits of a hat value: 0 up, then clockwise in steps of 45° to 7 up-left;
    /// any other value (0x0F when idle) is centred.</summary>
    public static uint Hat(byte value) => value switch
    {
        0 => Up,
        1 => Up | Right,
        2 => Right,
        3 => Down | Right,
        4 => Down,
        5 => Down | Left,
        6 => Left,
        7 => Up | Left,
        _ => 0,
    };

    private static uint Map(byte value, (byte Bit, uint Mask)[] table)
    {
        uint mask = 0;
        foreach (var (bit, bitMask) in table)
            if ((value & bit) != 0) mask |= bitMask;
        return mask;
    }
}
