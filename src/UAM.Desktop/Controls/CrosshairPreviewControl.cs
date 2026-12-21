using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Controls;

/// <summary>
/// A live preview of the user's crosshair on a neutral dark background. It
/// draws only inside this control; it never overlays another application.
/// </summary>
public sealed class CrosshairPreviewControl : Control
{
    public static readonly StyledProperty<CrosshairSettings?> CrosshairProperty =
        AvaloniaProperty.Register<CrosshairPreviewControl, CrosshairSettings?>(
            nameof(Crosshair));

    static CrosshairPreviewControl()
    {
        AffectsRender<CrosshairPreviewControl>(CrosshairProperty);
    }

    public CrosshairSettings? Crosshair
    {
        get => GetValue(CrosshairProperty);
        set => SetValue(CrosshairProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var bounds = new Rect(Bounds.Size);

        context.DrawRectangle(
            new SolidColorBrush(Color.FromRgb(24, 27, 36)),
            null,
            bounds,
            8,
            8);

        // A soft target and grid make the crosshair easy to judge against a
        // game-like backdrop without pretending to be a game.
        var gridPen = new Pen(
            new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
            1);

        for (var x = 24.0; x < bounds.Width; x += 24)
        {
            context.DrawLine(gridPen, new Point(x, 0), new Point(x, bounds.Height));
        }

        for (var y = 24.0; y < bounds.Height; y += 24)
        {
            context.DrawLine(gridPen, new Point(0, y), new Point(bounds.Width, y));
        }

        var center = new Point(bounds.Width / 2, bounds.Height / 2);

        context.DrawEllipse(
            new SolidColorBrush(Color.FromArgb(60, 79, 70, 229)),
            null,
            center,
            28,
            28);

        CrosshairRenderer.Draw(context, center, Crosshair);
    }
}
