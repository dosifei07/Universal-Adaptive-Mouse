using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// Applies frozen Lab gains to pointer input deltas. The gain for a sample is
/// chosen from the direction and speed of the input delta itself, never from
/// the target position: a real input layer cannot know where the target is.
///
/// Sub-pixel movement is carried into the next sample so applying a gain does
/// not systematically lose or create motion.
/// </summary>
public sealed class MotionGainTransform
{
    private readonly PerformanceAnalyzer _geometry;
    private double _carryX;
    private double _carryY;

    public MotionGainTransform(
        LabGainSet gains,
        PerformanceAnalyzer? geometry = null)
    {
        Gains = gains ?? throw new ArgumentNullException(nameof(gains));
        _geometry = geometry ?? new PerformanceAnalyzer();
    }

    public LabGainSet Gains { get; }

    /// <summary>
    /// Applies the configured gains to one relative input delta and returns the
    /// whole-pixel delta to draw. Fractional pixels are retained for the next
    /// call.
    /// </summary>
    public LabPoint Apply(double deltaX, double deltaY, double deltaTimeSeconds)
    {
        if (!double.IsFinite(deltaX) || !double.IsFinite(deltaY))
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaX),
                "Input deltas must be finite.");
        }

        if (!double.IsFinite(deltaTimeSeconds) || deltaTimeSeconds < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaTimeSeconds),
                "Elapsed time must be finite and non-negative.");
        }

        var distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);

        var direction = distance <= double.Epsilon
            ? 0
            : NormalizeDegrees(Math.Atan2(-deltaY, deltaX) * 180.0 / Math.PI);

        var speed = deltaTimeSeconds <= double.Epsilon
            ? 0
            : distance / deltaTimeSeconds;

        var sector = _geometry.GetDirectionSector(direction);
        var band = _geometry.GetSpeedBand(speed);

        var directional = Gains.DirectionalGains.TryGetValue(sector, out var d)
            ? d
            : 1.0;

        var speedGain = Gains.SpeedGains.TryGetValue(band, out var s)
            ? s
            : 1.0;

        var gain = Gains.GlobalGain * directional * speedGain;

        var gainedX = deltaX * gain + _carryX;
        var gainedY = deltaY * gain + _carryY;

        var output = new LabPoint(
            Math.Truncate(gainedX),
            Math.Truncate(gainedY));

        _carryX = gainedX - output.X;
        _carryY = gainedY - output.Y;

        return output;
    }

    /// <summary>Drops any retained sub-pixel remainder between blocks.</summary>
    public void Reset()
    {
        _carryX = 0;
        _carryY = 0;
    }

    private static double NormalizeDegrees(double degrees)
    {
        var normalized = degrees % 360.0;

        if (normalized < 0)
        {
            normalized += 360.0;
        }

        return normalized;
    }
}
