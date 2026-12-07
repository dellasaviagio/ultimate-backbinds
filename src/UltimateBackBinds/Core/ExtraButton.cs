namespace UltimateBackBinds.Core;

/// <summary>The four extra buttons of the 8BitDo Ultimate 2 Wireless.</summary>
public enum ExtraButton { L4, R4, PL, PR }

public static class ExtraButtons
{
    public static readonly ExtraButton[] All = { ExtraButton.L4, ExtraButton.R4, ExtraButton.PL, ExtraButton.PR };

    /// <summary>
    /// Bit in the 32-bit (post-mapping) button mask returned by the dongle's "read keys" query.
    /// Only valid while the button is mapped to itself ("N") in the controller's firmware profile.
    /// </summary>
    public static uint Mask(ExtraButton b) => b switch
    {
        ExtraButton.L4 => 0x00200000, // P3
        ExtraButton.R4 => 0x40000000, // P4
        ExtraButton.PL => 0x04000000, // P2
        ExtraButton.PR => 0x02000000, // P1
        _ => 0,
    };
}
