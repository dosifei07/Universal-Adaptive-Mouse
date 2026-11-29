using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// Applies frozen Lab gains to pointer input deltas.
///
/// Protocol section 5: the direction and speed used to select a gain are
/// computed over a trailing window of input of length W, not from a single
/// delta. Single integer-pixel deltas at high polling rates quantize direction
/// and speed too coarsely to choose a sector or band reliably. Direction comes
/// from the net displacement in the window; speed is the path length travelled
/// in the window divided by the window span. Neither ever reads the target.
///
/// Sub-pixel movement is carried into the next sample so applying a gain does
/// not systematically lose or create motion.
/// </summary>
public sealed class MotionGainTransform
{
    /// <summary>
    /// Proposed gain-selection window from protocol section 5. The value is
    /// recorded with the session and is not tuned after data collection.
    /// </summary>
    public const double DefaultWindowMilliseconds = 40.0;

    private readonly PerformanceAnalyzer _geometry;
    private readonly List<WindowSample> _samples = [];
    private double _elapsedSeconds;
    private double _carryX;
    private double _carryY;

    public MotionGainTransform(
        LabGainSet gains,
        PerformanceAnalyzer? geometry = null,
        double windowMilliseconds = DefaultWindowMilliseconds)
    {
        Gains = gains ?? throw new ArgumentNullException(nameof(gains));

        if (!double.IsFinite(windowMilliseconds) || windowMilliseconds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(windowMilliseconds),
                "The gain-selection window must be finite and positive.");
        }

        _geometry = geometry ?? new PerformanceAnalyzer();
        WindowMilliseconds = windowMilliseconds;
    }

    public LabGainSet Gains { get; }

    public double WindowMilliseconds { get; }

    /// <summary>
    /// Applies the configured gains to one relative input delta and returns the
    /// whole-pixel delta to draw. The gain is chosen from the trailing window
    /// ending at this delta, then applied to this delta. Fractional pixels are
    /// retained for the next call.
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

        var start = _elapsedSeconds;
        _elapsedSeconds += deltaTimeSeconds;

        _samples.Add(new WindowSample(
            start,
            _elapsedSeconds,
            deltaX,
            deltaY));

        var windowSeconds = WindowMilliseconds / 1000.0;
        var cutoff = _elapsedSeconds - windowSeconds;

        // Discard whole samples that ended before the trailing window starts.
        var expired = 0;

        while (expired < _samples.Count - 1 && _samples[expired].End <= cutoff)
        {
            expired++;
        }

        if (expired > 0)
        {
            _samples.RemoveRange(0, expired);
        }

        var netX = 0.0;
        var netY = 0.0;
        var pathLength = 0.0;

        foreach (var sample in _samples)
        {
            netX += sample.DeltaX;
            netY += sample.DeltaY;
            pathLength += Math.Sqrt(
                sample.DeltaX * sample.DeltaX +
                sample.DeltaY * sample.DeltaY);
        }

        var netDistance = Math.Sqrt(netX * netX + netY * netY);

        var direction = netDistance <= double.Epsilon
            ? 0
            : NormalizeDegrees(Math.Atan2(-netY, netX) * 180.0 / Math.PI);

        // The window span is clipped to W even when the oldest retained sample
        // started earlier, so a long gap cannot dilute the speed estimate.
        var windowStart = Math.Max(cutoff, _samples[0].Start);
        var span = _elapsedSeconds - windowStart;

        var speed = span <= double.Epsilon
            ? 0
            : pathLength / span;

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

    /// <summary>Drops window history and any retained sub-pixel remainder between blocks.</summary>
    public void Reset()
    {
        _samples.Clear();
        _elapsedSeconds = 0;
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

    private readonly record struct WindowSample(
        double Start,
        double End,
        double DeltaX,
        double DeltaY);
}
