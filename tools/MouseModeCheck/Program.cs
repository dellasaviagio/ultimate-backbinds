using System;
using System.IO;
using System.Threading;
using System.Text.Json;
using System.Text.RegularExpressions;
using UltimateBackBinds.Core;
using UltimateBackBinds.Device;

// MouseModeCheck — offline assertions for mouse mode (spec §3 Device layer "Sticks", §3 "Mouse mode",
// configuration schema MouseMode, §4 Mouse mode validation). Pure computation on the linked files;
// stick vectors are taken from evidence/hid-probe/2026-12-07-sticks-{xinput,bluetooth}.txt. It never
// touches Windows input, the configuration, the log or a HID device.
// Usage: MouseModeCheck [path to src/UltimateBackBinds]  (found automatically when omitted; only used
// for the Config.cs wiring checks).
// Exit code 0 only if every assertion passes.
static class Program
{
    private static int _failures;
    private static int _checks;

    private const double Tolerance = 1e-9;

    private static void Check(string name, bool ok, string detail = "")
    {
        _checks++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  -- " + detail : "")}");
        if (!ok) _failures++;
    }

    private static bool Near(double a, double b, double tolerance = Tolerance) => Math.Abs(a - b) <= tolerance;

    private static string Show((double X, double Y) v) => $"({v.X:0.####}, {v.Y:0.####})";

    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Normalization();
        VendorDecode();
        GamepadDecode();
        DeadZoneAndCurve();
        SpeedLevels();
        PointerAccumulation();
        WheelAccumulation();
        Processor();
        Settings();
        LenientJson();
        Freshness();
        ControllerClicks();
        MiddleClicks();
        ControllerLoop();
        ConfigWiring(args.Length > 0 ? args[0] : null);

        Console.WriteLine();
        if (_failures == 0)
        {
            Console.WriteLine($"ALL PASS ({_checks} checks)");
            return 0;
        }
        Console.WriteLine($"{_failures} of {_checks} checks FAILED");
        return 1;
    }

    // ------------------------------------------------------------------ stick bytes

    private static void Normalization()
    {
        Check("normalize: 0 → −1", Near(StickPosition.Normalize(0x00), -1));
        Check("normalize: 255 → +1", Near(StickPosition.Normalize(0xFF), 1));
        Check("normalize: 0x7F just below 0, 0x80 just above 0",
            Near(StickPosition.Normalize(0x7F), -0.5 / 127.5) && Near(StickPosition.Normalize(0x80), 0.5 / 127.5));
        bool inRange = true;
        for (int v = 0; v <= 255; v++)
        {
            double n = StickPosition.Normalize((byte)v);
            if (n < -1 || n > 1) inRange = false;
        }
        Check("normalize: every byte within [−1, 1]", inRange);
        Check("centre constant is 80 7F 80 7F", StickPosition.Centre == new StickPosition(0x80, 0x7F, 0x80, 0x7F));
        var sample = new StickPosition(0x12, 0x34, 0x56, 0xF8);
        Check("packed snapshot round-trips", StickPosition.FromPacked(sample.Packed) == sample, $"0x{sample.Packed:X8}");
        Check("centre is inside the dead zone on both sticks",
            MouseMotion.Response(StickPosition.Centre.Left.X, StickPosition.Centre.Left.Y) == (0, 0) &&
            MouseMotion.Response(StickPosition.Centre.Right.X, StickPosition.Centre.Right.Y) == (0, 0));
    }

    /// <summary>A 64-byte "read keys" reply with the stick bytes at 22..25.</summary>
    private static byte[] VendorReply(byte lx, byte ly, byte rx, byte ry)
    {
        var reply = new byte[64];
        reply[0] = 0x02; reply[1] = 0x04; reply[2] = 0x04; reply[3] = 0x00; reply[4] = 0x03; reply[5] = 0x00;
        reply[22] = lx; reply[23] = ly; reply[24] = rx; reply[25] = ry;
        return reply;
    }

    private static StickPosition Vendor(byte lx, byte ly, byte rx, byte ry)
    {
        StickPosition.TryFromVendorReply(VendorReply(lx, ly, rx, ry), out var p);
        return p;
    }

    private static void VendorDecode()
    {
        // evidence/hid-probe/2026-12-07-sticks-xinput.txt (vendor[22..25])
        bool ok = StickPosition.TryFromVendorReply(VendorReply(0x80, 0x7F, 0x80, 0x7F), out var centre);
        Check("vendor: centre 80 7F 80 7F decodes", ok && centre == new StickPosition(0x80, 0x7F, 0x80, 0x7F));
        Check("vendor: centre → no motion", MouseMotion.Response(centre.Left.X, centre.Left.Y) == (0, 0));

        var right = Vendor(0xFF, 0x97, 0x80, 0x7F); // left stick full right
        Check("vendor: left full right FF 97 → X = +1, Y slightly down", Near(right.Left.X, 1) && right.Left.Y > 0 && right.Left.Y < 0.2, Show(right.Left));
        var down = Vendor(0x73, 0xFF, 0x80, 0x7F); // left stick at the bottom of the circle
        Check("vendor: left full down 73 FF → Y = +1 (down positive)", Near(down.Left.Y, 1), Show(down.Left));
        var left = Vendor(0x00, 0x7F, 0x80, 0x7F);
        Check("vendor: left full left 00 7F → X = −1", Near(left.Left.X, -1), Show(left.Left));
        var up = Vendor(0x52, 0x00, 0x80, 0x7F);
        Check("vendor: left full up 52 00 → Y = −1 (up negative)", Near(up.Left.Y, -1), Show(up.Left));
        var rRight = Vendor(0x80, 0x7F, 0xEE, 0x84);
        Check("vendor: right stick right 80 7F EE 84 → right X > 0.85, left centred",
            rRight.Right.X > 0.85 && Math.Abs(rRight.Right.Y) < 0.1 && MouseMotion.Response(rRight.Left.X, rRight.Left.Y) == (0, 0), Show(rRight.Right));
        var rDown = Vendor(0x80, 0x7F, 0x81, 0xFF);
        Check("vendor: right stick down 80 7F 81 FF → right Y = +1", Near(rDown.Right.Y, 1), Show(rDown.Right));
        var full = Vendor(0xFF, 0x00, 0x00, 0xFF);
        Check("vendor: byte order LX LY RX RY", full.LeftX == 0xFF && full.LeftY == 0x00 && full.RightX == 0x00 && full.RightY == 0xFF);
        Check("vendor: reply shorter than 26 bytes is refused",
            !StickPosition.TryFromVendorReply(new byte[25], out var shortReply) && shortReply == StickPosition.Centre);
    }

    /// <summary>A 34-byte game-pad input report (report id 0x01, hat idle) with the sticks at 2..5.</summary>
    private static byte[] GamepadReportBytes(byte lx, byte ly, byte rx, byte ry, int length = 34, byte reportId = 0x01)
    {
        var report = new byte[length];
        report[0] = reportId;
        if (length > 1) report[1] = 0x0F;
        if (length > 5) { report[2] = lx; report[3] = ly; report[4] = rx; report[5] = ry; }
        return report;
    }

    private static StickPosition Gamepad(byte lx, byte ly, byte rx, byte ry)
    {
        StickPosition.TryFromGamepadReport(GamepadReportBytes(lx, ly, rx, ry), out var p);
        return p;
    }

    private static void GamepadDecode()
    {
        // evidence/hid-probe/2026-12-07-sticks-bluetooth.txt (gamepad[1..7]: hat, LX, LY, RX, RY, …)
        bool ok = StickPosition.TryFromGamepadReport(GamepadReportBytes(0x7F, 0x7F, 0x7F, 0x7F), out var centre);
        Check("game-pad: centre 7F 7F 7F 7F decodes", ok && centre == new StickPosition(0x7F, 0x7F, 0x7F, 0x7F));
        Check("game-pad: centre → no motion",
            MouseMotion.Response(centre.Left.X, centre.Left.Y) == (0, 0) && MouseMotion.Response(centre.Right.X, centre.Right.Y) == (0, 0));

        var right = Gamepad(0xFF, 0x79, 0x7F, 0x7F);
        Check("game-pad: left full right FF 79 → X = +1", Near(right.Left.X, 1) && Math.Abs(right.Left.Y) < 0.1, Show(right.Left));
        var down = Gamepad(0x64, 0xFF, 0x7F, 0x7F);
        Check("game-pad: left full down 64 FF → Y = +1 (down positive)", Near(down.Left.Y, 1), Show(down.Left));
        var left = Gamepad(0x00, 0x9E, 0x7F, 0x7F);
        Check("game-pad: left full left 00 9E → X = −1", Near(left.Left.X, -1), Show(left.Left));
        var up = Gamepad(0x58, 0x00, 0x7F, 0x7F);
        Check("game-pad: left full up 58 00 → Y = −1 (up negative)", Near(up.Left.Y, -1), Show(up.Left));
        var rRight = Gamepad(0x7F, 0x7F, 0xEA, 0x84);
        Check("game-pad: right stick right EA 84 → right X > 0.8", rRight.Right.X > 0.8 && Math.Abs(rRight.Right.Y) < 0.1, Show(rRight.Right));
        var rDown = Gamepad(0x7F, 0x7F, 0x95, 0xFC);
        Check("game-pad: right stick down 95 FC → right Y > 0.95 (down positive)", rDown.Right.Y > 0.95, Show(rDown.Right));
        Check("game-pad: other report id is refused", !StickPosition.TryFromGamepadReport(GamepadReportBytes(0xFF, 0xFF, 0xFF, 0xFF, reportId: 0x02), out _));
        Check("game-pad: report shorter than the decoder minimum (15) is refused",
            !StickPosition.TryFromGamepadReport(GamepadReportBytes(0xFF, 0xFF, 0xFF, 0xFF, length: GamepadReport.MinLength - 1), out _));
        Check("game-pad: a report the button decoder accepts also gives sticks",
            GamepadReport.TryDecode(GamepadReportBytes(0x10, 0x20, 0x30, 0x40, length: GamepadReport.MinLength), out _) &&
            StickPosition.TryFromGamepadReport(GamepadReportBytes(0x10, 0x20, 0x30, 0x40, length: GamepadReport.MinLength), out var minimal) &&
            minimal == new StickPosition(0x10, 0x20, 0x30, 0x40));
    }

    // ------------------------------------------------------------------ dead zone, curve, speeds

    private static void DeadZoneAndCurve()
    {
        Check("dead zone: magnitude 0.15 → 0", MouseMotion.Response(0.15, 0) == (0, 0));
        Check("dead zone: inside on a diagonal (0.1, 0.1) → 0", MouseMotion.Response(0.1, 0.1) == (0, 0));
        var justOutside = MouseMotion.Response(0.16, 0);
        double expected = Math.Pow(0.01 / 0.85, 2);
        Check("dead zone: just outside (0.16) → small positive output", Near(justOutside.X, expected) && justOutside.X > 0 && justOutside.X < 0.001 && justOutside.Y == 0,
            Show(justOutside));
        var half = MouseMotion.Response(0.575, 0); // m' = 0.5
        Check("curve: quadratic, m' = 0.5 → 0.25", Near(half.X, 0.25), Show(half));
        Check("curve: full tilt → 1", Near(MouseMotion.Response(1, 0).X, 1) && Near(MouseMotion.Response(0, -1).Y, -1));
        var corner = MouseMotion.Response(1, 1); // magnitude clamped to 1
        Check("curve: radial, a corner (1, 1) keeps the direction with length 1",
            Near(corner.X, Math.Sqrt(0.5)) && Near(corner.Y, Math.Sqrt(0.5)), Show(corner));
        var diagonal = MouseMotion.Response(-0.4, 0.3); // magnitude 0.5
        double m = (0.5 - 0.15) / 0.85, g = m * m / 0.5;
        Check("curve: direction × m'² with signs kept", Near(diagonal.X, -0.4 * g) && Near(diagonal.Y, 0.3 * g), Show(diagonal));
        bool monotonic = true;
        double previous = 0;
        for (int i = 0; i <= 100; i++)
        {
            double x = MouseMotion.Response(i / 100.0, 0).X;
            if (x < previous) monotonic = false;
            previous = x;
        }
        Check("curve: output grows with the tilt", monotonic);
    }

    private static void SpeedLevels()
    {
        Check("pointer speed: level 1 = 300 px/s", Near(MouseMotion.PointerPixelsPerSecond(1), 300));
        Check("pointer speed: level 5 = 1300 px/s", Near(MouseMotion.PointerPixelsPerSecond(5), 1300));
        Check("pointer speed: level 10 = 2550 px/s", Near(MouseMotion.PointerPixelsPerSecond(10), 2550));
        Check("pointer speed: levels outside 1–10 are clamped",
            Near(MouseMotion.PointerPixelsPerSecond(0), 300) && Near(MouseMotion.PointerPixelsPerSecond(99), 2550));
        Check("scroll speed: level 1 = 2 notches/s", Near(MouseMotion.ScrollNotchesPerSecond(1), 2));
        Check("scroll speed: level 5 = 10 notches/s", Near(MouseMotion.ScrollNotchesPerSecond(5), 10));
        Check("scroll speed: level 10 = 20 notches/s", Near(MouseMotion.ScrollNotchesPerSecond(10), 20));
        Check("scroll speed: levels outside 1–10 are clamped",
            Near(MouseMotion.ScrollNotchesPerSecond(-3), 2) && Near(MouseMotion.ScrollNotchesPerSecond(11), 20));
    }

    // ------------------------------------------------------------------ accumulators

    private static void PointerAccumulation()
    {
        var acc = new PointerAccumulator();
        var first = acc.Add(100, -100, 0.008); // 0.8 px
        Check("pointer: a fraction is kept, nothing sent yet", first == (0, 0) && Near(acc.Remainder.X, 0.8) && Near(acc.Remainder.Y, -0.8));
        var second = acc.Add(100, -100, 0.008); // 1.6 px
        Check("pointer: the whole pixel is sent, the fraction carries", second == (1, -1) && Near(acc.Remainder.X, 0.6, 1e-9) && Near(acc.Remainder.Y, -0.6, 1e-9),
            $"{second} rem {Show(acc.Remainder)}");
        int total = 0;
        var slow = new PointerAccumulator();
        for (int i = 0; i < 125; i++) total += slow.Add(50, 0, 0.008).Dx; // 50 px/s for 1 s
        Check("pointer: slow movement adds up (50 px/s × 1 s ≈ 50 px)", total is 49 or 50, $"{total}");
        acc.Clear();
        Check("pointer: clear drops the fractions", acc.Remainder == (0, 0));
    }

    private static void WheelAccumulation()
    {
        var acc = new WheelAccumulator();
        int sent = 0;
        for (int i = 0; i < 3; i++) sent += acc.Add(10, 0.008); // 9.6 units per tick
        Check("wheel: below ±30 units nothing is sent", sent == 0 && Near(acc.Remainder, 28.8, 1e-9), $"rem {acc.Remainder:0.###}");
        int fourth = acc.Add(10, 0.008); // 38.4
        Check("wheel: at ±30 an amount is sent and the remainder kept", fourth == 30 && Near(acc.Remainder, 8.4, 1e-9), $"{fourth} rem {acc.Remainder:0.###}");
        var neg = new WheelAccumulator();
        int down = 0;
        for (int i = 0; i < 4; i++) down += neg.Add(-10, 0.008);
        Check("wheel: negative direction mirrors", down == -30 && Near(neg.Remainder, -8.4, 1e-9), $"{down} rem {neg.Remainder:0.###}");
        var big = new WheelAccumulator();
        int burst = big.Add(20, 0.05); // 120 units
        Check("wheel: a large step sends whole multiples of 30", burst == 120 && Near(big.Remainder, 0), $"{burst}");
        var rate = new WheelAccumulator();
        int units = 0;
        for (int i = 0; i < 125; i++) units += rate.Add(10, 0.008); // 10 notches/s for 1 s = 1200 units
        Check("wheel: 10 notches/s for 1 s ≈ 1200 units", Math.Abs(units + rate.Remainder - 1200) < 1e-6 && units >= 1170, $"{units}");
        acc.Clear();
        Check("wheel: clear drops the remainder", acc.Remainder == 0);
    }

    private static void Processor()
    {
        // Pointer: full tilt right at level 5 for 1 s → ≈ 1300 px; Y down positive.
        var p = new MouseMotionProcessor();
        int dx = 0, dy = 0;
        for (int i = 0; i < 125; i++)
        {
            var o = p.Step(1, 0, 0, 0, 5, 5, 0.008);
            dx += o.Dx; dy += o.Dy;
        }
        Check("motion: full right at level 5 for 1 s ≈ 1300 px right", Math.Abs(dx - 1300) <= 1 && dy == 0, $"dx {dx}, dy {dy}");

        var vendorDown = Vendor(0x73, 0xFF, 0x80, 0x7F); // left stick down (probe vector)
        var q = new MouseMotionProcessor();
        int down = 0;
        for (int i = 0; i < 10; i++) down += q.Step(vendorDown.Left.X, vendorDown.Left.Y, 0, 0, 5, 5, 0.008).Dy;
        Check("motion: stick down (vendor 73 FF) moves the pointer down (dy > 0)", down > 0, $"dy {down}");

        // Scroll stick up → wheel up (positive); right → horizontal wheel right (positive); down → negative.
        var s = new MouseMotionProcessor();
        int wheelUp = 0, hRight = 0, wheelDown = 0;
        for (int i = 0; i < 50; i++) wheelUp += s.Step(0, 0, 0, -1, 5, 5, 0.008).Wheel;
        s.Clear();
        for (int i = 0; i < 50; i++) hRight += s.Step(0, 0, 1, 0, 5, 5, 0.008).HorizontalWheel;
        s.Clear();
        for (int i = 0; i < 50; i++) wheelDown += s.Step(0, 0, 0, 1, 5, 5, 0.008).Wheel;
        Check("scroll: stick up → positive wheel", wheelUp > 0 && wheelUp % MouseMotion.WheelSendThreshold == 0, $"{wheelUp}");
        Check("scroll: stick right → positive horizontal wheel", hRight > 0, $"{hRight}");
        Check("scroll: stick down → negative wheel", wheelDown < 0, $"{wheelDown}");
        Check("scroll: level 5 full up for 0.4 s ≈ 4 notches (480 units)", Math.Abs(wheelUp - 480) <= MouseMotion.WheelSendThreshold, $"{wheelUp}");

        var gamepadUp = Gamepad(0x7F, 0x7F, 0x7F, 0x00); // right stick (scroll) up on the game-pad path
        var g = new MouseMotionProcessor();
        int gw = 0;
        for (int i = 0; i < 20; i++) gw += g.Step(gamepadUp.Left.X, gamepadUp.Left.Y, gamepadUp.Right.X, gamepadUp.Right.Y, 5, 5, 0.008).Wheel;
        Check("scroll: game-pad right stick up (RY 00) → positive wheel", gw > 0, $"{gw}");

        // Clearing: remainders build up, then the stick returns to the dead zone.
        var c = new MouseMotionProcessor();
        c.Step(0.3, 0.3, 0.3, -0.3, 1, 1, 0.008);
        bool hadRemainder = c.Pointer.Remainder != (0, 0) && c.Wheel.Remainder != 0 && c.HorizontalWheel.Remainder != 0;
        var idle = c.Step(0.05, -0.05, 0.1, 0.0, 1, 1, 0.008);
        Check("clearing: back in the dead zone clears pointer and wheel remainders",
            hadRemainder && idle.IsEmpty && c.Pointer.Remainder == (0, 0) && c.Wheel.Remainder == 0 && c.HorizontalWheel.Remainder == 0);
        c.Step(0.3, 0.3, 0.3, -0.3, 1, 1, 0.008);
        c.Clear();
        Check("clearing: Clear (mouse mode stopped) clears everything",
            c.Pointer.Remainder == (0, 0) && c.Wheel.Remainder == 0 && c.HorizontalWheel.Remainder == 0);
        var still = new MouseMotionProcessor();
        bool none = true;
        for (int i = 0; i < 200; i++)
            if (!still.Step(StickPosition.Centre.Left.X, StickPosition.Centre.Left.Y, StickPosition.Centre.Right.X, StickPosition.Centre.Right.Y, 10, 10, 0.008).IsEmpty)
                none = false;
        Check("motion: centred sticks never move or scroll", none);
    }

    // ------------------------------------------------------------------ settings

    /// <summary>The shape of the app's configuration options (Core/Config.cs AppConfig.JsonOptions).</summary>
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static MouseModeSettings? Parse(string json) => JsonSerializer.Deserialize<MouseModeSettings>(json, JsonOptions);

    private static void Settings()
    {
        var d = MouseModeSettings.Normalize(null);
        Check("settings: missing/null → off, Left, 5, 5",
            !d.Enabled && d.PointerStick == MouseStick.Left && d.PointerSpeed == 5 && d.ScrollSpeed == 5);
        var fresh = new MouseModeSettings();
        Check("settings: new profile defaults → off, Left, 5, 5",
            !fresh.Enabled && fresh.PointerStick == MouseStick.Left && fresh.PointerSpeed == 5 && fresh.ScrollSpeed == 5);
        var clamped = MouseModeSettings.Normalize(new MouseModeSettings { PointerSpeed = 0, ScrollSpeed = 11 });
        Check("settings: speeds clamped to 1–10", clamped.PointerSpeed == 1 && clamped.ScrollSpeed == 10);
        var negative = MouseModeSettings.Normalize(new MouseModeSettings { PointerSpeed = -5, ScrollSpeed = int.MaxValue });
        Check("settings: extreme speeds clamped", negative.PointerSpeed == 1 && negative.ScrollSpeed == 10);
        var badStick = MouseModeSettings.Normalize(new MouseModeSettings { PointerStick = (MouseStick)7 });
        Check("settings: undefined stick value → Left", badStick.PointerStick == MouseStick.Left);
        Check("settings: the other stick scrolls",
            new MouseModeSettings { PointerStick = MouseStick.Left }.ScrollStick == MouseStick.Right &&
            new MouseModeSettings { PointerStick = MouseStick.Right }.ScrollStick == MouseStick.Left);

        var loaded = MouseModeSettings.Normalize(Parse("{\"Enabled\":true,\"PointerStick\":\"Middle\",\"PointerSpeed\":42,\"ScrollSpeed\":0}"));
        Check("json: unknown stick name → Left, speeds clamped, flag kept",
            loaded.Enabled && loaded.PointerStick == MouseStick.Left && loaded.PointerSpeed == 10 && loaded.ScrollSpeed == 1);
        Check("json: \"Right\" and \"right\" → Right",
            Parse("{\"PointerStick\":\"Right\"}")!.PointerStick == MouseStick.Right && Parse("{\"PointerStick\":\"right\"}")!.PointerStick == MouseStick.Right);
        Check("json: number 1 → Right; \"7\", 7, null, {} → Left",
            Parse("{\"PointerStick\":1}")!.PointerStick == MouseStick.Right &&
            Parse("{\"PointerStick\":\"7\"}")!.PointerStick == MouseStick.Left &&
            Parse("{\"PointerStick\":7}")!.PointerStick == MouseStick.Left &&
            Parse("{\"PointerStick\":null}")!.PointerStick == MouseStick.Left &&
            Parse("{\"PointerStick\":{\"x\":1},\"PointerSpeed\":3}") is { PointerStick: MouseStick.Left, PointerSpeed: 3 });
        var partial = MouseModeSettings.Normalize(Parse("{\"Enabled\":true}"));
        Check("json: missing members take the defaults",
            partial.Enabled && partial.PointerStick == MouseStick.Left && partial.PointerSpeed == 5 && partial.ScrollSpeed == 5);
        Check("json: null object → defaults after normalization", !MouseModeSettings.Normalize(Parse("null")).Enabled);
        var json = JsonSerializer.Serialize(new MouseModeSettings { Enabled = true, PointerStick = MouseStick.Right, PointerSpeed = 7, ScrollSpeed = 2 }, JsonOptions);
        var back = Parse(json)!;
        Check("json: written with the stick name and read back equal",
            Regex.Replace(json, @"\s", "").Contains("\"PointerStick\":\"Right\"") && back.Enabled && back.PointerStick == MouseStick.Right && back.PointerSpeed == 7 && back.ScrollSpeed == 2, Regex.Replace(json, @"\s", ""));

        var source = new MouseModeSettings { Enabled = true, PointerStick = MouseStick.Right, PointerSpeed = 9, ScrollSpeed = 3 };
        var copy = MouseModeSettings.CopyOf(source);
        bool equal = copy.Enabled && copy.PointerStick == MouseStick.Right && copy.PointerSpeed == 9 && copy.ScrollSpeed == 3;
        copy.PointerSpeed = 1;
        copy.Enabled = false;
        Check("duplicate: the copy has the same values and is independent",
            equal && !ReferenceEquals(copy, source) && source.PointerSpeed == 9 && source.Enabled);
        var copyOfNothing = MouseModeSettings.CopyOf(null);
        Check("duplicate: nothing to copy → defaults", !copyOfNothing.Enabled && copyOfNothing.PointerSpeed == 5);
        var clone = source.Clone();
        Check("clone: equal values, different object",
            !ReferenceEquals(clone, source) && clone.Enabled == source.Enabled && clone.PointerStick == source.PointerStick &&
            clone.PointerSpeed == source.PointerSpeed && clone.ScrollSpeed == source.ScrollSpeed);
    }

    /// <summary>The profile member as the app reads it (Profile.MouseMode inside a profile object).</summary>
    private sealed class ProfileShape
    {
        public string Name { get; set; } = "";
        public MouseModeSettings? MouseMode { get; set; }
    }

    /// <summary>Reads {"Name":"p","MouseMode":<paramref name="value"/>} like a profile and normalizes
    /// the member as loading does; null when the whole read throws.</summary>
    private static MouseModeSettings? ReadMember(string value, out bool threw)
    {
        threw = false;
        try
        {
            var profile = JsonSerializer.Deserialize<ProfileShape>("{\"Name\":\"p\",\"MouseMode\":" + value + ",\"After\":1}", JsonOptions);
            return MouseModeSettings.Normalize(profile?.MouseMode);
        }
        catch (Exception)
        {
            threw = true;
            return null;
        }
    }

    private static void Lenient(string name, string value, bool enabled, MouseStick stick, int pointer, int scroll)
    {
        var s = ReadMember(value, out bool threw);
        Check($"lenient json: {name}", !threw && s != null && s.Enabled == enabled && s.PointerStick == stick &&
            s.PointerSpeed == pointer && s.ScrollSpeed == scroll,
            threw ? "threw" : $"{s!.Enabled} {s.PointerStick} {s.PointerSpeed} {s.ScrollSpeed}");
    }

    private static void LenientJson()
    {
        Lenient("speed as numeric string \"7\"", "{\"PointerSpeed\":\"7\"}", false, MouseStick.Left, 7, 5);
        Lenient("speed 5.5 → rounded 6, 2.4 → 2", "{\"PointerSpeed\":5.5,\"ScrollSpeed\":2.4}", false, MouseStick.Left, 6, 2);
        Lenient("speed null → 5", "{\"PointerSpeed\":null,\"ScrollSpeed\":null}", false, MouseStick.Left, 5, 5);
        Lenient("speed out of range (1e9, -3) → clamped", "{\"PointerSpeed\":1e9,\"ScrollSpeed\":-3}", false, MouseStick.Left, 10, 1);
        Lenient("speed beyond Int64 (1e400) → clamped", "{\"PointerSpeed\":1e400,\"ScrollSpeed\":-1e400}", false, MouseStick.Left, 10, 1);
        Lenient("speed as text \"fast\", true, [], {} → 5", "{\"PointerSpeed\":\"fast\",\"ScrollSpeed\":[1]}", false, MouseStick.Left, 5, 5);
        Lenient("speed true / object → 5", "{\"PointerSpeed\":true,\"ScrollSpeed\":{\"v\":3}}", false, MouseStick.Left, 5, 5);
        Lenient("speed numeric string \" 9.6 \" → 10", "{\"ScrollSpeed\":\" 9.6 \"}", false, MouseStick.Left, 5, 10);
        Lenient("Enabled \"yes\" → false", "{\"Enabled\":\"yes\"}", false, MouseStick.Left, 5, 5);
        Lenient("Enabled \"TRUE\" → true", "{\"Enabled\":\"TRUE\"}", true, MouseStick.Left, 5, 5);
        Lenient("Enabled \"false\" → false", "{\"Enabled\":\"false\"}", false, MouseStick.Left, 5, 5);
        Lenient("Enabled 1 / null → false", "{\"Enabled\":1}", false, MouseStick.Left, 5, 5);
        Lenient("Enabled null → false", "{\"Enabled\":null,\"PointerStick\":\"Right\"}", false, MouseStick.Right, 5, 5);
        Lenient("stick \"Middle\" → Left", "{\"Enabled\":true,\"PointerStick\":\"Middle\"}", true, MouseStick.Left, 5, 5);
        Lenient("stick true / [] → Left", "{\"PointerStick\":[\"Right\"]}", false, MouseStick.Left, 5, 5);
        Lenient("member names ignore case", "{\"enabled\":true,\"pointerstick\":\"right\",\"POINTERSPEED\":8,\"scrollSpeed\":3}", true, MouseStick.Right, 8, 3);
        Lenient("unknown members skipped", "{\"Enabled\":true,\"Extra\":{\"a\":[1,2]},\"ScrollSpeed\":4}", true, MouseStick.Left, 5, 4);
        Lenient("MouseMode null → defaults", "null", false, MouseStick.Left, 5, 5);
        Lenient("MouseMode a string → defaults", "\"on\"", false, MouseStick.Left, 5, 5);
        Lenient("MouseMode a number → defaults", "3", false, MouseStick.Left, 5, 5);
        Lenient("MouseMode an array → defaults", "[{\"Enabled\":true}]", false, MouseStick.Left, 5, 5);
        Lenient("MouseMode true → defaults", "true", false, MouseStick.Left, 5, 5);
        var missing = JsonSerializer.Deserialize<ProfileShape>("{\"Name\":\"p\"}", JsonOptions);
        Check("lenient json: member missing → defaults after normalization",
            missing != null && MouseModeSettings.Normalize(missing.MouseMode) is { Enabled: false, PointerSpeed: 5, ScrollSpeed: 5 });
        var after = JsonSerializer.Deserialize<ProfileShape>("{\"MouseMode\":{\"PointerSpeed\":\"x\"},\"Name\":\"next\"}", JsonOptions);
        Check("lenient json: the members after MouseMode are still read", after?.Name == "next");
    }

    // ------------------------------------------------------------------ stick freshness

    private static void Freshness()
    {
        var tilted = new StickPosition(0xFF, 0x7F, 0x80, 0x00);
        var snapshot = new StickSnapshot(tilted, 10_000);
        Check("freshness: limit is 250 ms", StickSnapshot.FreshForMs == 250);
        Check("freshness: same instant → fresh", snapshot.IsFresh(10_000) && snapshot.PositionAt(10_000) == tilted);
        Check("freshness: 250 ms old → still fresh (boundary)", snapshot.IsFresh(10_250) && snapshot.PositionAt(10_250) == tilted);
        Check("freshness: 251 ms old → stale, centred", !snapshot.IsFresh(10_251) && snapshot.PositionAt(10_251) == StickPosition.Centre);
        Check("freshness: 5 s old (Bluetooth silence) → centred", snapshot.PositionAt(15_000) == StickPosition.Centre);
        Check("freshness: time read slightly ahead of now → fresh", snapshot.IsFresh(9_990));
        Check("freshness: never updated → centred", !StickSnapshot.None.IsFresh(0) && StickSnapshot.None.PositionAt(long.MaxValue) == StickPosition.Centre);
        var p = new MouseMotionProcessor();
        var stale = snapshot.PositionAt(11_000);
        var o = p.Step(stale.Left.X, stale.Left.Y, stale.Right.X, stale.Right.Y, 10, 10, 0.05);
        Check("freshness: a stale tilted snapshot produces no motion", o.IsEmpty);
    }

    // ------------------------------------------------------------------ controller (clicks and stops)

    private sealed class RecordingOutput : IMouseModeOutput
    {
        private readonly object _gate = new();
        private readonly System.Collections.Generic.List<string> _events = new();
        public volatile bool ThrowOnMotion;
        public int MotionCount;

        public void ButtonDown(MouseModeButton button) { lock (_gate) _events.Add(button + " down"); }
        public void ButtonUp(MouseModeButton button) { lock (_gate) _events.Add(button + " up"); }

        public void Motion(int dx, int dy, int wheel, int horizontalWheel)
        {
            if (ThrowOnMotion) throw new InvalidOperationException("output failed");
            Interlocked.Increment(ref MotionCount);
        }

        public string[] Take()
        {
            lock (_gate)
            {
                var copy = _events.ToArray();
                _events.Clear();
                return copy;
            }
        }
    }

    private static string Show(string[] events) => events.Length == 0 ? "(nothing)" : string.Join(", ", events);

    private static bool Is(string[] events, params string[] expected) =>
        events.Length == expected.Length && System.Linq.Enumerable.SequenceEqual(events, expected);

    private static readonly MouseModeSettings On = new() { Enabled = true };
    private static readonly MouseModeSettings Off = new() { Enabled = false };

    /// <summary>An active controller (no loop thread: clicks and stops only).</summary>
    private static MouseModeController Active(RecordingOutput output, System.Collections.Generic.List<string>? log = null)
    {
        var c = new MouseModeController(() => StickSnapshot.None, output, m => log?.Add(m), () => 0);
        c.SetProfile("desk", On);
        c.SetConnected(true);
        return c;
    }

    private const uint A = MouseModeController.ButtonA, B = MouseModeController.ButtonB;

    private static void ControllerClicks()
    {
        Check("controller: A is 0x2000, B is 0x1000", A == 0x2000 && B == 0x1000);

        var o = new RecordingOutput();
        var c = Active(o);
        Check("controller: active with an enabled profile, connected", c.IsActive);
        c.OnMask(A);
        var press = o.Take();
        c.OnMask(0);
        var release = o.Take();
        Check("clicks: A press/release → left down/up", Is(press, "Left down") && Is(release, "Left up"), $"{Show(press)} / {Show(release)}");
        c.OnMask(B);
        c.OnMask(0);
        var right = o.Take();
        Check("clicks: B maps to the right button", Is(right, "Right down", "Right up"), Show(right));
        c.OnMask(A | B);
        c.OnMask(A | B | 0x10); // X pressed too: no change for A/B
        var both = o.Take();
        Check("clicks: other buttons do not click; A and B together", Is(both, "Left down", "Right down"), Show(both));
        c.OnMask(0);
        o.Take();

        // Profile switch with A held → exactly one left-up; the later physical release sends nothing.
        c.OnMask(A);
        o.Take();
        c.SetProfile("other", On);
        var switched = o.Take();
        c.OnMask(0);
        var afterRelease = o.Take();
        Check("stop: profile switch with A held → exactly one left up", Is(switched, "Left up") && afterRelease.Length == 0,
            $"{Show(switched)} / then {Show(afterRelease)}");
        Check("stop: still active after switching to a profile that has it on", c.IsActive);

        // Each stop condition releases the held buttons.
        StopReleases("pause", x => x.SetPaused(true));
        StopReleases("combination recording", x => x.SetRecording(true));
        StopReleases("disconnect", x => x.SetConnected(false));
        StopReleases("setting turned off", x => x.SetProfile("desk", Off));
        StopReleases("switch to a profile without it", x => x.SetProfile("game", Off));

        // Mask 0 (loss, no response, path switch, Bluetooth silence) releases through the edges.
        var m = new RecordingOutput();
        var mc = Active(m);
        mc.OnMask(A | B);
        m.Take();
        mc.OnMask(0);
        var zero = m.Take();
        Check("stop: mask 0 (loss/silence) releases both buttons", Is(zero, "Left up", "Right up"), Show(zero));

        // While stopped, presses do not click; resuming does not click a button already held.
        var p = new RecordingOutput();
        var pc = Active(p);
        pc.SetPaused(true);
        pc.OnMask(A);
        var whilePaused = p.Take();
        pc.SetPaused(false);
        var onResume = p.Take();
        pc.OnMask(0);
        var heldRelease = p.Take();
        pc.OnMask(A);
        var nextPress = p.Take();
        Check("start: no click while paused", whilePaused.Length == 0, Show(whilePaused));
        Check("start: becoming active with A already held sends nothing (no press edge)", onResume.Length == 0 && heldRelease.Length == 0,
            $"{Show(onResume)} / {Show(heldRelease)}");
        Check("start: the next real press clicks", Is(nextPress, "Left down"), Show(nextPress));

        var s = new RecordingOutput();
        var sc = new MouseModeController(() => StickSnapshot.None, s, _ => { }, () => 0);
        sc.SetConnected(true);
        sc.OnMask(A); // held before the profile with mouse mode becomes active
        sc.SetProfile("desk", On);
        var startHeld = s.Take();
        sc.OnMask(0);
        var startRelease = s.Take();
        Check("start: a profile switch into mouse mode with A held does not click", startHeld.Length == 0 && startRelease.Length == 0,
            $"{Show(startHeld)} / {Show(startRelease)}");

        var inactive = new RecordingOutput();
        var ic = new MouseModeController(() => StickSnapshot.None, inactive, _ => { }, () => 0);
        ic.SetProfile("desk", On); // not connected yet
        ic.OnMask(A);
        ic.OnMask(0);
        Check("controller: not connected → inactive, no clicks", !ic.IsActive && inactive.Take().Length == 0);

        // ActiveChanged follows the state.
        var changes = new System.Collections.Generic.List<bool>();
        var e = new MouseModeController(() => StickSnapshot.None, new RecordingOutput(), _ => { }, () => 0);
        e.ActiveChanged += changes.Add;
        e.SetProfile("desk", On);
        e.SetConnected(true);
        e.SetPaused(true);
        e.SetPaused(true);
        e.SetPaused(false);
        Check("controller: ActiveChanged true/false/true on start, pause, resume", Is(changes.ConvertAll(v => v.ToString()).ToArray(), "True", "False", "True"),
            string.Join(",", changes));

        // Dispose: releases, then nothing at all.
        var d = new RecordingOutput();
        var dc = Active(d);
        dc.OnMask(A);
        d.Take();
        dc.Dispose();
        var onDispose = d.Take();
        dc.OnMask(0);
        dc.OnMask(A);
        dc.SetProfile("other", On);
        dc.SetConnected(true);
        dc.Dispose();
        var afterDispose = d.Take();
        Check("dispose: releases the held button once", Is(onDispose, "Left up"), Show(onDispose));
        Check("dispose: nothing is sent afterwards", afterDispose.Length == 0 && !dc.IsActive, Show(afterDispose));
    }

    private const uint L3 = MouseModeController.LeftStickClick, R3 = MouseModeController.RightStickClick;

    /// <summary>Clicking the scroll stick presses the middle button (spec §2 "Modo mouse").</summary>
    private static void MiddleClicks()
    {
        Check("middle: L3 is 0x2, R3 is 0x4", L3 == 0x2 && R3 == 0x4);

        // Default: pointer on the left stick → the right stick scrolls → R3 = middle, L3 nothing.
        var o = new RecordingOutput();
        var c = Active(o);
        c.OnMask(R3);
        var press = o.Take();
        c.OnMask(0);
        var release = o.Take();
        Check("middle: pointer left → R3 press/release → middle down/up", Is(press, "Middle down") && Is(release, "Middle up"),
            $"{Show(press)} / {Show(release)}");
        c.OnMask(L3);
        c.OnMask(0);
        var pointerClick = o.Take();
        Check("middle: pointer left → L3 (pointer stick) does not click", pointerClick.Length == 0, Show(pointerClick));
        c.OnMask(A | R3);
        c.OnMask(0);
        var together = o.Take();
        Check("middle: A and R3 together → left and middle", Is(together, "Left down", "Middle down", "Left up", "Middle up"), Show(together));

        // Pointer on the right stick → the left stick scrolls → L3 = middle, R3 nothing.
        var r = new RecordingOutput();
        var rc = Active(r);
        rc.SetProfile("desk", new MouseModeSettings { Enabled = true, PointerStick = MouseStick.Right });
        r.Take();
        rc.OnMask(R3);
        rc.OnMask(0);
        var rightPointer = r.Take();
        rc.OnMask(L3);
        rc.OnMask(0);
        var leftScroll = r.Take();
        Check("middle: pointer right → R3 does not click", rightPointer.Length == 0, Show(rightPointer));
        Check("middle: pointer right → L3 press/release → middle down/up", Is(leftScroll, "Middle down", "Middle up"), Show(leftScroll));

        // Swapping the pointer stick while the scroll stick is held releases the middle button once;
        // the later physical release (now the pointer stick) sends nothing.
        var w = new RecordingOutput();
        var wc = Active(w);
        wc.OnMask(R3);
        w.Take();
        wc.SetProfile("desk", new MouseModeSettings { Enabled = true, PointerStick = MouseStick.Right });
        var swapped = w.Take();
        wc.OnMask(0);
        var afterSwap = w.Take();
        Check("middle: swapping the pointer stick while held → exactly one middle up", Is(swapped, "Middle up") && afterSwap.Length == 0,
            $"{Show(swapped)} / then {Show(afterSwap)}");

        // Stops and loss release the middle button too.
        foreach (var (name, stop) in new (string, Action<MouseModeController>)[]
        {
            ("pause", x => x.SetPaused(true)),
            ("disconnect", x => x.SetConnected(false)),
            ("setting turned off", x => x.SetProfile("desk", Off)),
            ("profile switch", x => x.SetProfile("other", On)),
            ("dispose", x => x.Dispose()),
        })
        {
            var s = new RecordingOutput();
            var sc = Active(s);
            sc.OnMask(R3);
            s.Take();
            stop(sc);
            var released = s.Take();
            sc.OnMask(0);
            var later = s.Take();
            Check($"middle: {name} with the scroll stick held → one middle up", Is(released, "Middle up") && later.Length == 0,
                $"{Show(released)} / {Show(later)}");
        }
        // A scroll stick already held when mouse mode becomes active does not click until pressed again.
        var h = new RecordingOutput();
        var hc = Active(h);
        hc.SetPaused(true);
        hc.OnMask(R3);
        hc.SetPaused(false);
        var onResume = h.Take();
        hc.OnMask(0);
        var heldRelease = h.Take();
        hc.OnMask(R3);
        var nextPress = h.Take();
        Check("middle: becoming active with the scroll stick held sends nothing; the next press clicks",
            onResume.Length == 0 && heldRelease.Length == 0 && Is(nextPress, "Middle down"),
            $"{Show(onResume)} / {Show(heldRelease)} / {Show(nextPress)}");

        var z = new RecordingOutput();
        var zc = Active(z);
        zc.OnMask(R3);
        z.Take();
        zc.OnMask(0);
        Check("middle: mask 0 (loss/silence) releases the middle button", Is(z.Take(), "Middle up"));
    }

    private static void StopReleases(string name, Action<MouseModeController> stop)
    {
        var o = new RecordingOutput();
        var c = Active(o);
        c.OnMask(A | B);
        o.Take();
        stop(c);
        var released = o.Take();
        c.OnMask(0);
        var later = o.Take();
        c.OnMask(A);
        var pressWhileStopped = o.Take();
        Check($"stop: {name} releases held buttons once, no clicks while stopped",
            !c.IsActive && Is(released, "Left up", "Right up") && later.Length == 0 && pressWhileStopped.Length == 0,
            $"{Show(released)} / {Show(later)} / {Show(pressWhileStopped)}");
    }

    // ------------------------------------------------------------------ controller (motion loop)

    private static bool WaitFor(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(10);
        }
        return condition();
    }

    private static void ControllerLoop()
    {
        var tilted = new StickPosition(0xFF, 0x7F, 0x80, 0x7F); // left stick full right

        // Fresh tilted sticks move; stale ones do not; nothing after Dispose.
        var o = new RecordingOutput();
        long updatedAt = Environment.TickCount64;
        var c = new MouseModeController(() => new StickSnapshot(tilted, Volatile.Read(ref updatedAt)), o, _ => { });
        c.SetProfile("desk", On);
        c.SetConnected(true);
        c.Start();
        bool moved = WaitFor(() =>
        {
            Volatile.Write(ref updatedAt, Environment.TickCount64); // reports keep arriving
            return Volatile.Read(ref o.MotionCount) > 3;
        });
        Check("loop: fresh tilted stick moves the pointer", moved, $"{o.MotionCount} motions");

        Volatile.Write(ref updatedAt, Environment.TickCount64 - 1000); // the link dropped 1 s ago
        Thread.Sleep(60);
        int before = Volatile.Read(ref o.MotionCount);
        Thread.Sleep(200);
        int stale = Volatile.Read(ref o.MotionCount) - before;
        Check("loop: a stale snapshot (> 250 ms) stops the pointer", stale == 0, $"{stale} motions while stale");

        Volatile.Write(ref updatedAt, long.MaxValue / 2); // fresh again (time ahead of now counts as fresh)
        bool resumed = WaitFor(() => Volatile.Read(ref o.MotionCount) > before + 3);
        c.Dispose();
        int atDispose = Volatile.Read(ref o.MotionCount);
        Thread.Sleep(150);
        Check("loop: moves again when fresh; nothing is sent after Dispose",
            resumed && Volatile.Read(ref o.MotionCount) == atDispose, $"{atDispose} → {o.MotionCount}");

        // Inactive: no motion even with fresh tilted sticks.
        var idle = new RecordingOutput();
        var ic = new MouseModeController(() => new StickSnapshot(tilted, Environment.TickCount64), idle, _ => { });
        ic.SetProfile("desk", On);
        ic.SetConnected(true);
        ic.SetPaused(true);
        ic.Start();
        Thread.Sleep(150);
        Check("loop: paused → no motion", Volatile.Read(ref idle.MotionCount) == 0, $"{idle.MotionCount}");
        ic.Dispose();

        // A fault of the loop is terminal and visible.
        var f = new RecordingOutput { ThrowOnMotion = true };
        var log = new System.Collections.Generic.List<string>();
        var changes = new System.Collections.Generic.List<bool>();
        var fc = new MouseModeController(() => new StickSnapshot(tilted, Environment.TickCount64), f, m => { lock (log) log.Add(m); });
        fc.ActiveChanged += v => { lock (changes) changes.Add(v); };
        fc.SetProfile("desk", On);
        fc.SetConnected(true);
        fc.OnMask(A); // held while the loop faults
        f.Take();
        fc.Start();
        bool stopped = WaitFor(() => !fc.IsActive);
        var released = f.Take();
        fc.OnMask(0);
        fc.OnMask(A);
        var afterFault = f.Take();
        fc.SetPaused(true);
        fc.SetPaused(false); // would re-activate if the fault were not terminal
        int faultLogs;
        lock (log) faultLogs = log.FindAll(m => m.Contains("erro")).Count;
        bool[] seen;
        lock (changes) seen = changes.ToArray();
        Check("fault: the loop failing stops mouse mode and releases the held button",
            stopped && Is(released, "Left up"), Show(released));
        Check("fault: terminal — no clicks and no restart afterwards", afterFault.Length == 0 && !fc.IsActive, Show(afterFault));
        Check("fault: logged once; ActiveChanged(false) raised", faultLogs == 1 && seen.Length == 2 && seen[0] && !seen[1],
            $"{faultLogs} logs, changes {string.Join(",", seen)}");
        fc.Dispose();
    }

    // ------------------------------------------------------------------ config wiring (text)

    /// <summary>Config.cs cannot be linked without the WPF app; its use of the pure helpers is checked as text.</summary>
    private static void ConfigWiring(string? root)
    {
        root ??= FindSourceRoot();
        var path = root == null ? null : Path.Combine(root, "Core", "Config.cs");
        bool found = path != null && File.Exists(path);
        Check("app source found (src/UltimateBackBinds/Core/Config.cs)", found, path ?? "not found; pass src/UltimateBackBinds as the first argument");
        if (!found) return;
        var text = File.ReadAllText(path!);
        Check("config: Profile has a MouseMode member",
            Regex.IsMatch(text, @"public\s+MouseModeSettings\s+MouseMode\s*\{\s*get;\s*set;\s*\}"));
        var copyAs = Regex.Match(text, @"public\s+Profile\s+CopyAs\(string name\)\s*=>\s*new\(\)\s*\{(?<body>[^}]*)\}", RegexOptions.Singleline);
        Check("config: \"Duplicar\" (Profile.CopyAs) copies the mouse mode",
            copyAs.Success && copyAs.Groups["body"].Value.Contains("MouseMode = MouseModeSettings.CopyOf(MouseMode)"));
        Check("config: loading normalizes each profile's mouse mode",
            text.Contains("profile.MouseMode = MouseModeSettings.Normalize(profile.MouseMode)"));
    }

    private static string? FindSourceRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "UltimateBackBinds");
            if (File.Exists(Path.Combine(candidate, "UltimateBackBinds.csproj"))) return candidate;
        }
        return null;
    }
}
