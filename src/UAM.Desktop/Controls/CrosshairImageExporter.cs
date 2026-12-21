using Avalonia;
using Avalonia.Media.Imaging;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Controls;

/// <summary>
/// Renders the user's crosshair into a transparent PNG with the same renderer
/// that draws the crosshair page preview and the Lab grid cursor.
///
/// The canvas is square and centred on the crosshair origin (the point where
/// an external overlay places the image). The crosshair is drawn at the user's
/// offset from that origin, so placing the image at screen centre reproduces
/// the offset. One crosshair unit is one output pixel at scale 1.
/// </summary>
public sealed class CrosshairImageExporter : ICrosshairImageWriter
{
    public const double DefaultScale = 1;
    public const double MinimumScale = 1;
    public const double MaximumScale = 8;

    /// <summary>Transparent space around the crosshair, in crosshair units.</summary>
    public const double Margin = 4;

    public void WritePng(CrosshairSettings settings, string destinationPath)
    {
        SavePng(settings, destinationPath);
    }

    /// <summary>Writes the crosshair as a PNG file.</summary>
    public static void SavePng(
        CrosshairSettings? settings,
        string destinationPath,
        double scale = DefaultScale)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        using var bitmap = Render(settings, scale);
        bitmap.Save(destinationPath, new PngBitmapEncoderOptions());
    }

    /// <summary>
    /// The output pixel size for the normalized settings and scale. The size
    /// is odd so the centre pixel falls on the crosshair origin.
    /// </summary>
    public static PixelSize GetCanvasSize(
        CrosshairSettings? settings,
        double scale = DefaultScale)
    {
        var normalized = (settings ?? CrosshairSettings.Default).Normalize();
        var half = (int)Math.Ceiling(GetHalfExtent(normalized) * ClampScale(scale));

        return new PixelSize((2 * half) + 1, (2 * half) + 1);
    }

    /// <summary>
    /// Renders the crosshair onto a transparent square bitmap. The caller owns
    /// the bitmap and must dispose it.
    /// </summary>
    public static RenderTargetBitmap Render(
        CrosshairSettings? settings,
        double scale = DefaultScale)
    {
        var normalized = (settings ?? CrosshairSettings.Default).Normalize();
        var factor = ClampScale(scale);
        var size = GetCanvasSize(normalized, factor);

        // The DPI carries the scale, so drawing coordinates stay in crosshair
        // units and each unit maps to 'factor' output pixels.
        var bitmap = new RenderTargetBitmap(
            size,
            new Vector(96 * factor, 96 * factor));

        try
        {
            using (var context = bitmap.CreateDrawingContext(clear: true))
            {
                // Centre of the middle pixel, in drawing units.
                var center = ((size.Width - 1) / 2.0 + 0.5) / factor;
                CrosshairRenderer.Draw(
                    context,
                    new Point(center, center),
                    normalized);
            }

            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The distance from the crosshair origin to the nearest canvas edge, in
    /// crosshair units, including offsets, outline and margin.
    /// </summary>
    public static double GetHalfExtent(CrosshairSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var normalized = settings.Normalize();
        var shapeExtent = GetShapeExtent(normalized);
        var offset = Math.Max(
            Math.Abs(normalized.OffsetX),
            Math.Abs(normalized.OffsetY));

        return Math.Ceiling(offset + shapeExtent + Margin);
    }

    private static double ClampScale(double scale) =>
        double.IsFinite(scale)
            ? Math.Clamp(scale, MinimumScale, MaximumScale)
            : DefaultScale;

    private static double GetShapeExtent(CrosshairSettings settings)
    {
        var cross = Math.Max(
            settings.Gap + settings.Length + settings.OutlineThickness,
            (settings.Thickness / 2) + settings.OutlineThickness);
        var dot = (settings.DotSize / 2) + settings.OutlineThickness;
        var circle = settings.Length +
                     (settings.Thickness / 2) +
                     settings.OutlineThickness;

        return settings.Shape switch
        {
            CrosshairShape.Dot => dot,
            CrosshairShape.Circle => circle,
            CrosshairShape.CrossWithDot => Math.Max(cross, dot),
            _ => cross
        };
    }
}
