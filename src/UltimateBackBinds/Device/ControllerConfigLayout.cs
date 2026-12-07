using System;
using System.Collections.Generic;
using System.Linq;
using UltimateBackBinds.Core;

namespace UltimateBackBinds.Device;

/// <summary>One write to the controller config: bytes at an offset (at most 45 bytes per request).</summary>
public sealed record ConfigPatch(int Offset, byte[] Data)
{
    public int End => Offset + Data.Length;
    public override string ToString() => $"@0x{Offset:X3} {Convert.ToHexString(Data)}";
}

/// <summary>What an apply would write: the resulting active slot and the minimal patches.</summary>
/// <param name="Slot">cur_slot after the patches (0–2 custom profile, 3 = controller default profile).</param>
/// <param name="EnablesSlot">True when custom profile 0 is enabled and activated by this plan.</param>
public sealed record ControllerConfigPlan(int Slot, bool EnablesSlot, IReadOnlyList<ConfigPatch> Patches);

/// <summary>First place where a config read leaves the recognised layout.</summary>
/// <param name="Offset">Byte offset of the field (for a wrong length: the shorter of the two lengths).</param>
/// <param name="Field">Field name in the layout notation, e.g. "cur_slot" or "map_key[0].key[5]".</param>
/// <param name="Value">The value found (for a wrong length: the length).</param>
public sealed record ConfigLayoutMismatch(int Offset, string Field, uint Value)
{
    public override string ToString() => $"0x{Offset:X3} {Field} = 0x{Value:X}";
}

/// <summary>
/// Layout of the controller's 1592-byte custom config record (see docs/research/dongle-protocol.md,
/// verified on hardware 2026-12-01) and the pure functions that decide what to write. Nothing here
/// does I/O.
/// <code>
///   flag[3]      u32 @0      per custom profile, enabled = 0x20200911
///   crc_value    u16 @12     never touched
///   cur_slot     u16 @18     0–2 custom profile, 3 = controller default profile
///   map_key[3]   @0xE0 + 0x5C·s : u32 flag + key[22] u32
///                key[0..17] = A B X Y LB RB LT RT L3 R3 View Menu Share Home ↑ ↓ ← →
///                key[18..21] = extras PR PL L4 R4 (0 = unmapped)
/// </code>
/// </summary>
public static class ControllerConfigLayout
{
    public const int ConfigSize = 0x638;
    public const int MaxChunk = 45;
    public const int CustomSlotCount = 3;
    public const int DefaultSlot = 3;
    public const uint SlotEnabled = 0x20200911;
    public const int CurSlotOffset = 18;
    public const int CrcOffset = 12;
    public const int MapKeyBase = 0xE0;
    public const int MapKeyStride = 0x5C;
    public const int KeyCount = 22;
    public const int FirstExtraKey = 18;
    public const int IdentityKeyCount = 18;

    /// <summary>
    /// key[0..17] mapped to themselves (XInput output codes). The official app's Reset leaves A↔B and
    /// X↔Y swapped; this is the verified identity.
    /// </summary>
    public static readonly uint[] IdentityTable =
    {
        0x2000, 0x1000, 0x10, 0x20,          // A B X Y
        0x400, 0x800, 0x4000, 0x8000,        // LB RB LT RT
        0x2, 0x4, 0x8, 0x1,                  // L3 R3 View Menu
        0x10000, 0x20000,                    // Share Home
        0x200, 0x100, 0x80, 0x40,            // Up Down Left Right
    };

    public static int FlagOffset(int slot) => 4 * slot;
    public static int MapKeyOffset(int slot) => MapKeyBase + MapKeyStride * slot;
    public static int KeyOffset(int slot, int key) => MapKeyOffset(slot) + 4 + 4 * key;

    /// <summary>Firmware key index of an extra button: PR 18, PL 19, L4 20, R4 21.</summary>
    public static int ExtraKeyIndex(ExtraButton b) => b switch
    {
        ExtraButton.PR => 18,
        ExtraButton.PL => 19,
        ExtraButton.L4 => 20,
        ExtraButton.R4 => 21,
        _ => throw new ArgumentOutOfRangeException(nameof(b)),
    };

    /// <summary>Output code of a target (OR'ed for a combination).</summary>
    public static uint TargetCode(ControllerTarget t) => t switch
    {
        ControllerTarget.A => 0x2000,
        ControllerTarget.B => 0x1000,
        ControllerTarget.X => 0x10,
        ControllerTarget.Y => 0x20,
        ControllerTarget.LB => 0x400,
        ControllerTarget.RB => 0x800,
        ControllerTarget.LT => 0x4000,
        ControllerTarget.RT => 0x8000,
        ControllerTarget.L3 => 0x2,
        ControllerTarget.R3 => 0x4,
        ControllerTarget.View => 0x8,
        ControllerTarget.Menu => 0x1,
        ControllerTarget.Up => 0x200,
        ControllerTarget.Down => 0x100,
        ControllerTarget.Left => 0x80,
        ControllerTarget.Right => 0x40,
        _ => 0,
    };

