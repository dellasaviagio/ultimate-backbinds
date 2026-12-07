using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UltimateBackBinds.Core;
using UltimateBackBinds.Device;

// ControllerLayoutCheck — offline assertions for the controller config encoder used by
// "Botão do controle" (spec §3 Controller remap, §4). Pure computation on a saved config dump;
// it never opens a HID device.
//
// Usage: ControllerLayoutCheck [config.bin]
//   default: evidence/controller-config/2026-12-01-original.bin under the project root
//   (the folder that holds UltimateBackBinds.slnx). Exit code 0 only if every assertion passes.
//   The evidence/ folder is kept on the author's machine and is not part of the public repository:
//   without it (and without an argument) the check reports SKIPPED and exits 0; with evidence/
//   present a missing dump still fails.
static class Program
{
    private const string EvidenceRelativePath = "evidence/controller-config/2026-12-01-original.bin";
    private const string EvidenceSha256 = "825B200B3DEB403677C73F45902FD464E6C71E4F282B182B466841EF97F080A7";

    private static int _failures;

    private static void Check(string name, bool ok, string detail = "")
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  — " + detail : "")}");
        if (!ok) _failures++;
    }

    private static string Show(IEnumerable<ConfigPatch> patches) => string.Join(", ", patches.Select(p => p.ToString()));

    private static string? FindProjectRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "UltimateBackBinds.slnx"))) return dir.FullName;
        return null;
    }

    private static uint[] Desired(params (ExtraButton Button, ControllerTarget[] Targets)[] entries)
    {
        var map = ExtraButtons.All.ToDictionary(b => b, b => (IReadOnlyList<ControllerTarget>)Array.Empty<ControllerTarget>());
        foreach (var (button, targets) in entries) map[button] = targets;
        return ControllerConfigLayout.DesiredExtras(map);
    }

    private static byte[] WithU32(byte[] config, int offset, uint value)
    {
        var copy = (byte[])config.Clone();
        BitConverter.GetBytes(value).CopyTo(copy, offset);
        return copy;
    }

    private static byte[] WithU16(byte[] config, int offset, ushort value)
    {
        var copy = (byte[])config.Clone();
        BitConverter.GetBytes(value).CopyTo(copy, offset);
        return copy;
    }

    /// <summary>
    /// Recognised-layout gate (spec §3 Controller remap): the evidence config and configs as BackBinds
    /// writes them pass; altered copies fail at their first mismatching offset.
    /// </summary>
    private static void RecognisedLayout(byte[] original, byte[] patched, ControllerConfigPlan clear, byte[] slot1)
    {
        static string Describe(ConfigLayoutMismatch? m) => m?.ToString() ?? "recognised";

        void Passes(string name, byte[] config)
        {
            var m = ControllerConfigLayout.FindLayoutMismatch(config);
            Check($"layout gate passes: {name}", m == null, Describe(m));
        }

        void Fails(string name, byte[] config, int offset, string field)
        {
            var m = ControllerConfigLayout.FindLayoutMismatch(config);
            Check($"layout gate fails: {name}", m != null && m.Offset == offset && m.Field == field,
                $"{Describe(m)} (want 0x{offset:X3} {field})");
        }

        Check("known target bits = identity table (0x3FFFF incl. Share 0x10000, Home 0x20000)",
            ControllerConfigLayout.KnownTargetBits == 0x3FFFF, $"0x{ControllerConfigLayout.KnownTargetBits:X}");

        Passes("evidence 2026-12-01-original.bin", original);
        Passes("as BackBinds writes it (slot 0 enabled, identity + extras L3+R3 / A)", patched);
        Passes("slot 0 with its extras cleared again",
            ControllerConfigLayout.ApplyPatches(patched, clear.Patches));
        Passes("slot 1 enabled and active (cur_slot 1)", slot1);
        Passes("cur_slot 3 (controller default profile)", WithU16(patched, ControllerConfigLayout.CurSlotOffset, 3));
        Passes("every extra holding every known code",
            Enumerable.Range(18, 4).Aggregate(patched, (c, k) => WithU32(c, ControllerConfigLayout.KeyOffset(0, k), 0x3FFFF)));

        // An erased slot (map flag and all 22 keys 0xFFFFFFFF) is part of the known layout.
        var erased = WithU32(patched, ControllerConfigLayout.MapKeyOffset(2), ControllerConfigLayout.Erased);
        for (int k = 0; k < ControllerConfigLayout.KeyCount; k++)
            erased = WithU32(erased, ControllerConfigLayout.KeyOffset(2, k), ControllerConfigLayout.Erased);
        Passes("slot 2 fully erased", erased);
        Passes("flag[2] erased", WithU32(patched, ControllerConfigLayout.FlagOffset(2), ControllerConfigLayout.Erased));

        // Altered copies.
        Check("layout gate fails: short read (0x637 bytes)",
            ControllerConfigLayout.FindLayoutMismatch(original[..^1]) is { Field: "length", Value: 0x637 });
        Check("layout gate fails: long read (0x639 bytes)",
            ControllerConfigLayout.FindLayoutMismatch(original.Concat(new byte[1]).ToArray()) is { Field: "length", Value: 0x639 });
        Check("layout gate fails: empty read", ControllerConfigLayout.FindLayoutMismatch(Array.Empty<byte>()) is { Field: "length" });
        Fails("cur_slot 4", WithU16(original, ControllerConfigLayout.CurSlotOffset, 4), ControllerConfigLayout.CurSlotOffset, "cur_slot");
        Fails("cur_slot 0xFFFF", WithU16(original, ControllerConfigLayout.CurSlotOffset, 0xFFFF), ControllerConfigLayout.CurSlotOffset, "cur_slot");
        Fails("flag[1] = 0x12345678", WithU32(original, ControllerConfigLayout.FlagOffset(1), 0x12345678), ControllerConfigLayout.FlagOffset(1), "flag[1]");
        Fails("map_key[1].flag = 0x12345678", WithU32(patched, ControllerConfigLayout.MapKeyOffset(1), 0x12345678),
            ControllerConfigLayout.MapKeyOffset(1), "map_key[1].flag");
        Fails("erased slot 2 with key[7] = 0", WithU32(erased, ControllerConfigLayout.KeyOffset(2, 7), 0),
            ControllerConfigLayout.KeyOffset(2, 7), "map_key[2].key[7]");
        Fails("key with an unknown bit (slot 0 key[18] = 0x00400000)", WithU32(patched, ControllerConfigLayout.KeyOffset(0, 18), 0x00400000),
            ControllerConfigLayout.KeyOffset(0, 18), "map_key[0].key[18]");
        Fails("erased key in an enabled slot (slot 0 key[3] = 0xFFFFFFFF)", WithU32(patched, ControllerConfigLayout.KeyOffset(0, 3), ControllerConfigLayout.Erased),
            ControllerConfigLayout.KeyOffset(0, 3), "map_key[0].key[3]");
        Fails("enabled flag[2] over an erased map_key[2]", WithU32(erased, ControllerConfigLayout.FlagOffset(2), ControllerConfigLayout.SlotEnabled),
            ControllerConfigLayout.FlagOffset(2), "flag[2] (map_key[2] erased)");
        var erasedSlot0 = WithU32(original, ControllerConfigLayout.MapKeyOffset(0), ControllerConfigLayout.Erased);
        for (int k = 0; k < ControllerConfigLayout.KeyCount; k++)
            erasedSlot0 = WithU32(erasedSlot0, ControllerConfigLayout.KeyOffset(0, k), ControllerConfigLayout.Erased);
        Passes("slot 0 erased with flag[0] off", erasedSlot0);
        Fails("enabled flag[0] over an erased map_key[0] (active slot 0)",
            WithU16(WithU32(erasedSlot0, ControllerConfigLayout.FlagOffset(0), ControllerConfigLayout.SlotEnabled), ControllerConfigLayout.CurSlotOffset, 0),
            ControllerConfigLayout.FlagOffset(0), "flag[0] (map_key[0] erased)");
        Fails("two mismatches report the first offset",
            WithU32(WithU32(patched, ControllerConfigLayout.KeyOffset(1, 5), 0x00400000), ControllerConfigLayout.MapKeyOffset(2), 1),
            ControllerConfigLayout.KeyOffset(1, 5), "map_key[1].key[5]");
    }

    private static int Main(string[] args)
    {
        string path;
        if (args.Length > 0) path = Path.GetFullPath(args[0]);
        else if (FindProjectRoot() is string root)
        {
            if (!Directory.Exists(Path.Combine(root, "evidence")))
            {
                Console.WriteLine("SKIPPED  evidence/ is not part of this checkout (the controller config dump stays with the author); pass a config.bin to run the check");
                return 0;
            }
            path = Path.GetFullPath(Path.Combine(root, EvidenceRelativePath));
        }
        else { Console.WriteLine("FAIL  project root (UltimateBackBinds.slnx) not found; pass the config path"); return 2; }
        if (!File.Exists(path)) { Console.WriteLine($"FAIL  config file not found: {path}"); return 2; }

        var original = File.ReadAllBytes(path);
        Console.WriteLine($"config: {path}");
        Check("config has 1592 bytes", original.Length == ControllerConfigLayout.ConfigSize, original.Length.ToString());
        if (original.Length != ControllerConfigLayout.ConfigSize) return 1;
        if (args.Length == 0)
            Check("evidence file intact (SHA-256)", Convert.ToHexString(SHA256.HashData(original)) == EvidenceSha256);
        Check("evidence state: default profile (cur_slot 3), flags off",
            ControllerConfigLayout.U16(original, 18) == 3 && ControllerConfigLayout.U32(original, 0) == 0 && ControllerConfigLayout.U32(original, 4) == 0);

        // Protocol packets vs the official app's request bytes.
        Check("protocol SelfCheck", ControllerConfigProtocol.SelfCheck());
        Check("commit / Reportstate packets",
            Convert.ToHexString(ControllerConfigProtocol.CommitRequest(), 0, 6) == "810406002301" &&
            Convert.ToHexString(ControllerConfigProtocol.ReportStateRequest(false), 0, 6) == "810407000000" &&
            Convert.ToHexString(ControllerConfigProtocol.ReportStateRequest(true), 0, 6) == "810407000100");

        // Desired state {R4: L3+R3, PL: A}.
        var desired = Desired((ExtraButton.R4, new[] { ControllerTarget.L3, ControllerTarget.R3 }), (ExtraButton.PL, new[] { ControllerTarget.A }));
        Check("desired [PR,PL,L4,R4] = 0, 0x2000, 0, 0x6", desired.SequenceEqual(new uint[] { 0, 0x2000, 0, 0x6 }),
            string.Join(",", desired.Select(d => $"0x{d:X}")));

        var expected = new (int Offset, string Hex)[]
        {
            (0x000, "11092020"),
            (0x012, "0000"),
            (0x0E0, "11092020"),
            (0x0E4, "00200000" + "00100000" + "10000000" + "20000000"),
            (0x130, "00200000"),
            (0x138, "06000000"),
        };
        foreach (bool owns in new[] { false, true })
        {
            var p = ControllerConfigLayout.PlanApply(original, desired, owns);
            var sorted = p.Patches.OrderBy(x => x.Offset).Select(x => (x.Offset, Convert.ToHexString(x.Data))).ToArray();
            Check($"6-patch plan enabling slot 0 (backup exists: {owns})", sorted.SequenceEqual(expected) && p.Slot == 0 && p.EnablesSlot, Show(p.Patches));
        }
        var plan = ControllerConfigLayout.PlanApply(original, desired, ownsExtras: false);
        Check("cur_slot is written last", plan.Patches[^1].Offset == ControllerConfigLayout.CurSlotOffset);
        Check("plan patches pass IsApplyWritable (general and plan-specific)",
            plan.Patches.All(ControllerConfigLayout.IsApplyWritable) && plan.Patches.All(p => ControllerConfigLayout.IsApplyWritable(p, plan)));
        Check("plan never touches crc_value (bytes 12..13)", plan.Patches.All(p => p.End <= 12 || p.Offset >= 14));

        // Idempotence.
        var patched = ControllerConfigLayout.ApplyPatches(original, plan.Patches);
        Check("idempotent: re-plan on patched config => no patches",
            ControllerConfigLayout.PlanApply(patched, desired, ownsExtras: true).Patches.Count == 0);

        // All-zero desired state.
        var zero = new uint[4];
        Check("all-zero on default profile => none (no backup)", ControllerConfigLayout.PlanApply(original, zero, ownsExtras: false).Patches.Count == 0);
        Check("all-zero on default profile => none (backup exists)", ControllerConfigLayout.PlanApply(original, zero, ownsExtras: true).Patches.Count == 0);
        Check("all-zero on active custom slot => none before the first write (no backup)",
            ControllerConfigLayout.PlanApply(patched, zero, ownsExtras: false).Patches.Count == 0);
        var clear = ControllerConfigLayout.PlanApply(patched, zero, ownsExtras: true);
        Check("all-zero on owned custom slot clears only its extras (backup exists)",
            Show(clear.Patches) == "@0x130 00000000, @0x138 00000000" && !clear.EnablesSlot && clear.Slot == 0, Show(clear.Patches));

        // Slot 1 enabled and active: only key[18..21] of slot 1.
        var slot1 = WithU16(WithU32(original, ControllerConfigLayout.FlagOffset(1), ControllerConfigLayout.SlotEnabled), ControllerConfigLayout.CurSlotOffset, 1);
        var plan1 = ControllerConfigLayout.PlanApply(slot1, desired, ownsExtras: false);
        int extras1 = ControllerConfigLayout.KeyOffset(1, 18), extras1End = ControllerConfigLayout.KeyOffset(1, 22);
        Check("slot 1 enabled: writes only key[18..21] of slot 1",
            plan1.Slot == 1 && !plan1.EnablesSlot && plan1.Patches.Count > 0 &&
            plan1.Patches.All(p => p.Offset >= extras1 && p.End <= extras1End) &&
            Show(plan1.Patches) == $"@0x{extras1 + 4:X3} 00200000, @0x{extras1 + 12:X3} 06000000",
            Show(plan1.Patches));
        Check("slot 1 plan passes plan-specific IsApplyWritable", plan1.Patches.All(p => ControllerConfigLayout.IsApplyWritable(p, plan1)));

        // Restore round trip.
        var restore = ControllerConfigLayout.RestorePatches(patched, original);
        Check("restore ranges reproduce the original byte for byte",
            ControllerConfigLayout.ApplyPatches(patched, restore).SequenceEqual(original), Show(restore));
        Check("restore chunks are 1..45 bytes", restore.All(p => p.Data.Length is > 0 and <= ControllerConfigLayout.MaxChunk));
        Check("restore of an identical config => no ranges", ControllerConfigLayout.RestorePatches(original, original).Count == 0);
        var scrambled = (byte[])original.Clone();
        for (int i = 0; i < scrambled.Length; i++) scrambled[i] ^= 0x5A;
        var full = ControllerConfigLayout.RestorePatches(scrambled, original);
        Check("restore of a fully different config: 45-byte chunks, exact round trip",
            full.All(p => p.Data.Length <= 45) && ControllerConfigLayout.ApplyPatches(scrambled, full).SequenceEqual(original), $"{full.Count} chunks");

        // IsApplyWritable rejects anything outside the plan's fields.
        var crc = new ConfigPatch(ControllerConfigLayout.CrcOffset, new byte[] { 0, 0 });
        Check("IsApplyWritable rejects crc_value", !ControllerConfigLayout.IsApplyWritable(crc) && !ControllerConfigLayout.IsApplyWritable(crc, plan));
        Check("IsApplyWritable rejects gamepad_mode / macro area",
            !ControllerConfigLayout.IsApplyWritable(new ConfigPatch(16, new byte[] { 3, 0 })) &&
            !ControllerConfigLayout.IsApplyWritable(new ConfigPatch(500, new byte[4])));
        Check("enabling plan rejects flag[1] and map_key[1]",
            !ControllerConfigLayout.IsApplyWritable(new ConfigPatch(ControllerConfigLayout.FlagOffset(1), new byte[4]), plan) &&
            !ControllerConfigLayout.IsApplyWritable(new ConfigPatch(ControllerConfigLayout.KeyOffset(1, 19), new byte[4]), plan));
        Check("slot-1 plan rejects its identity table, its map flag and slot 0's extras",
            !ControllerConfigLayout.IsApplyWritable(new ConfigPatch(ControllerConfigLayout.KeyOffset(1, 0), new byte[4]), plan1) &&
            !ControllerConfigLayout.IsApplyWritable(new ConfigPatch(ControllerConfigLayout.MapKeyOffset(1), new byte[4]), plan1) &&
            !ControllerConfigLayout.IsApplyWritable(new ConfigPatch(ControllerConfigLayout.KeyOffset(0, 19), new byte[4]), plan1) &&
            !ControllerConfigLayout.IsApplyWritable(new ConfigPatch(ControllerConfigLayout.CurSlotOffset, new byte[2]), plan1));
        Check("IsApplyWritable rejects oversize / empty / out-of-range patches",
            !ControllerConfigLayout.IsApplyWritable(new ConfigPatch(0xE4, new byte[46])) &&
            !ControllerConfigLayout.IsApplyWritable(new ConfigPatch(0xE4, Array.Empty<byte>())) &&
            !ControllerConfigLayout.IsApplyWritable(new ConfigPatch(ControllerConfigLayout.ConfigSize - 2, new byte[4])));

        RecognisedLayout(original, patched, clear, slot1);

        // Target names.
        Check("target names: unknown dropped, canonical order",
            ControllerTargets.Normalize(new[] { "R3", "L3", "Bogus", "l3", "1", "A, B" }).SequenceEqual(new[] { "L3", "R3" }));

        Console.WriteLine(_failures == 0 ? "ALL PASS" : $"{_failures} FAILURE(S)");
        return _failures == 0 ? 0 : 1;
    }
}
