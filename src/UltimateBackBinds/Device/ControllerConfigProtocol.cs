using System;

namespace UltimateBackBinds.Device;

/// <summary>
/// Request packets of the controller config channel, byte-for-byte as the official app builds them
/// (verified with tools/DongleProtocolProbe on 2026-12-01). Pure; I/O lives in
/// <see cref="ControllerConfigChannel"/>. Only these commands exist here:
/// <code>
///   config write  81 04 01 00 | 00 00 | len u16 | CRC-16/MODBUS(data) u16 | total u32 | offset u32 | data
///   config read   81 04 02 00 | same header, data area filled with 0xCC
///   commit        81 04 06 00 23 01      (ack cmd 6)
///   Reportstate   81 04 07 00 &lt;0|1&gt; 00
/// </code>
/// </summary>
public static class ControllerConfigProtocol
{
    public const int ReportLength = 64;
    public const int PayloadOffset = 18;
    public const byte WriteCmd = 0x01, ReadCmd = 0x02, CommitCmd = 0x06, ReportStateCmd = 0x07;

    public static ushort Crc16Modbus(byte[] data, int offset, int count)
    {
        ushort crc = 0xFFFF;
        for (int i = 0; i < count; i++)
        {
            crc ^= data[offset + i];
            for (int bit = 0; bit < 8; bit++)
                crc = (ushort)((crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1);
        }
        return crc;
    }

    private static byte[] DataRequest(byte cmd, int offset, int length, int total)
    {
        if (length <= 0 || length > ControllerConfigLayout.MaxChunk) throw new ArgumentOutOfRangeException(nameof(length));
        var q = new byte[ReportLength];
        q[0] = 0x81; q[1] = 0x04; q[2] = cmd;
        q[6] = (byte)length;
        BitConverter.GetBytes(total).CopyTo(q, 10);
        BitConverter.GetBytes(offset).CopyTo(q, 14);
        return q;
    }

    private static void SetCrc(byte[] q, int length)
    {
        ushort crc = Crc16Modbus(q, PayloadOffset, length);
        q[8] = (byte)crc;
        q[9] = (byte)(crc >> 8);
    }

    /// <summary>cmd 2: read <paramref name="length"/> (≤ 45) bytes at <paramref name="offset"/>.</summary>
    public static byte[] ReadRequest(int offset, int length, int total = ControllerConfigLayout.ConfigSize)
    {
        var q = DataRequest(ReadCmd, offset, length, total);
        for (int i = 0; i < length; i++) q[PayloadOffset + i] = 0xCC;
        SetCrc(q, length);
        return q;
    }

    /// <summary>The 20-byte header read the official app uses for cur_slot (total = 20).</summary>
    public static byte[] SlotReadRequest() => ReadRequest(0, 20, 20);

    /// <summary>cmd 1: write <paramref name="data"/> (≤ 45 bytes) at <paramref name="offset"/>.</summary>
    public static byte[] WriteRequest(int offset, byte[] data)
    {
        if (offset < 0 || offset + data.Length > ControllerConfigLayout.ConfigSize) throw new ArgumentOutOfRangeException(nameof(offset));
        var q = DataRequest(WriteCmd, offset, data.Length, ControllerConfigLayout.ConfigSize);
        data.CopyTo(q, PayloadOffset);
        SetCrc(q, data.Length);
        return q;
    }

    public static byte[] CommitRequest()
    {
        var q = new byte[ReportLength];
        new byte[] { 0x81, 0x04, CommitCmd, 0x00, 0x23, 0x01 }.CopyTo(q, 0);
        return q;
    }

    public static byte[] ReportStateRequest(bool on)
    {
        var q = new byte[ReportLength];
        new byte[] { 0x81, 0x04, ReportStateCmd, 0x00, (byte)(on ? 1 : 0), 0x00 }.CopyTo(q, 0);
        return q;
    }

    /// <summary>Payload length of a reply (u16 at bytes 6..7).</summary>
    public static int ReplyLength(byte[] reply) => reply[6] | reply[7] << 8;

    /// <summary>
    /// Compares the builders with request bytes recovered from the official app (the same vectors the
    /// probe checks). Writes are refused if this ever fails.
    /// </summary>
    public static bool SelfCheck()
    {
        var slot = SlotReadRequest();
        var chunk = ReadRequest(0, 45);
        var write = WriteRequest(0x130, new byte[] { 0x00, 0x20, 0x00, 0x00 });
        return Convert.ToHexString(slot, 0, 18) == "8104020000001400" + "9E3D" + "14000000" + "00000000"
            && Convert.ToHexString(chunk, 8, 2) == "5B4F"
            && Convert.ToHexString(write, 0, 22) == "8104010000000400" + "01EE" + "38060000" + "30010000" + "00200000";
    }
}