    public static uint Code(IEnumerable<ControllerTarget> targets) =>
        targets.Aggregate(0u, (code, t) => code | TargetCode(t));

    /// <summary>
    /// Desired value of key[18..21] (index 0 = PR … 3 = R4): the OR of each extra's targets, or 0.
    /// </summary>
    public static uint[] DesiredExtras(IReadOnlyDictionary<ExtraButton, IReadOnlyList<ControllerTarget>> targets)
    {
        var desired = new uint[4];
        foreach (var (button, list) in targets)
            desired[ExtraKeyIndex(button) - FirstExtraKey] = Code(list);
        return desired;
    }

    /// <summary>Value of an erased flag or key (flash never written).</summary>
    public const uint Erased = 0xFFFFFFFF;

    /// <summary>Every output code a key may hold: the OR of the identity table (incl. Share and Home).</summary>
    public static readonly uint KnownTargetBits = IdentityTable.Aggregate(0u, (all, code) => all | code);

    /// <summary>
    /// Recognised-layout gate (spec §3 Controller remap): null when <paramref name="config"/> matches
    /// the known layout, otherwise its first mismatch in offset order. Known layout: length 0x638;
    /// each flag[s] (s = 0–2) is 0, erased or enabled; cur_slot 0–3; each map_key[s].flag is 0, erased
    /// or enabled; a slot whose map_key flag is erased has all 22 keys erased and its flag[s] is not
    /// enabled (reported at flag[s]); every other slot's keys
    /// are 0 or an OR of known target codes. A config that fails is never used for an apply or a
    /// restore (nothing written, no backup).
    /// </summary>
    public static ConfigLayoutMismatch? FindLayoutMismatch(byte[] config)
    {
        if (config.Length != ConfigSize) return new ConfigLayoutMismatch(Math.Min(config.Length, ConfigSize), "length", (uint)config.Length);

        for (int s = 0; s < CustomSlotCount; s++)
        {
            uint flag = U32(config, FlagOffset(s));
            if (!IsKnownFlag(flag)) return new ConfigLayoutMismatch(FlagOffset(s), $"flag[{s}]", flag);
            // An enabled slot over an erased map: writing its extras would leave a state this gate
            // refuses afterwards (also blocking a restore), so it is rejected up front.
            if (flag == SlotEnabled && U32(config, MapKeyOffset(s)) == Erased)
                return new ConfigLayoutMismatch(FlagOffset(s), $"flag[{s}] (map_key[{s}] erased)", flag);
        }

        ushort slot = U16(config, CurSlotOffset);
        if (slot > DefaultSlot) return new ConfigLayoutMismatch(CurSlotOffset, "cur_slot", slot);

        for (int s = 0; s < CustomSlotCount; s++)
        {
            uint mapFlag = U32(config, MapKeyOffset(s));
            if (!IsKnownFlag(mapFlag)) return new ConfigLayoutMismatch(MapKeyOffset(s), $"map_key[{s}].flag", mapFlag);
            for (int k = 0; k < KeyCount; k++)
            {
                uint key = U32(config, KeyOffset(s, k));
                bool ok = mapFlag == Erased ? key == Erased : (key & ~KnownTargetBits) == 0;
                if (!ok) return new ConfigLayoutMismatch(KeyOffset(s, k), $"map_key[{s}].key[{k}]", key);
            }
        }
        return null;
    }

    private static bool IsKnownFlag(uint flag) => flag is 0 or Erased or SlotEnabled;

    public static uint U32(byte[] config, int offset) => BitConverter.ToUInt32(config, offset);
    public static ushort U16(byte[] config, int offset) => BitConverter.ToUInt16(config, offset);

    /// <summary>
    /// Minimal patches that make the controller's active custom profile use <paramref name="desired"/>
    /// for its extras (spec §3 Controller remap, Apply steps 3–4):
    /// the active slot if cur_slot is 0–2 and its flag is enabled (only key[18..21]); otherwise, only
    /// when a desired entry is non-zero, enable custom profile 0 (flag, map flag, identity key[0..17],
    /// extras) and activate it with cur_slot = 0 (written last). Fields that already hold the wanted
    /// value are skipped; crc_value is never touched.
    /// </summary>
    /// <param name="ownsExtras">True once BackBinds has written to the controller (the backup
    /// exists). Before that an all-zero desired state never writes, so a controller that was never
    /// given "Botão do controle" targets stays untouched.</param>
    public static ControllerConfigPlan PlanApply(byte[] config, IReadOnlyList<uint> desired, bool ownsExtras)
    {
        if (config.Length != ConfigSize) throw new ArgumentException("Config must have 1592 bytes.", nameof(config));
        if (desired.Count != 4) throw new ArgumentException("Four extra values expected.", nameof(desired));

        var patches = new List<ConfigPatch>();
        int current = U16(config, CurSlotOffset);
        if (!ownsExtras && desired.All(d => d == 0))
            return new ControllerConfigPlan(current, false, patches);
        if (current < CustomSlotCount && U32(config, FlagOffset(current)) == SlotEnabled)
        {
            AddWords(patches, config, KeyOffset(current, FirstExtraKey), desired);
            return new ControllerConfigPlan(current, false, patches);
        }
        if (desired.All(d => d == 0))
            return new ControllerConfigPlan(current, false, patches);

        const int slot = 0;
        AddWords(patches, config, FlagOffset(slot), new[] { SlotEnabled });
        AddWords(patches, config, MapKeyOffset(slot), new[] { SlotEnabled });
        AddWords(patches, config, KeyOffset(slot, 0), IdentityTable);
        AddWords(patches, config, KeyOffset(slot, FirstExtraKey), desired);
        if (current != slot) patches.Add(new ConfigPatch(CurSlotOffset, new byte[] { 0, 0 })); // activate last
        return new ControllerConfigPlan(slot, true, patches);
    }

