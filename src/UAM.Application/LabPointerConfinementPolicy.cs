namespace UAM.Application;

/// <summary>
/// Decides when pointer confinement has actually failed. A capture loss caused
/// by the Lab's own button release is expected and recoverable; only an
/// observed pointer outside the canvas, a failed warp, an unsupported platform,
/// or a focus loss means the session can no longer rely on its pointer.
/// </summary>
public static class LabPointerConfinementPolicy
{
    public const string InactiveDetail = "Pointer confinement is not active.";

    public static bool Contains(
        LabBounds canvas,
        double x,
        double y)
    {
        return double.IsFinite(x) &&
               double.IsFinite(y) &&
               x >= canvas.Left &&
               x <= canvas.Right &&
               y >= canvas.Top &&
               y <= canvas.Bottom;
    }

    /// <summary>
    /// A capture loss while the window still has focus is recovered by
    /// reacquiring capture. It is not, by itself, a confinement failure.
    /// </summary>
    public static bool CaptureLossIsFailure(bool windowFocused)
    {
        return !windowFocused;
    }

    public static bool ShouldReacquireCapture(bool windowFocused)
    {
        return windowFocused;
    }

    public static string DescribeOutside(
        LabBounds canvas,
        double x,
        double y)
    {
        return $"The OS pointer was seen outside the Lab canvas bounds at " +
               $"({x:R}, {y:R}); the canvas is {canvas.Width:R} x " +
               $"{canvas.Height:R}.";
    }
}
