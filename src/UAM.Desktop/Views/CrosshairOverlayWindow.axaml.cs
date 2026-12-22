using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Views;

/// <summary>
/// The always-on-top, transparent overlay window. It covers one chosen
/// monitor, draws the current crosshair at its centre or at the pointer and
/// is made click-through by the platform helper before it is used. A window
/// that cannot be made click-through is closed at once.
/// </summary>
public partial class CrosshairOverlayWindow : Window
{
    private PixelRect _monitorBounds;
    private double _monitorScale = 1.0;
    private bool _hasMonitor;

    public CrosshairOverlayWindow()
    {
        InitializeComponent();
    }

    public CrosshairSettings? Crosshair
    {
        get => OverlayControl.Crosshair;
        set => OverlayControl.Crosshair = value;
    }

    /// <summary>True when the crosshair follows the pointer.</summary>
    public bool FollowCursor
    {
        get => OverlayControl.FollowCursor;
        set => OverlayControl.FollowCursor = value;
    }

    /// <summary>Pointer position relative to the overlay window, in DIPs.</summary>
    public Point? CursorPosition
    {
        get => OverlayControl.CursorPosition;
        set => OverlayControl.CursorPosition = value;
    }

    /// <summary>Stretches the window over the primary screen, in DIPs.</summary>
    public void FitToPrimaryScreen()
    {
        FitToMonitor(null, out _);
    }

    /// <summary>
    /// Stretches the window over the monitor at <paramref name="monitorIndex"/>
    /// in <see cref="Window.Screens"/> order. A null or unknown index uses the
    /// primary monitor, and an unknown index sets a plain note saying so.
    /// </summary>
    public void FitToMonitor(int? monitorIndex, out string? note)
    {
        note = null;
        var screens = Screens.All;

        if (screens.Count == 0)
        {
            _hasMonitor = false;
            return;
        }

        Screen? screen = null;

        if (monitorIndex is { } index && index >= 0)
        {
            if (index < screens.Count)
            {
                screen = screens[index];
            }
            else
            {
                note =
                    $"Saved monitor {index + 1} is not connected; the overlay " +
                    "is on the primary monitor instead.";
            }
        }

        screen ??= Screens.Primary ?? screens[0];

        var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;

        _monitorBounds = screen.Bounds;
        _monitorScale = scale;
        _hasMonitor = true;

        Position = screen.Bounds.Position;
        Width = screen.Bounds.Width / scale;
        Height = screen.Bounds.Height / scale;
    }

    /// <summary>
    /// Converts an OS pointer position (physical screen pixels) into a point
    /// relative to this overlay window in DIPs. Returns false when the pointer
    /// is outside the chosen monitor, so follow-cursor mode draws nothing
    /// there.
    /// </summary>
    public bool TryGetCursorPoint(int screenX, int screenY, out Point point)
    {
        point = default;

        if (!_hasMonitor)
        {
            return false;
        }

        var x = (screenX - _monitorBounds.X) / _monitorScale;
        var y = (screenY - _monitorBounds.Y) / _monitorScale;
        var width = _monitorBounds.Width / _monitorScale;
        var height = _monitorBounds.Height / _monitorScale;

        if (x < 0 || y < 0 || x > width || y > height)
        {
            return false;
        }

        point = new Point(x, y);
        return true;
    }
}
