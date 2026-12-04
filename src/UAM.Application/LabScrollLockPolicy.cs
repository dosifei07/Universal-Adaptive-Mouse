namespace UAM.Application;

/// <summary>Keys that scroll the page while the Lab page has focus.</summary>
public enum LabScrollKey
{
    Up,
    Down,
    PageUp,
    PageDown,
    Home,
    End,
    Space,

    /// <summary>A key that does not scroll the page.</summary>
    Other
}

/// <summary>
/// While a block runs, the page must not move under the canvas: the hidden OS
/// pointer is recentred in canvas coordinates, and scrolling would move those
/// coordinates away from the pointer while capture still routes events to the
/// canvas. Scrolling returns as soon as the block ends or the window loses
/// focus, because both release pointer confinement.
/// </summary>
public static class LabScrollLockPolicy
{
    public static bool ShouldSwallowWheel(bool isScrollLocked)
    {
        return isScrollLocked;
    }

    public static bool ShouldSwallowScrollKey(
        bool isScrollLocked,
        LabScrollKey key)
    {
        return isScrollLocked && IsScrollKey(key);
    }

    /// <summary>True for the keys that move a vertical scroll viewer.</summary>
    public static bool IsScrollKey(LabScrollKey key)
    {
        return key is LabScrollKey.Up
            or LabScrollKey.Down
            or LabScrollKey.PageUp
            or LabScrollKey.PageDown
            or LabScrollKey.Home
            or LabScrollKey.End
            or LabScrollKey.Space;
    }
}
