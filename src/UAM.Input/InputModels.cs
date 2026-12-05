namespace UAM.Input;

/// <summary>
/// The three input operating modes. They are ordered from least to most
/// invasive, and only <see cref="InputTransformation"/> is allowed to produce
/// modified movement.
/// </summary>
public enum InputOperatingMode
{
    /// <summary>
    /// Observe and record telemetry. Mouse behavior is never altered.
    /// </summary>
    PassiveMonitoring,

    /// <summary>
    /// Run controlled UAM Lab exercises and compare physical movement with
    /// the task target. Mouse behavior is never altered.
    /// </summary>
    ControlledCalibration,

    /// <summary>
    /// Future research only: optional, explicitly activated sensitivity
    /// transformation inside a declared application boundary. No driver or
    /// OS hook ships in this build.
    /// </summary>
    InputTransformation
}

/// <summary>
/// The coordinate convention a physical adapter reports. UAM's normalized
/// direction is counter-clockwise from screen right (0 = right, 90 = up), so a
/// Y-down source is inverted during normalization.
/// </summary>
public enum InputCoordinateSystem
{
    /// <summary>X right, Y up, pixels.</summary>
    CartesianUp,

    /// <summary>X right, Y down (the common desktop pointer convention).</summary>
    ScreenDown
}

/// <summary>Metadata an adapter can report about the physical device.</summary>
public sealed record InputDeviceInfo
{
    public required string DeviceId { get; init; }

    public string? Name { get; init; }

    public string? VendorId { get; init; }

    public string? ProductId { get; init; }

    /// <summary>Reported or configured dots-per-inch; null when unknown.</summary>
    public double? Dpi { get; init; }

    /// <summary>Reported polling rate; null when unknown.</summary>
    public double? PollingRateHz { get; init; }

    public InputCoordinateSystem CoordinateSystem { get; init; } =
        InputCoordinateSystem.ScreenDown;

    public static InputDeviceInfo Unknown { get; } = new()
    {
        DeviceId = "unknown"
    };

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(DeviceId))
        {
            throw new ArgumentException(
                "An input device needs a non-empty device id.",
                nameof(DeviceId));
        }

        if (Dpi is <= 0 or double.NaN or double.PositiveInfinity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Dpi),
                "Dots-per-inch must be a positive finite number when supplied.");
        }

        if (PollingRateHz is <= 0 or double.NaN or double.PositiveInfinity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(PollingRateHz),
                "Polling rate must be a positive finite number when supplied.");
        }
    }
}

/// <summary>
/// One raw sample from a physical mouse adapter. The input layer records what
/// the adapter reports; it does not read the OS or a game.
/// </summary>
public sealed record PhysicalMouseSample
{
    public required DateTime TimestampUtc { get; init; }

    public required double DeltaX { get; init; }

    public required double DeltaY { get; init; }

    public InputDeviceInfo Device { get; init; } = InputDeviceInfo.Unknown;

    /// <summary>Adapter-assigned sequence number; null when unavailable.</summary>
    public long? Sequence { get; init; }

    public void Validate()
    {
        if (TimestampUtc.Kind == DateTimeKind.Unspecified)
        {
            throw new ArgumentException(
                "Mouse sample timestamps must be explicit UTC or local time.",
                nameof(TimestampUtc));
        }

        if (!double.IsFinite(DeltaX) || !double.IsFinite(DeltaY))
        {
            throw new ArgumentOutOfRangeException(
                nameof(DeltaX),
                "Mouse deltas must be finite.");
        }
    }
}

/// <summary>
/// A normalized observation produced by the input layer. This is the only
/// shape the research and adaptive layers are allowed to consume; they never
/// receive a raw device sample.
/// </summary>
public sealed record NormalizedInputSample
{
    public required DateTime TimestampUtc { get; init; }

    /// <summary>Time since the previous sample; zero for the first sample.</summary>
    public required double DeltaSeconds { get; init; }

