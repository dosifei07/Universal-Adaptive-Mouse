using Avalonia;
using Avalonia.Media;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Controls;

/// <summary>
/// Draws the custom crosshair into an Avalonia drawing context. The same
/// renderer serves the Crosshair page preview and the Lab grid cursor, so the
/// preview always matches what the Lab draws.
/// </summary>
public static class CrosshairRenderer
{
    public static void Draw(
        DrawingContext context,
        Point center,
        CrosshairSettings? settings)
    {
        var crosshair = (settings ?? CrosshairSettings.Default).Normalize();

        var fill = ApplyOpacity(ParseColor(crosshair.Color, Colors.Lime),
            crosshair.Opacity);
        var outline = ApplyOpacity(ParseColor(crosshair.OutlineColor, Colors.Black),
            crosshair.Opacity);

        var fillBrush = new SolidColorBrush(fill);
        var outlineBrush = new SolidColorBrush(outline);

        var x = center.X + crosshair.OffsetX;
        var y = center.Y + crosshair.OffsetY;

        if (crosshair.Shape is CrosshairShape.Cross or CrosshairShape.CrossWithDot)
        {
            DrawCross(context, x, y, crosshair, fillBrush, outlineBrush);
        }

        if (crosshair.Shape is CrosshairShape.Dot or CrosshairShape.CrossWithDot)
        {
            DrawDot(context, x, y, crosshair, fillBrush, outlineBrush);
        }

        if (crosshair.Shape == CrosshairShape.Circle)
        {
            DrawCircle(context, x, y, crosshair, fill, outline);
        }
    }

    private static void DrawCross(
        DrawingContext context,
        double x,
        double y,
        CrosshairSettings settings,
        IBrush fill,
        IBrush outline)
    {
        var length = settings.Length;
        var gap = settings.Gap;
        var half = settings.Thickness / 2;

        var arms = new[]
        {
            new Rect(x - gap - length, y - half, length, settings.Thickness),
            new Rect(x + gap, y - half, length, settings.Thickness),
            new Rect(x - half, y - gap - length, settings.Thickness, length),
            new Rect(x - half, y + gap, settings.Thickness, length)
        };

        if (settings.OutlineThickness > 0)
        {
            var outlineWidth = settings.Thickness +
                                (2 * settings.OutlineThickness);

            foreach (var arm in arms)
            {
                var outlined = new Rect(
                    arm.Center.X - (arm.Width / 2) - settings.OutlineThickness,
                    arm.Center.Y - (arm.Height / 2) - settings.OutlineThickness,
                    arm.Width + (2 * settings.OutlineThickness),
                    arm.Height + (2 * settings.OutlineThickness));

                if (arm.Width >= arm.Height)
                {
                    outlined = new Rect(
                        arm.X - (outlineWidth - arm.Width) / 2,
                        arm.Y - settings.OutlineThickness,
                        arm.Width + (outlineWidth - arm.Width),
                        outlineWidth);
                }
                else
                {
                    outlined = new Rect(
                        arm.X - settings.OutlineThickness,
                        arm.Y - (outlineWidth - arm.Height) / 2,
                        outlineWidth,
                        arm.Height + (outlineWidth - arm.Height));
                }

                context.DrawRectangle(outline, null, outlined);
            }
        }

        foreach (var arm in arms)
        {
            context.DrawRectangle(fill, null, arm);
        }
    }

    private static void DrawDot(
        DrawingContext context,
        double x,
        double y,
        CrosshairSettings settings,
        IBrush fill,
        IBrush outline)
    {
        var radius = settings.DotSize / 2;

        if (settings.OutlineThickness > 0)
        {
            context.DrawEllipse(
                outline,
                null,
                new Point(x, y),
                radius + settings.OutlineThickness,
                radius + settings.OutlineThickness);
        }

        context.DrawEllipse(fill, null, new Point(x, y), radius, radius);
    }

    private static void DrawCircle(
        DrawingContext context,
        double x,
        double y,
        CrosshairSettings settings,
        Color fill,
        Color outline)
    {
        var radius = settings.Length;
        var center = new Point(x, y);

        if (settings.OutlineThickness > 0)
        {
            var outerPen = new Pen(
                new SolidColorBrush(outline),
                settings.Thickness + (2 * settings.OutlineThickness));

            context.DrawEllipse(null, outerPen, center, radius, radius);
        }

        var innerPen = new Pen(new SolidColorBrush(fill), settings.Thickness);

        context.DrawEllipse(null, innerPen, center, radius, radius);
    }

    private static Color ParseColor(string text, Color fallback)
    {
        return Color.TryParse(text, out var color) ? color : fallback;
    }

    private static Color ApplyOpacity(Color color, double opacityPercent)
    {
        var alpha = (byte)Math.Round(
            255 * Math.Clamp(opacityPercent, 0, 100) / 100.0);

        return Color.FromArgb(alpha, color.R, color.G, color.B);
    }
}
