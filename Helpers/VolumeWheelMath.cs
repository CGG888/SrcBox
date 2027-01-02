using System;

namespace LibmpvIptvClient.Helpers;

/// <summary>
/// Volume wheel policy shared by the video host, the fullscreen overlay bar and the embedded volume
/// slider. One standard wheel notch (delta 120) moves the volume by 5 points; the movement scales
/// proportionally with the reported delta so high-resolution wheels and precision touchpads produce
/// smooth small steps instead of jumping a full notch per event.
/// </summary>
public static class VolumeWheelMath
{
    /// <summary>Volume points moved by one standard wheel notch.</summary>
    public const double StepPerNotch = 5.0;

    /// <summary>Mouse wheel delta reported for one standard notch.</summary>
    public const int NotchDelta = 120;

    /// <summary>Signed volume change for a wheel delta (may be fractional for high-resolution wheels).</summary>
    public static double StepForDelta(int delta) => delta * StepPerNotch / NotchDelta;

    /// <summary>Applies a wheel delta to the volume and clamps the result to the 0..100 range.</summary>
    public static double Next(double current, int delta)
    {
        var value = current + StepForDelta(delta);
        if (double.IsNaN(value)) return current;
        return Math.Max(0, Math.Min(100, value));
    }
}
