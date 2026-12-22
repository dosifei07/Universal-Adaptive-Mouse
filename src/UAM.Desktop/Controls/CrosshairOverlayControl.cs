using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Controls;

/// <summary>
/// Draws only the crosshair, centred in its bounds, on a transparent
/// background. It is used inside the click-through overlay window.
/// </summary>
public sealed class CrosshairOverlayControl : Control
{
    public static readonly StyledProperty<CrosshairSettings?> CrosshairProperty =
        AvaloniaProperty.Register<CrosshairOverlayControl, CrosshairSettings?>(
            nameof(Crosshair));

    static CrosshairOverlayControl()
    {
        AffectsRender<CrosshairOverlayControl>(CrosshairProperty);
    }

    public CrosshairSettings? Crosshair
    {
        get => GetValue(CrosshairProperty);
        set => SetValue(CrosshairProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);

        CrosshairRenderer.Draw(context, center, Crosshair);
    }
}
