namespace UAM.Input;

/// <summary>
/// What a host can do for passive monitoring. Passive monitoring only reads
/// movement: it never blocks, injects or changes input, so it needs no
/// Experimental Mode and no application boundary.
/// </summary>
public sealed record PassiveInputSourceStatus
{
    public required string Platform { get; init; }

    public required bool IsAvailable { get; init; }

    public required string Detail { get; init; }
}

/// <summary>
/// Chooses the read-only platform source for passive monitoring. The factory
/// checks the host once and reports honestly when no source exists; it never
/// pretends a transformation adapter is a monitoring source.
/// </summary>
public interface IPassiveMouseSourceFactory
{
    PassiveInputSourceStatus Status { get; }

    /// <summary>
    /// Creates a fresh source. Throws <see cref="InvalidOperationException"/>
    /// when <see cref="Status"/> says the host is not supported.
    /// </summary>
    IMouseInputSource Create();
}

/// <summary>
/// The factory for hosts with no passive source. It reports why instead of
/// silently recording nothing.
/// </summary>
public sealed class UnavailablePassiveMouseSourceFactory(
    string platform,
    string detail) : IPassiveMouseSourceFactory
{
    public PassiveInputSourceStatus Status { get; } = new()
    {
        Platform = platform,
        IsAvailable = false,
        Detail = detail
    };

    public IMouseInputSource Create()
    {
        throw new InvalidOperationException(Status.Detail);
    }
}