    /// <summary>Horizontal movement in UAM convention (positive right).</summary>
    public required double DeltaXPixels { get; init; }

    /// <summary>Vertical movement in UAM convention (positive up).</summary>
    public required double DeltaYPixels { get; init; }

    public required double DistancePixels { get; init; }

    /// <summary>Direction counter-clockwise from screen right, 0..360.</summary>
    public required double DirectionDegrees { get; init; }

    public required double SpeedPixelsPerSecond { get; init; }

    public required string DeviceId { get; init; }

    public long? Sequence { get; init; }

    /// <summary>The mode that produced this observation.</summary>
    public required InputOperatingMode Mode { get; init; }

    /// <summary>
    /// True only for a sample that an explicit transformation adapter actually
    /// changed. The passive and calibration modes always report false.
    /// </summary>
    public bool WasTransformed { get; init; }
}

/// <summary>
/// Aggregate movement telemetry. Every field is derived from normalized
/// samples; none of it is a claim about game sensitivity or hit performance.
/// </summary>
public sealed record InputTelemetrySnapshot
{
    public required int SampleCount { get; init; }

    public required double DurationSeconds { get; init; }

    public required double TotalPathPixels { get; init; }

    public required double NetDisplacementPixels { get; init; }

    public required double MeanSpeedPixelsPerSecond { get; init; }

    public required double PeakSpeedPixelsPerSecond { get; init; }

    /// <summary>
    /// Net displacement divided by path length, 0..1. A straight movement is
    /// close to 1; a back-and-forth movement is close to 0.
    /// </summary>
    public required double PathEfficiency { get; init; }

    /// <summary>
    /// Magnitude of the mean movement unit vector, 0..1. Unlike path
    /// efficiency this ignores how far each sample travelled.
    /// </summary>
    public required double DirectionConsistency { get; init; }

    /// <summary>
    /// 1 minus the mean absolute direction change divided by 180 degrees,
    /// clamped to 0..1. Higher values mean fewer sharp reversals.
    /// </summary>
    public required double Smoothness { get; init; }

    public required string DeviceId { get; init; }

    public required InputOperatingMode Mode { get; init; }

    public static InputTelemetrySnapshot Empty { get; } = new()
    {
        SampleCount = 0,
        DurationSeconds = 0,
        TotalPathPixels = 0,
        NetDisplacementPixels = 0,
        MeanSpeedPixelsPerSecond = 0,
        PeakSpeedPixelsPerSecond = 0,
        PathEfficiency = 0,
        DirectionConsistency = 0,
        Smoothness = 0,
        DeviceId = "unknown",
        Mode = InputOperatingMode.PassiveMonitoring
    };
}

/// <summary>
/// Receives normalized observations. This is the boundary the architecture
/// requires: the input layer writes here, and a future research/adaptive
/// consumer reads from it. The input layer has no reference to the engine.
/// </summary>
public interface IInputObservationSink
{
    ValueTask OnObservationAsync(
        NormalizedInputSample sample,
        CancellationToken cancellationToken = default);

    ValueTask OnTelemetryAsync(
        InputTelemetrySnapshot telemetry,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// A sink that keeps observations in memory. Useful for UAM Lab calibration
/// and tests; it does not persist or modify anything.
/// </summary>
public sealed class CollectingInputObservationSink : IInputObservationSink
{
    private readonly List<NormalizedInputSample> _samples = [];
    private InputTelemetrySnapshot? _telemetry;

    public IReadOnlyList<NormalizedInputSample> Samples => _samples;

    public InputTelemetrySnapshot? Telemetry => _telemetry;

    public ValueTask OnObservationAsync(
        NormalizedInputSample sample,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sample);
        _samples.Add(sample);
        return ValueTask.CompletedTask;
    }

    public ValueTask OnTelemetryAsync(
        InputTelemetrySnapshot telemetry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        _telemetry = telemetry;
        return ValueTask.CompletedTask;
    }
}