    /// <summary>
    /// Appends patches for the u32 entries that differ from <paramref name="config"/>; consecutive
    /// differing entries share one patch (at most 11 entries = 44 bytes).
    /// </summary>
    private static void AddWords(List<ConfigPatch> patches, byte[] config, int offset, IReadOnlyList<uint> values)
    {
        const int maxWords = MaxChunk / 4;
        int i = 0;
        while (i < values.Count)
        {
            if (U32(config, offset + 4 * i) == values[i]) { i++; continue; }
            int start = i;
            while (i < values.Count && i - start < maxWords && U32(config, offset + 4 * i) != values[i]) i++;
            var data = new byte[4 * (i - start)];
            for (int k = start; k < i; k++) BitConverter.GetBytes(values[k]).CopyTo(data, 4 * (k - start));
            patches.Add(new ConfigPatch(offset + 4 * start, data));
        }
    }

    /// <summary>
    /// True when an apply patch stays inside the fields the v0.4 contract allows: slot flags,
    /// cur_slot and the map_key records (flag, identity table and extras). Never crc_value.
    /// </summary>
    public static bool IsApplyWritable(ConfigPatch p)
    {
        if (p.Data.Length == 0 || p.Data.Length > MaxChunk || p.Offset < 0 || p.End > ConfigSize) return false;
        bool inFlags = p.End <= FlagOffset(CustomSlotCount);
        bool inCurSlot = p.Offset >= CurSlotOffset && p.End <= CurSlotOffset + 2;
        bool inMapKeys = p.Offset >= MapKeyBase && p.End <= MapKeyOffset(CustomSlotCount);
        return inFlags || inCurSlot || inMapKeys;
    }

    /// <summary>
    /// Stricter check against the plan the patch belongs to: when enabling custom profile 0 only
    /// flag[0], map_key[0] (flag + keys) and cur_slot; otherwise only key[18..21] of the plan's slot.
    /// </summary>
    public static bool IsApplyWritable(ConfigPatch p, ControllerConfigPlan plan)
    {
        if (!IsApplyWritable(p)) return false;
        static bool Within(ConfigPatch p, int start, int end) => p.Offset >= start && p.End <= end;
        if (plan.EnablesSlot)
            return plan.Slot == 0 &&
                   (Within(p, FlagOffset(0), FlagOffset(1)) ||
                    Within(p, MapKeyOffset(0), MapKeyOffset(1)) ||
                    Within(p, CurSlotOffset, CurSlotOffset + 2));
        return plan.Slot is >= 0 and < CustomSlotCount &&
               Within(p, KeyOffset(plan.Slot, FirstExtraKey), KeyOffset(plan.Slot, KeyCount));
    }

    /// <summary>Copy of <paramref name="config"/> with the patches applied.</summary>
    public static byte[] ApplyPatches(byte[] config, IEnumerable<ConfigPatch> patches)
    {
        var result = (byte[])config.Clone();
        foreach (var p in patches) p.Data.CopyTo(result, p.Offset);
        return result;
    }

    /// <summary>
    /// Every byte range where <paramref name="current"/> differs from <paramref name="backup"/>, in
    /// chunks of at most 45 bytes holding the backup's bytes (used by "Restaurar").
    /// </summary>
    public static List<ConfigPatch> RestorePatches(byte[] current, byte[] backup)
    {
        if (current.Length != ConfigSize || backup.Length != ConfigSize) throw new ArgumentException("Config must have 1592 bytes.");
        var patches = new List<ConfigPatch>();
        for (int i = 0; i < ConfigSize; i++)
        {
            if (current[i] == backup[i]) continue;
            int j = i;
            while (j < ConfigSize && current[j] != backup[j] && j - i < MaxChunk) j++;
            patches.Add(new ConfigPatch(i, backup[i..j]));
            i = j - 1;
        }
        return patches;
    }

    /// <summary>Offsets (hex) where two configs differ, for the log.</summary>
    public static string DescribeDifferences(byte[] a, byte[] b)
    {
        var ranges = new List<string>();
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            if (a[i] == b[i]) continue;
            int j = i;
            while (j < n && a[j] != b[j]) j++;
            ranges.Add(j - i == 1 ? $"0x{i:X3}" : $"0x{i:X3}..0x{j - 1:X3}");
            i = j;
        }
        return ranges.Count == 0 ? "nenhuma" : string.Join(", ", ranges);
    }
}
