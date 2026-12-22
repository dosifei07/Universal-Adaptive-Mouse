using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Controls;

/// <summary>
/// Draws only the crosshair on a transparent background inside the
/// click-through overlay window. In centred mode the crosshair is at the
/// middle of the monitor; in follow-cursor mode it is drawn at the pointer
/// position reported by the host, and nothing is drawn while the pointer is
/// on another monitor.
/// </summary>
public sealed class CrosshairOverlayControl : Control
{
    public static readonly StyledProperty<CrosshairSettings?> CrosshairProperty =
        AvaloniaProperty.Register<CrosshairOverlayControl, CrosshairSettings?>(
            nameof(Crosshair));

    public static readonly StyledProperty<bool> FollowCursorProperty =
        AvaloniaProperty.Register<CrosshairOverlayControl, bool>(
            nameof(FollowCursor));

    public static readonly StyledProperty<Point?> CursorPositionProperty =
        AvaloniaProperty.Register<CrosshairOverlayControl, Point?>(
            nameof(CursorPosition));

    static CrosshairOverlayControl()
    {
        AffectsRender<CrosshairOverlayControl>(
            CrosshairProperty,
            FollowCursorProperty,
            CursorPositionProperty);
    }

    public CrosshairSettings? Crosshair
    {
        get => GetValue(CrosshairProperty);
        set => SetValue(CrosshairProperty, value);
    }

    /// <summary>True when the crosshair follows the pointer instead of the centre.</summary>
    public bool FollowCursor
    {
        get => GetValue(FollowCursorProperty);
        set => SetValue(FollowCursorProperty, value);
    }

    /// <summary>
    /// Pointer position relative to the overlay window, in DIPs. Null means
    /// the pointer is not on the chosen monitor, so nothing is drawn in
    /// follow-cursor mode.
    /// </summary>
    public Point? CursorPosition
    {
        get => GetValue(CursorPositionProperty);
        set => SetValue(CursorPositionProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        Point center;

        if (FollowCursor)
        {
            if (CursorPosition is not { } cursor)
            {
                return;
            }

            center = new Point(
                Math.Clamp(cursor.X, 0, Bounds.Width),
                Math.Clamp(cursor.Y, 0, Bounds.Height));
        }
        else
        {
            center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        }

        CrosshairRenderer.Draw(context, center, Crosshair);
    }
}
