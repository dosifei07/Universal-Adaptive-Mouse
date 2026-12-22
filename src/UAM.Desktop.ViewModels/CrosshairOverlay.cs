using System.Text.Json.Serialization;

namespace UAM.Desktop.ViewModels;

/// <summary>Where the overlay draws the crosshair on the chosen monitor.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CrosshairOverlayMode
{
    /// <summary>The crosshair stays in the middle of the chosen monitor.</summary>
    Center,

    /// <summary>The crosshair follows the OS pointer while it is on the chosen monitor.</summary>
    FollowCursor
}

/// <summary>
/// The saved placement of the crosshair overlay: which monitor it covers and
/// whether the crosshair is centred or follows the pointer. Placement is
/// presentation only; the overlay stays click-through and never moves the
/// pointer or changes input.
/// </summary>
public sealed record CrosshairOverlayPlacement
{
    public CrosshairOverlayMode Mode { get; init; } = CrosshairOverlayMode.Center;

    /// <summary>
    /// Zero-based index into the host's monitor list, or null for the primary
    /// monitor. An index that no longer exists falls back to the primary
    /// monitor, so unplugging a screen never hides the overlay.
    /// </summary>
    public int? MonitorIndex { get; init; }

    public static CrosshairOverlayPlacement Default => new();

    public CrosshairOverlayPlacement Normalize() => this with
    {
        Mode = Enum.IsDefined(Mode) ? Mode : CrosshairOverlayMode.Center,
        MonitorIndex = MonitorIndex is { } index && index >= 0
            ? Math.Min(index, 63)
            : null
    };
}

/// <summary>One monitor the overlay can cover, as reported by the host.</summary>
public sealed record CrosshairMonitorInfo(int Index, string Label, bool IsPrimary);

/// <summary>
/// Owns the optional always-on-top crosshair overlay window. It draws only the
/// current crosshair on a transparent, click-through window over one chosen
/// monitor, centred or following the pointer. It never captures the screen or
/// changes input.
/// </summary>
public interface ICrosshairOverlay : IDisposable
{
    /// <summary>True when this host can show a click-through overlay.</summary>
    bool IsSupported { get; }

    /// <summary>Why the overlay is unavailable, or null when it is supported.</summary>
    string? UnsupportedReason { get; }

    /// <summary>
    /// The monitors the host can place the overlay on, in the host's order.
    /// Empty when the host cannot list screens yet; the page then offers the
    /// primary monitor only.
    /// </summary>
    IReadOnlyList<CrosshairMonitorInfo> Monitors { get; }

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
    /// Shows the overlay with the given crosshair and placement. Returns false
    /// and a plain reason when the overlay cannot be made click-through,
    /// because a window that blocks the whole screen is never acceptable. A
    /// monitor index that no longer exists falls back to the primary monitor
    /// and is reported through <see cref="PlacementNote"/>.
    /// </summary>
    bool TryShow(
        CrosshairSettings settings,
        CrosshairOverlayPlacement placement,
        out string? error);

    /// <summary>
    /// Updates the crosshair and placement of the shown overlay. Changing the
    /// monitor moves the overlay; changing the mode starts or stops following
    /// the pointer.
    /// </summary>
    void Update(CrosshairSettings settings, CrosshairOverlayPlacement placement);

    /// <summary>
    /// A plain note about the placement actually used, for example after a
    /// saved monitor was unplugged and the overlay fell back to the primary
    /// monitor. Null when the requested placement was used.
    /// </summary>
    string? PlacementNote { get; }

    /// <summary>Closes the overlay window if it is shown.</summary>
    void Hide();
}
