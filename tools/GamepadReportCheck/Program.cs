using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UltimateBackBinds.Core;
using UltimateBackBinds.Device;

// GamepadReportCheck — offline assertions for the game-pad report decoder (DirectInput / Bluetooth
// path) and the vendor-path LT/RT derivation (spec §3 Device layer). Pure computation on the linked
// decoder files; it never opens a HID device. Test vectors come from the read-only hardware probe of
// 2026-12-02: the captured reports in evidence/hid-probe/ are parsed and decoded, and the per-button
// table of 2026-12-02-dinput-standard-buttons.txt is encoded below.
//
// Usage: GamepadReportCheck [project root]  (the folder that holds UltimateBackBinds.slnx; found
// automatically when omitted). Exit code 0 only if every assertion passes.
static class Program
{
    private const string DongleEvidence = "evidence/hid-probe/2026-12-02-dinput-dongle.txt";
    private const string BluetoothEvidence = "evidence/hid-probe/2026-12-02-bluetooth.txt";

    private const int ReportLength = 34;
    private const int CapturedBytes = 14; // the evidence keeps bytes 0..13; 14 = battery, 15+ = motion

    private static int _failures;
    private static int _checks;

    private static void Check(string name, bool ok, string detail = "")
    {
        _checks++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  -- " + detail : "")}");
        if (!ok) _failures++;
    }

    private static uint Bit(string name) => ControllerButtonMask.Buttons.First(b => b.Name == name).Bit;

    private static string Hex(uint mask) => $"0x{mask:X8} ({(mask == 0 ? "none" : ControllerButtonMask.Format(mask))})";

    /// <summary>Idle report bytes 0..13 via the dongle (evidence 2026-12-02-dinput-dongle.txt).</summary>
    private static byte[] Idle() => new byte[] { 0x01, 0x0F, 0x7F, 0x7F, 0x7F, 0x7F, 0, 0, 0, 0, 0, 0, 0, 0 };

    /// <summary>A full 34-byte report: the captured bytes, then battery and changing motion bytes.</summary>
    private static byte[] Full(byte[] captured, int seed = 1, byte battery = 0x4E)
    {
        var report = new byte[ReportLength];
        captured.CopyTo(report, 0);
        if (captured.Length <= 14) report[14] = battery;
        var random = new Random(seed);
        for (int i = Math.Max(15, captured.Length); i < ReportLength; i++) report[i] = (byte)random.Next(256);
        return report;
    }

    private static byte[] With(int offset, byte value, byte[]? baseReport = null)
    {
        var bytes = baseReport ?? Idle();
        bytes = (byte[])bytes.Clone();
        bytes[offset] = value;
        return bytes;
    }

    private static uint? Decode(byte[] report) => GamepadReport.TryDecode(report, out uint mask) ? mask : null;

    private static void ExpectMask(string name, byte[] report, uint expected)
    {
        var mask = Decode(report);
        Check(name, mask == expected, mask is uint m ? $"got {Hex(m)}, want {Hex(expected)}" : "report rejected");
    }

    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var root = args.Length > 0 ? args[0] : FindProjectRoot();

        CapturedReports(root);
        StandardButtons();
        Hat();
        Combinations();
        IgnoredBytes();
        Rejected();
        TriggerHysteresis();

        Console.WriteLine();
        if (_failures == 0)
        {
            Console.WriteLine($"ALL PASS ({_checks} checks)");
            return 0;
        }
        Console.WriteLine($"{_failures} of {_checks} checks FAILED");
        return 1;
    }

    // ------------------------------------------------------------------ captured reports

    private static readonly Regex TimestampLine = new(@"^\d\d:\d\d:\d\d\.\d{3} ", RegexOptions.CultureInvariant);

    /// <summary>
    /// Decodes every captured report of the DirectInput (dongle) and Bluetooth probes and compares it
    /// with the button the user pressed (the label after the bytes). Lines that only show the bytes
    /// that changed (written in the columns of the idle line) are overlaid on the idle line.
    /// </summary>
    private static void CapturedReports(string? root)
    {
        Check("project root found (UltimateBackBinds.slnx)", root != null, root ?? "pass it as the first argument");
        if (root == null) return;
        // evidence/ stays on the author's machine (not in the public repository): skip the captured
        // reports only when the whole folder is absent; with it present, a missing capture fails.
        if (!Directory.Exists(Path.Combine(root, "evidence")))
        {
            Console.WriteLine("SKIPPED  captured reports: evidence/ is not part of this checkout");
            return;
        }
        foreach (var (file, battery) in new[] { (DongleEvidence, (byte)0x4E), (BluetoothEvidence, (byte)0x43) })
        {
            var path = Path.Combine(root, file);
            bool exists = File.Exists(path);
            Check($"{file}: present", exists);
            if (!exists) continue;

            var vectors = ParseCapture(File.ReadAllLines(path), out var problems);
            Check($"{file}: captured lines parsed", problems.Count == 0 && vectors.Count > 0,
                problems.Count > 0 ? string.Join("; ", problems) : $"{vectors.Count} reports");
            var labels = vectors.Select(v => v.Label).Distinct().ToList();
            foreach (var expected in new[] { "idle", "A", "L4", "R4", "PL", "PR" })
                Check($"{file}: has a report for {expected}", labels.Contains(expected));

            int seed = 10;
            foreach (var (label, bytes) in vectors)
            {
                uint want = label == "idle" ? 0 : Bit(label);
                ExpectMask($"{file}: {label} ({Convert.ToHexString(bytes)})", Full(bytes, seed++, battery), want);
            }
        }
    }

    private static List<(string Label, byte[] Bytes)> ParseCapture(string[] lines, out List<string> problems)
    {
        problems = new List<string>();
        var vectors = new List<(string, byte[])>();
        string? template = null; // the first (idle) line, whose columns the partial lines refer to
        int hexEnd = 0;
        foreach (var line in lines)
        {
            if (!TimestampLine.IsMatch(line)) continue;
            const int hexStart = 13;
            string hexText;
            string rest;
            if (line[hexStart] != ' ')
            {
                // Complete line: bytes, two or more spaces, label.
                var m = Regex.Match(line[hexStart..], @"^(?<hex>[0-9A-Fa-f]+(?: [0-9A-Fa-f]+)*)\s{2,}(?<rest>.*)$");
                if (!m.Success) { problems.Add("unreadable: " + line); continue; }
                hexText = m.Groups["hex"].Value;
                rest = m.Groups["rest"].Value;
                if (template == null)
                {
                    template = line;
                    hexEnd = hexStart + hexText.Length;
                }
            }
            else
            {
                // Partial line: only the changed bytes, in the idle line's columns.
                if (template == null) { problems.Add("partial line before the idle line: " + line); continue; }
                var chars = template[..hexEnd].ToCharArray();
                for (int col = hexStart; col < hexEnd && col < line.Length; col++)
                    if (line[col] != ' ') chars[col] = line[col];
                hexText = new string(chars, hexStart, hexEnd - hexStart);
                rest = line.Length > hexEnd ? line[hexEnd..] : "";
            }
            var hex = hexText.Replace(" ", "");
            var label = rest.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (hex.Length != CapturedBytes * 2) { problems.Add($"{hex.Length / 2} bytes: " + line); continue; }
            if (label != "idle" && !ControllerButtonMask.Buttons.Any(b => b.Name == label)) { problems.Add($"unknown label '{label}'"); continue; }
            vectors.Add((label, Convert.FromHexString(hex)));
        }
        return vectors;
    }

    // ------------------------------------------------------------------ per button

    /// <summary>Every probed button (2026-12-02-dinput-standard-buttons.txt and the earlier runs):
    /// report byte, report bit, and the name of the "read keys" bit it must produce.</summary>
    private static readonly (int Offset, byte ReportBit, string Name)[] ProbedButtons =
    {
        (8, 0x01, "A"), (8, 0x02, "B"), (8, 0x04, "PR"), (8, 0x08, "X"),
        (8, 0x10, "Y"), (8, 0x20, "PL"), (8, 0x40, "LB"), (8, 0x80, "RB"),
        (9, 0x01, "LT"), (9, 0x02, "RT"), (9, 0x04, "View"), (9, 0x08, "Menu"),
        (9, 0x10, "Home"), (9, 0x20, "L3"), (9, 0x40, "R3"),
        (10, 0x01, "L4"), (10, 0x02, "R4"),
    };

    private static void StandardButtons()
    {
        // The spec's mask values, independent of the name table.
        var specMask = new Dictionary<string, uint>
        {
            ["A"] = 0x2000, ["B"] = 0x1000, ["PR"] = 0x02000000, ["X"] = 0x10, ["Y"] = 0x20, ["PL"] = 0x04000000,
            ["LB"] = 0x400, ["RB"] = 0x800, ["LT"] = 0x4000, ["RT"] = 0x8000, ["View"] = 0x8, ["Menu"] = 0x1,
            ["Home"] = 0x20000, ["L3"] = 0x2, ["R3"] = 0x4, ["L4"] = 0x00200000, ["R4"] = 0x40000000,
        };
        foreach (var (offset, reportBit, name) in ProbedButtons)
        {
            Check($"mask bit of {name} matches the spec table", Bit(name) == specMask[name], $"0x{Bit(name):X}");
            ExpectMask($"button {name}: data[{offset}] & 0x{reportBit:X2}", Full(With(offset, reportBit)), specMask[name]);
            // Bluetooth: same layout, bytes 12..13 read 12 60.
            var bluetooth = With(offset, reportBit, With(13, 0x60, With(12, 0x12)));
            ExpectMask($"button {name} over Bluetooth", Full(bluetooth, seed: 2, battery: 0x43), specMask[name]);
        }
        ExpectMask("idle (dongle)", Full(Idle()), 0);
        ExpectMask("idle (Bluetooth, bytes 12..13 = 12 60)", Full(With(13, 0x60, With(12, 0x12)), battery: 0x43), 0);
        // Unassigned bits of the button bytes produce nothing.
        ExpectMask("data[9] & 0x80 (unassigned)", Full(With(9, 0x80)), 0);
        ExpectMask("data[10] & 0xFC (unassigned)", Full(With(10, 0xFC)), 0);
    }

    // ------------------------------------------------------------------ hat

    private static void Hat()
    {
        uint up = Bit("Up"), down = Bit("Down"), left = Bit("Left"), right = Bit("Right");
        Check("d-pad bits match the spec (↑ 0x200, ↓ 0x100, ← 0x80, → 0x40)",
            up == 0x200 && down == 0x100 && left == 0x80 && right == 0x40);
        var directions = new (byte Value, string Name, uint Mask)[]
        {
            (0, "up", up), (1, "up-right", up | right), (2, "right", right), (3, "down-right", down | right),
            (4, "down", down), (5, "down-left", down | left), (6, "left", left), (7, "up-left", up | left),
        };
        foreach (var (value, name, mask) in directions)
            ExpectMask($"hat {value} = {name}", Full(With(1, value)), mask);
        foreach (byte centred in new byte[] { 0x0F, 0x08, 0x0E, 0x10, 0xFF })
            ExpectMask($"hat 0x{centred:X2} = centred", Full(With(1, centred)), 0);
        // Hat and buttons together.
        ExpectMask("hat down-left + A", Full(With(8, 0x01, With(1, 5))), down | left | Bit("A"));
    }

    // ------------------------------------------------------------------ combinations

    private static void Combinations()
    {
        var all = Idle();
        all[8] = 0xFF;
        all[9] = 0x7F;
        all[10] = 0x03;
        uint expected = ProbedButtons.Aggregate(0u, (m, b) => m | Bit(b.Name));
        ExpectMask("every probed button at once", Full(all), expected);
        ExpectMask("L4 + PL (simultaneous extras)", Full(With(8, 0x20, With(10, 0x01))), Bit("L4") | Bit("PL"));
        ExpectMask("View + Menu (profile-switch combination)", Full(With(9, 0x0C)), Bit("View") | Bit("Menu"));
        ExpectMask("L4 + R4 + PL + PR", Full(With(8, 0x24, With(10, 0x03))), Bit("L4") | Bit("R4") | Bit("PL") | Bit("PR"));
    }

    // ------------------------------------------------------------------ ignored bytes

    private static void IgnoredBytes()
    {
        var a = With(8, 0x01);
        uint want = Bit("A");
        var failedSeeds = Enumerable.Range(0, 50).Where(seed => Decode(Full(a, seed, (byte)(seed * 5))) != want).ToList();
        Check("motion and battery bytes (14..33) are ignored", failedSeeds.Count == 0,
            failedSeeds.Count == 0 ? "50 random tails" : "seeds " + string.Join(", ", failedSeeds));

        var tail = Full(a);
        for (int i = 14; i < ReportLength; i++) tail[i] = 0xFF;
        ExpectMask("bytes 14..33 all 0xFF are ignored", tail, want);

        // Sticks (2..5) and analog triggers (6..7) carry no button: only data[9] 0x01/0x02 are LT/RT.
        var sticks = (byte[])a.Clone();
        sticks[2] = 0x00; sticks[3] = 0xFF; sticks[4] = 0x00; sticks[5] = 0xFF;
        ExpectMask("stick bytes 2..5 are ignored", Full(sticks), want);
        var analog = (byte[])a.Clone();
        analog[6] = 0xFF; analog[7] = 0xFF;
        ExpectMask("analog trigger bytes 6..7 alone set no LT/RT", Full(analog), want);
        ExpectMask("bytes 11..13 are ignored", Full(With(13, 0xFF, With(12, 0xFF, With(11, 0xFF, a)))), want);

        // The shortest accepted report (15 bytes) decodes the same as the full one.
        ExpectMask("15-byte report accepted", Full(a)[..GamepadReport.MinLength], want);
    }

    // ------------------------------------------------------------------ rejected reports

    private static void Rejected()
    {
        var a = Full(With(8, 0x01));
        foreach (byte id in new byte[] { 0x00, 0x02, 0x03, 0x81, 0xFF })
        {
            var other = (byte[])a.Clone();
            other[0] = id;
            Check($"report id 0x{id:X2} ignored", Decode(other) == null);
        }
        Check("14-byte report ignored", Decode(a[..14]) == null);
        Check("1-byte report ignored", Decode(a[..1]) == null);
        Check("empty report ignored", Decode(Array.Empty<byte>()) == null);
        Check("rejected report yields mask 0",
            !GamepadReport.TryDecode(a[..14], out uint rejectedMask) && rejectedMask == 0);
    }

    // ------------------------------------------------------------------ vendor-path LT/RT

    private static void TriggerHysteresis()
    {
        uint lt = Bit("LT"), rt = Bit("RT");
        Check("LT/RT bits match the spec (0x4000 / 0x8000)",
            lt == 0x4000 && rt == 0x8000 &&
            AnalogTriggerButtons.LeftTriggerBit == lt && AnalogTriggerButtons.RightTriggerBit == rt);
        Check("trigger bytes are RT = 26, LT = 27",
            AnalogTriggerButtons.RightTriggerOffset == 26 && AnalogTriggerButtons.LeftTriggerOffset == 27);
        Check("thresholds are press ≥ 0x80, release < 0x60",
            AnalogTriggerButtons.PressThreshold == 0x80 && AnalogTriggerButtons.ReleaseThreshold == 0x60);

        // Left trigger travel: (value, expected pressed).
        var travel = new (byte Value, bool Pressed)[]
        {
            (0x00, false), (0x5F, false), (0x60, false), (0x7F, false), // rising below 0x80: released
            (0x80, true), (0xFF, true),                                  // pressed at 0x80
            (0x7F, true), (0x60, true),                                  // falling down to 0x60: still pressed
            (0x5F, false),                                               // released below 0x60
            (0x70, false), (0x7F, false),                                // rising again below 0x80: released
            (0x80, true), (0x00, false),
        };
        var leftOnly = new AnalogTriggerButtons();
        var rightOnly = new AnalogTriggerButtons();
        int step = 0;
        bool leftOk = true, rightOk = true;
        string leftDetail = "", rightDetail = "";
        foreach (var (value, pressed) in travel)
        {
            step++;
            uint l = leftOnly.Apply(0, rightTrigger: 0, leftTrigger: value);
            if (l != (pressed ? lt : 0) && leftOk) { leftOk = false; leftDetail = $"step {step} value 0x{value:X2}: {Hex(l)}"; }
            uint r = rightOnly.Apply(0, rightTrigger: value, leftTrigger: 0);
            if (r != (pressed ? rt : 0) && rightOk) { rightOk = false; rightDetail = $"step {step} value 0x{value:X2}: {Hex(r)}"; }
        }
        Check("LT hysteresis over a full travel sequence", leftOk, leftDetail);
        Check("RT hysteresis over a full travel sequence", rightOk, rightDetail);

        var both = new AnalogTriggerButtons();
        Check("triggers are independent (RT pressed, LT resting at 0x70)", both.Apply(0, 0xFF, 0x70) == rt);
        Check("both pressed", both.Apply(0, 0xFF, 0x90) == (lt | rt));
        Check("LT falls to 0x65 (held), RT released at 0x10", both.Apply(0, 0x10, 0x65) == lt);

        var keep = new AnalogTriggerButtons();
        uint extras = Bit("L4") | Bit("A");
        Check("other bits of the reply are kept", keep.Apply(extras, 0x00, 0xFF) == (extras | lt));
        Check("an LT bit already in the reply is kept", new AnalogTriggerButtons().Apply(lt, 0, 0) == lt);

        // Full readKeys replies (cable probe 2026-12-02-cable-after-dinput.txt: LT/RT analog only at
        // bytes 26/27 with mask bits 0): 02 04 04 00 03 00 …, mask u32 LE at 18.
        var reply = new byte[64];
        new byte[] { 0x02, 0x04, 0x04, 0x00, 0x03, 0x00 }.CopyTo(reply, 0);
        reply[26] = 0xFF; // RT fully pressed
        reply[27] = 0x00;
        var session = new AnalogTriggerButtons();
        Check("reply: RT at byte 26 = 0xFF gives RT", session.Apply(BitConverter.ToUInt32(reply, 18), reply) == rt);
        reply[26] = 0x00; reply[27] = 0xFF;
        Check("reply: LT at byte 27 = 0xFF gives LT", session.Apply(BitConverter.ToUInt32(reply, 18), reply) == lt);
        BitConverter.GetBytes(Bit("R4")).CopyTo(reply, 18);
        reply[26] = 0xFF;
        Check("reply: R4 + both triggers", session.Apply(BitConverter.ToUInt32(reply, 18), reply) == (Bit("R4") | lt | rt));

        var reset = new AnalogTriggerButtons();
        reset.Apply(0, 0xFF, 0xFF);
        reset.Reset();
        Check("after Reset a trigger resting at 0x70 counts as released", reset.Apply(0, 0x70, 0x70) == 0);
    }

    // ------------------------------------------------------------------ helpers

    private static string? FindProjectRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "UltimateBackBinds.slnx"))) return dir.FullName;
        return null;
    }
}
