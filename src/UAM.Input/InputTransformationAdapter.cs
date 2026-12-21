namespace UAM.Input;

/// <summary>
/// What a platform adapter can currently do. A caller must read this before it
/// offers transformation to the user: no OS hook, driver or virtual device is
/// part of the platform-neutral layer.
/// </summary>
public sealed record InputTransformationStatus
{
    /// <summary>The platform the adapter was built for, e.g. "windows".</summary>
    public required string Platform { get; init; }

    /// <summary>True only when the adapter can actually apply a transformation.</summary>
    public required bool IsAvailable { get; init; }

    /// <summary>
    /// Human-readable reason, always non-empty. When the adapter is available
    /// it states what the transformation can and cannot affect.
    /// </summary>
    public required string Detail { get; init; }
}

/// <summary>
/// An explicit request to transform physical mouse movement. The application
/// boundary is required: a transformation that applies everywhere is refused,
/// and nothing about a request overrides the mode policy.
/// </summary>
/// <summary>
/// A snapshot of a running transformation for a live status readout. The
/// values change on the hook thread, so a caller that shows them should read a
/// new snapshot instead of caching one.
/// </summary>
public sealed record InputTransformationDiagnostics
{
    /// <summary>True when the foreground application is the boundary process.</summary>
    public required bool BoundaryMatched { get; init; }

    /// <summary>The gain model the session applies, for the status readout.</summary>
    public required string GainModeDescription { get; init; }

    /// <summary>True while a panic bypass passes physical movement through.</summary>
    public required bool IsBypassed { get; init; }

    /// <summary>The panic hotkey text, or null when no hotkey is registered.</summary>
    public string? PanicHotkey { get; init; }

    public required long TransformedEvents { get; init; }

    public required long PassedThroughEvents { get; init; }
}

public sealed record InputTransformationRequest
{
    /// <summary>The display name of the per-axis gain model.</summary>
    public const string SimpleGainModeDescription =
        "Simple X/Y (horizontal and vertical gain)";

    /// <summary>The display name of the eight-direction gain model.</summary>
    public const string EightSectorGainModeDescription =
        "8-Sector (eight direction gains, blended by movement angle)";

    /// <summary>
    /// The only application the transformation may run in, as a process image
    /// name (for example "notepad.exe"). Mode matching is the adapter's job.
    /// </summary>
    public required string ApplicationBoundary { get; init; }

    /// <summary>Horizontal gain applied to each physical delta.</summary>
    public double HorizontalGain { get; init; } = 1.0;

    /// <summary>Vertical gain applied to each physical delta.</summary>
    public double VerticalGain { get; init; } = 1.0;

    /// <summary>Which gain model to apply. The default is the two-axis one.</summary>
    public InputGainMode GainMode { get; init; } = InputGainMode.Simple;

    /// <summary>
    /// The eight sector gains for <see cref="InputGainMode.EightSector"/>,
    /// index 0 right and rising counter-clockwise. Ignored otherwise.
    /// </summary>
    public IReadOnlyList<double>? SectorGains { get; init; }

    /// <summary>True only when the user switched transformation on.</summary>
    public bool UserActivated { get; init; }

    /// <summary>
    /// Optional aggregate receiver for an opted-in run summary. It is null
    /// unless the user turned on summary capture for this run; with no
    /// observer the hook path does no extra work and stores nothing.
    /// </summary>
    public ITransformationRunObserver? RunObserver { get; init; }

    /// <summary>
    /// Optional receiver for physical trigger pulls used by the experimental
    /// game feedback capture. It is null unless the user opted in for this
    /// run, so the hook path does no extra work otherwise.
    /// </summary>
    public IGameFeedbackTriggerObserver? GameFeedbackObserver { get; init; }

    public string GainModeDescription => GainMode == InputGainMode.EightSector
        ? EightSectorGainModeDescription
        : SimpleGainModeDescription;

    /// <summary>True when no gain in this request can change a movement.</summary>
    public bool IsIdentity => GainMode == InputGainMode.EightSector
        ? SectorGainsAsProfile().IsIdentity
        : HorizontalGain == 1.0 && VerticalGain == 1.0;

    /// <summary>The request as a sector profile; throws when the gains are invalid.</summary>
    public SectorGainProfile SectorGainsAsProfile()
    {
        var profile = new SectorGainProfile
        {
            SectorGains = SectorGains ?? []
        };

        profile.Validate();
        return profile;
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ApplicationBoundary))
        {
            throw new ArgumentException(
                "A transformation needs a named application boundary; a " +
                "transformation that applies everywhere is not permitted.",
                nameof(ApplicationBoundary));
        }

        ValidateGain(HorizontalGain, nameof(HorizontalGain));
        ValidateGain(VerticalGain, nameof(VerticalGain));

        if (GainMode == InputGainMode.EightSector)
        {
            // Throws when a sector is missing or out of range.
            SectorGainsAsProfile();
        }
    }

    private static void ValidateGain(double gain, string name)
    {
        if (!TransformationGainLimits.IsAccepted(gain))
        {
            throw new ArgumentOutOfRangeException(
                name,
                "A transformation gain must be finite, greater than 0 and at " +
                $"most {TransformationGainLimits.Maximum:0.##}.");
        }
    }
}

/// <summary>
/// A running transformation. Disposing it must stop modifying input; an
/// adapter never leaves the hook or device behind.
/// </summary>
public interface IInputTransformationSession : IAsyncDisposable
{
    /// <summary>The application boundary the session was started with.</summary>
    string ApplicationBoundary { get; }

    string Platform { get; }

    double HorizontalGain { get; }

    double VerticalGain { get; }

    /// <summary>A snapshot for the live status readout.</summary>
    InputTransformationDiagnostics Diagnostics { get; }

    /// <summary>False once the session stopped applying a transformation.</summary>
    bool IsActive { get; }

    /// <summary>
    /// Instant restore: physical movement passes through unscaled (1.0x) until
    /// <see cref="Resume"/> is called. The hook stays installed, so a panic
    /// needs no restart and the pointer never stops moving.
    /// </summary>
    void Panic();

    /// <summary>Ends a panic bypass and applies the gains again.</summary>
    void Resume();

    /// <summary>Physical movements that were replaced by a scaled movement.</summary>
    long TransformedEvents { get; }

    /// <summary>Observed movements the session left untouched.</summary>
    long PassedThroughEvents { get; }
}

/// <summary>
/// The OS boundary for input transformation. Implementations live in a
/// platform project; this interface carries no platform types so the layout
/// below it stays portable.
/// </summary>
public interface IInputTransformationAdapter
{
    InputTransformationStatus Status { get; }

    /// <summary>
    /// Starts a session after validating the request. Throws
    /// <see cref="InputTransformationUnavailableException"/> when the platform
    /// cannot transform.
    /// </summary>
    Task<IInputTransformationSession> StartAsync(
        InputTransformationRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>Thrown when a requested transformation cannot run on this host.</summary>
public sealed class InputTransformationUnavailableException : InvalidOperationException
{
    public InputTransformationUnavailableException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// The adapter for a host with no transformation support. It reports why and
/// refuses to start, so a caller cannot mistake absence for silence.
/// </summary>
public sealed class UnavailableInputTransformationAdapter(
    string platform,
    string detail) : IInputTransformationAdapter
{
    public InputTransformationStatus Status { get; } = new()
    {
        Platform = platform,
        IsAvailable = false,
        Detail = detail
    };

    public Task<IInputTransformationSession> StartAsync(
        InputTransformationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        return Task.FromException<IInputTransformationSession>(
            new InputTransformationUnavailableException(Status.Detail));
    }
}
