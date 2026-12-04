namespace UAM.Application;

/// <summary>
/// Whether the canvas is actually confining the OS pointer, and why it is not.
/// A block may only be tagged when a confinement that was running has ended, or
/// when the platform refused to start one. A canvas that ends confinement it
/// never started — because it is not in the visual tree yet, or because the page
/// was rebuilt after navigation and its old canvas still receives the page's
/// session — cleans up without reporting a failure.
/// </summary>
public sealed class LabPointerConfinementState
{
    public const string InactiveDetail = "Pointer confinement is not active.";

    /// <summary>True while the OS pointer is hidden and recentred.</summary>
    public bool IsActive { get; private set; }

    /// <summary>The current detail, or the reason the last confinement ended.</summary>
    public string Detail { get; private set; } = InactiveDetail;

    /// <summary>
    /// Records that confinement started. Only from here can an end report a
    /// failure for a running block.
    /// </summary>
    public void Started(string detail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);

        IsActive = true;
        Detail = detail.Trim();
    }

    /// <summary>
    /// Records that confinement could not start. The block is still tagged:
    /// this is the platform refusing to confine, not an end of nothing.
    /// </summary>
    public void Refused(string detail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);

        IsActive = false;
        Detail = detail.Trim();
    }

    /// <summary>
    /// Ends confinement and says whether it was running. Ending confinement that
    /// never started is not a failure, so the caller must not tag a block for
    /// it, however late the call arrives.
    /// </summary>
    /// <returns>True when confinement was active at the moment it ended.</returns>
    public bool End(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var wasActive = IsActive;

        IsActive = false;
        Detail = reason.Trim();

        return wasActive;
    }
}
