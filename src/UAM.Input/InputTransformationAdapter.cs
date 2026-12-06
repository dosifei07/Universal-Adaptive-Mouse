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
public sealed record InputTransformationRequest
{
    /// <summary>
    /// The only application the transformation may run in, as a process image
    /// name (for example "notepad.exe"). Mode matching is the adapter's job.
    /// </summary>
    public required string ApplicationBoundary { get; init; }

    /// <summary>Horizontal gain applied to each physical delta.</summary>
    public double HorizontalGain { get; init; } = 1.0;

    /// <summary>Vertical gain applied to each physical delta.</summary>
    public double VerticalGain { get; init; } = 1.0;

    /// <summary>True only when the user switched transformation on.</summary>
    public bool UserActivated { get; init; }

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
    }

    private static void ValidateGain(double gain, string name)
    {
        if (!double.IsFinite(gain) || gain <= 0 || gain > 10)
        {
            throw new ArgumentOutOfRangeException(
                name,
                "A transformation gain must be finite, greater than 0 and at " +
                "most 10.");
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

    /// <summary>False once the session stopped applying a transformation.</summary>
    bool IsActive { get; }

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
