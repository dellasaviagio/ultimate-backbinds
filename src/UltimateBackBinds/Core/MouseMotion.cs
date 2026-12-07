using System;

namespace UltimateBackBinds.Core;

/// <summary>
/// Mouse-mode motion rules (spec §3 "Mouse mode"): radial dead zone, quadratic response, pointer and
/// scroll speeds per level. Pure: no Win32, no WPF, no clock — the caller passes the elapsed time.
/// </summary>
public static class MouseMotion
{
    /// <summary>Radial dead zone on the normalized stick magnitude.</summary>
    public const double DeadZone = 0.15;

    /// <summary>Wheel units of one notch (WHEEL_DELTA).</summary>
    public const int WheelUnitsPerNotch = 120;

    /// <summary>A wheel amount is sent once the accumulator reaches ± this many units.</summary>
    public const int WheelSendThreshold = 30;

    /// <summary>
    /// Stick response: magnitude m = min(1, |v|); m ≤ <see cref="DeadZone"/> → (0, 0); otherwise
    /// m' = (m − 0.15) / 0.85 and the output is direction × m'² (so its length is within [0, 1]).
    /// Axes keep their sign (X right, Y down).
    /// </summary>
    public static (double X, double Y) Response(double x, double y)
    {
        double length = Math.Sqrt(x * x + y * y);
        double magnitude = Math.Min(1.0, length);
        if (!(magnitude > DeadZone)) return (0, 0); // also catches NaN
        double scaled = (magnitude - DeadZone) / (1.0 - DeadZone);
        double gain = scaled * scaled / length;
        return (x * gain, y * gain);
    }

    /// <summary>"Velocidade do ponteiro" 1–10 → 300 + 250 · (level − 1) px/s at full tilt.</summary>
    public static double PointerPixelsPerSecond(int level) => 300.0 + 250.0 * (MouseModeSettings.ClampSpeed(level) - 1);

    /// <summary>"Velocidade da rolagem" 1–10 → 2 + 2 · (level − 1) notches/s at full tilt.</summary>
    public static double ScrollNotchesPerSecond(int level) => 2.0 + 2.0 * (MouseModeSettings.ClampSpeed(level) - 1);
}

/// <summary>
/// Fractional pointer movement per axis: the whole pixels are returned, the fraction is kept for the
/// next tick (so slow tilts still move).
/// </summary>
public sealed class PointerAccumulator
{
    private double _x, _y;

    public (double X, double Y) Remainder => (_x, _y);

    /// <summary>Adds velocity (px/s) × seconds and returns the whole pixels to move now.</summary>
    public (int Dx, int Dy) Add(double velocityX, double velocityY, double seconds)
    {
        _x += velocityX * seconds;
        _y += velocityY * seconds;
        int dx = (int)Math.Truncate(_x);
        int dy = (int)Math.Truncate(_y);
        _x -= dx;
        _y -= dy;
        return (dx, dy);
    }

    public void Clear() => _x = _y = 0;
}

/// <summary>
/// One wheel axis in wheel units (120 per notch). An amount is returned once the accumulator reaches
/// ±<see cref="MouseMotion.WheelSendThreshold"/>: the whole multiples of the threshold are sent and
/// the remainder is kept.
/// </summary>
public sealed class WheelAccumulator
{
    private double _units;

    public double Remainder => _units;

    /// <summary>Adds rate (notches/s, positive = wheel up / right) × seconds; returns the units to send
    /// now (0 below the threshold).</summary>
    public int Add(double notchesPerSecond, double seconds)
    {
        _units += notchesPerSecond * MouseMotion.WheelUnitsPerNotch * seconds;
        if (Math.Abs(_units) < MouseMotion.WheelSendThreshold) return 0;
        int amount = (int)Math.Truncate(_units / MouseMotion.WheelSendThreshold) * MouseMotion.WheelSendThreshold;
        _units -= amount;
        return amount;
    }

    public void Clear() => _units = 0;
}

/// <summary>What one tick sends: relative pointer pixels and wheel units (positive wheel = up,
/// positive horizontal wheel = right).</summary>
public readonly record struct MouseMotionOutput(int Dx, int Dy, int Wheel, int HorizontalWheel)
{
    public bool IsEmpty => Dx == 0 && Dy == 0 && Wheel == 0 && HorizontalWheel == 0;
}

/// <summary>
/// One mouse-mode tick from the normalized sticks: the pointer stick moves the pointer, the other
/// scrolls (stick up → wheel up, stick right → horizontal wheel right). A stick back in the dead zone
/// clears its accumulators; <see cref="Clear"/> clears all of them (mouse mode stopped).
/// </summary>
public sealed class MouseMotionProcessor
{
    private readonly PointerAccumulator _pointer = new();
    private readonly WheelAccumulator _wheel = new();
    private readonly WheelAccumulator _horizontalWheel = new();

    public PointerAccumulator Pointer => _pointer;
    public WheelAccumulator Wheel => _wheel;
    public WheelAccumulator HorizontalWheel => _horizontalWheel;

    /// <param name="pointerX">Pointer stick X (−1..1, right positive).</param>
    /// <param name="pointerY">Pointer stick Y (−1..1, down positive).</param>
    /// <param name="scrollX">Scroll stick X (−1..1, right positive).</param>
    /// <param name="scrollY">Scroll stick Y (−1..1, down positive).</param>
    public MouseMotionOutput Step(double pointerX, double pointerY, double scrollX, double scrollY,
        int pointerSpeed, int scrollSpeed, double seconds)
    {
        int dx = 0, dy = 0, wheel = 0, horizontal = 0;

        var (px, py) = MouseMotion.Response(pointerX, pointerY);
        if (px == 0 && py == 0)
        {
            _pointer.Clear();
        }
        else
        {
            double speed = MouseMotion.PointerPixelsPerSecond(pointerSpeed);
            (dx, dy) = _pointer.Add(px * speed, py * speed, seconds);
        }

        var (sx, sy) = MouseMotion.Response(scrollX, scrollY);
        if (sx == 0 && sy == 0)
        {
            _wheel.Clear();
            _horizontalWheel.Clear();
        }
        else
        {
            double rate = MouseMotion.ScrollNotchesPerSecond(scrollSpeed);
            wheel = _wheel.Add(-sy * rate, seconds); // Y grows downward; stick up = wheel up (positive)
            horizontal = _horizontalWheel.Add(sx * rate, seconds);
        }

        return new MouseMotionOutput(dx, dy, wheel, horizontal);
    }

    public void Clear()
    {
        _pointer.Clear();
        _wheel.Clear();
        _horizontalWheel.Clear();
    }
}
