namespace UAM.Application;

/// <summary>
/// The platform can deliver a pointer position that was measured before a
/// recentre warp took effect, typically the first event after the window is
/// activated again. Judging that stale position against the canvas bounds
/// would report an escape that never happened. The gate therefore ignores one
/// out-of-bounds position after each recentre; the next one is a real escape
/// and still tags the session.
/// </summary>
public sealed class LabPointerRecentreGate
{
    private bool _isArmed;

    /// <summary>True until the first position after a recentre is read.</summary>
    public bool IsArmed => _isArmed;

    /// <summary>
    /// Records that the pointer was just recentred. The next position is the
    /// one that may predate the warp.
    /// </summary>
    public void Arm()
    {
        _isArmed = true;
    }

    /// <summary>
    /// Decides whether a position observed while confinement is active may be
    /// evaluated against the canvas bounds. An inside position always may be;
    /// the single out-of-bounds position that follows a recentre may not.
    /// </summary>
    public bool AllowsBoundsEvaluation(bool isInsideCanvas)
    {
        if (!_isArmed)
        {
            return true;
        }

        _isArmed = false;

        return isInsideCanvas;
    }

    /// <summary>Forgets an armed gate, for example when confinement ends.</summary>
    public void Reset()
    {
        _isArmed = false;
    }
}
