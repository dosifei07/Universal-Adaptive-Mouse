namespace UAM.Application;

/// <summary>
/// Turns absolute pointer positions into relative deltas while the platform
/// periodically recentres the hidden OS pointer. A recentre echo is not
/// participant input: it is dropped and counted. Every other event produces
/// exactly one delta, so the drawn cursor depends only on accumulated relative
/// movement and never on the warp itself.
/// </summary>
public sealed class LabPointerDeltaTracker
{
    /// <summary>
    /// A warp echo is reported at the recentre point. X11 warps to whole
    /// physical pixels, and converting that position back to canvas coordinates
    /// can be off by roughly half a physical pixel on each axis (about 0.7
    /// logical pixels at 1x, more at a fractional render scale). A one-logical-
    /// pixel tolerance absorbs that rounding; the tighter 0.01 px value let a
    /// 1x-display echo through as a genuine sample.
    /// </summary>
    public const double RecenterTolerance = 1.0;

    private LabPoint? _last;
    private LabPoint? _pendingRecenter;

    /// <summary>Number of recentre echoes that were ignored.</summary>
    public int DroppedEventCount { get; private set; }

    /// <summary>Number of genuine relative samples emitted.</summary>
    public int SampleCount { get; private set; }

    public LabPoint? LastPosition => _last;

    /// <summary>
    /// Starts a fresh session. Passing a position treats it as the origin of
    /// the first relative movement.
    /// </summary>
    public void Reset(LabPoint? position = null)
    {
        ResetPosition(position);
        DroppedEventCount = 0;
        SampleCount = 0;
    }

    /// <summary>
    /// Forgets the previous position without losing the session's dropped and
    /// sample counts. Used when confinement is briefly released and reacquired.
    /// </summary>
    public void ResetPosition(LabPoint? position = null)
    {
        _last = position;
        _pendingRecenter = null;
    }

    /// <summary>
    /// Records a deliberate recentre performed before any pointer event, for
    /// example when a block starts. The resulting platform echo is dropped and
    /// the first real movement is measured from <paramref name="target"/>.
    /// </summary>
    public void MarkRecentre(LabPoint target)
    {
        _last = target;
        _pendingRecenter = target;
    }

    /// <summary>
    /// Reads one absolute pointer position. When <paramref name="recenterTo"/>
    /// is supplied, the caller must move the OS pointer there after this call.
    /// </summary>
    /// <returns>
    /// True when <paramref name="delta"/> is a genuine sample; false for the
    /// first event after a reset or for a recentre echo.
    /// </returns>
    public bool TryReadDelta(
        LabPoint position,
        LabPoint? recenterTo,
        out LabPoint delta,
        out LabPoint? recenterRequested)
    {
        if (!double.IsFinite(position.X) || !double.IsFinite(position.Y))
        {
            throw new ArgumentOutOfRangeException(
                nameof(position),
                "Pointer positions must be finite.");
        }

        delta = default;
        recenterRequested = null;

        if (_pendingRecenter is { } pending &&
            Distance(position, pending) <= RecenterTolerance)
        {
            _last = pending;
            _pendingRecenter = null;
            DroppedEventCount++;
            return false;
        }

        var emitted = false;

        if (_last is not { } previous)
        {
            _last = position;
        }
        else
        {
            delta = new LabPoint(
                position.X - previous.X,
                position.Y - previous.Y);
            _last = position;
            SampleCount++;
            emitted = true;
        }

        if (recenterTo is { } target)
        {
            // The next real event is measured from the recentre point, not from
            // the position the pointer occupied just before the warp.
            _last = target;
            _pendingRecenter = target;
            recenterRequested = target;
        }

        return emitted;
    }

    private static double Distance(LabPoint left, LabPoint right)
    {
        var dx = left.X - right.X;
        var dy = left.Y - right.Y;

        return Math.Sqrt(dx * dx + dy * dy);
    }
}
