namespace UAM.Input;

public sealed record InputNormalizationOptions
{
    /// <summary>
    /// Multiplier from adapter counts to logical pixels. The default records
    /// adapter units as pixels; it is not a DPI conversion.
    /// </summary>
    public double PixelsPerCount { get; init; } = 1.0;

    /// <summary>
    /// Force Y inversion regardless of the device's coordinate system. Null
    /// means use <see cref="InputDeviceInfo.CoordinateSystem"/>.
    /// </summary>
    public bool? InvertY { get; init; }

    public void Validate()
    {
        if (!double.IsFinite(PixelsPerCount) || PixelsPerCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(PixelsPerCount),
                "Pixels-per-count must be a positive finite number.");
        }
    }
}

/// <summary>
/// Converts raw adapter samples into UAM's normalized observation shape:
/// explicit UTC timestamps, pixels, CCW-from-right direction and pixels per
/// second. It performs no smoothing, acceleration or transformation.
/// </summary>
public sealed class InputNormalizer
{
    private readonly InputNormalizationOptions _options;
    private PhysicalMouseSample? _previous;

    public InputNormalizer(InputNormalizationOptions? options = null)
    {
        _options = options ?? new InputNormalizationOptions();
        _options.Validate();
    }

    public NormalizedInputSample Normalize(
        PhysicalMouseSample sample,
        InputOperatingMode mode)
    {
        ArgumentNullException.ThrowIfNull(sample);
        sample.Validate();

        var timestamp = sample.TimestampUtc.Kind == DateTimeKind.Local
            ? sample.TimestampUtc.ToUniversalTime()
            : sample.TimestampUtc;

        var invertY = _options.InvertY ??
            sample.Device.CoordinateSystem == InputCoordinateSystem.ScreenDown;

        var deltaX = sample.DeltaX * _options.PixelsPerCount;
        var deltaY = sample.DeltaY * _options.PixelsPerCount * (invertY ? -1 : 1);

        var deltaSeconds = _previous is null
            ? 0
            : Math.Max(
                0,
                (timestamp - NormalizeToUtc(_previous.TimestampUtc))
                    .TotalSeconds);

        // Non-positive intervals cannot yield a meaningful speed. Keep the
        // sample but report zero speed rather than infinity or a fabricated
        // duration.
        var distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
        var speed = deltaSeconds > 0 ? distance / deltaSeconds : 0;
        var direction = distance > 0
            ? NormalizeDegrees(Math.Atan2(deltaY, deltaX) * 180 / Math.PI)
            : 0;

        _previous = sample;

        return new NormalizedInputSample
        {
            TimestampUtc = timestamp,
            DeltaSeconds = deltaSeconds,
            DeltaXPixels = deltaX,
            DeltaYPixels = deltaY,
            DistancePixels = distance,
            DirectionDegrees = direction,
            SpeedPixelsPerSecond = speed,
            DeviceId = sample.Device.DeviceId,
            Sequence = sample.Sequence,
            Mode = mode,
            WasTransformed = false
        };
    }

    private static DateTime NormalizeToUtc(DateTime value)
    {
        return value.Kind == DateTimeKind.Local
            ? value.ToUniversalTime()
            : value;
    }

    internal static double NormalizeDegrees(double degrees)
    {
        var normalized = degrees % 360;
        return normalized < 0 ? normalized + 360 : normalized;
    }
}
