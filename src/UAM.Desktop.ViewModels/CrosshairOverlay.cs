namespace UAM.Desktop.ViewModels;

/// <summary>
/// Owns the optional always-on-top crosshair overlay window. It draws only the
/// current crosshair on a transparent, click-through window over the primary
/// screen. It never captures the screen or changes input.
/// </summary>
public interface ICrosshairOverlay : IDisposable
{
    /// <summary>True when this host can show a click-through overlay.</summary>
    bool IsSupported { get; }

    /// <summary>Why the overlay is unavailable, or null when it is supported.</summary>
    string? UnsupportedReason { get; }

    /// <summary>True while the overlay window is shown.</summary>
    bool IsVisible { get; }

    /// <summary>
    /// Raised when the overlay window closes without Hide being called, for
    /// example when the user closes it or click-through fails after showing.
    /// </summary>
    event EventHandler? VisibilityChanged;

    /// <summary>The last show or click-through error, or null.</summary>
    string? LastError { get; }

    /// <summary>
    /// Shows the overlay with the given crosshair. Returns false and a plain
    /// reason when the overlay cannot be made click-through, because a window
    /// that blocks the whole screen is never acceptable.
    /// </summary>
    bool TryShow(CrosshairSettings settings, out string? error);

    /// <summary>Updates the crosshair of the shown overlay.</summary>
    void Update(CrosshairSettings settings);

    /// <summary>Closes the overlay window if it is shown.</summary>
    void Hide();
}
