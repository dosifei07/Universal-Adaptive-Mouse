namespace UAM.Application;

/// <summary>
/// A rectangle in one coordinate space. Lab targets are generated in the
/// protocol arena's pixel space and drawn in the canvas's local pixel space;
/// keeping the bounds explicit makes it clear which space a value belongs to.
/// </summary>
public readonly record struct LabBounds(
    double Left,
    double Top,
    double Width,
    double Height)
{
    public double Right => Left + Width;

    public double Bottom => Top + Height;

    public static LabBounds FromSize(double width, double height) =>
        new(0, 0, width, height);

    /// <summary>Clamps a point to this rectangle, inclusive of its edges.</summary>
    public LabPoint Clamp(LabPoint point) =>
        new(
            Math.Clamp(point.X, Left, Right),
            Math.Clamp(point.Y, Top, Bottom));
}

/// <summary>
/// Maps protocol-arena target coordinates onto the Lab canvas and supplies the
/// clamp bounds for the drawn cursor.
///
/// The mapping depends only on the arena and canvas sizes. The canvas origin is
/// always its own local (0, 0); where the canvas sits in the page, and therefore
/// whether the page has been scrolled or resized, is deliberately not an input.
/// Target circles are mapped with a uniform scale and centred offset, so a
/// target that is fully inside the source arena stays fully inside the canvas.
/// </summary>
public sealed class LabCanvasMapping
{
    public const double DefaultArenaWidth = 1280;

    public const double DefaultArenaHeight = 720;

    public LabCanvasMapping(
        LabBounds arena,
        double canvasWidth,
        double canvasHeight)
    {
        if (!IsFinitePositive(arena.Width) || !IsFinitePositive(arena.Height) ||
            !double.IsFinite(arena.Left) || !double.IsFinite(arena.Top))
        {
            throw new ArgumentOutOfRangeException(
                nameof(arena),
                "The source arena must be finite and positive.");
        }

        if (!IsFinitePositive(canvasWidth) || !IsFinitePositive(canvasHeight))
        {
            throw new ArgumentOutOfRangeException(
                nameof(canvasWidth),
                "The canvas must be finite and positive.");
        }

        Arena = arena;
        Canvas = LabBounds.FromSize(canvasWidth, canvasHeight);
        Scale = Math.Min(
            canvasWidth / arena.Width,
            canvasHeight / arena.Height);

        // Letterbox the whole arena instead of stretching it, so target circles
        // stay circles and the source-to-canvas transform is uniform.
        OffsetX = (canvasWidth - arena.Width * Scale) / 2.0 - arena.Left * Scale;
        OffsetY = (canvasHeight - arena.Height * Scale) / 2.0 - arena.Top * Scale;
    }

    /// <summary>The protocol arena in generated-target pixels.</summary>
    public LabBounds Arena { get; }

    /// <summary>The canvas-local drawable area, shared with the cursor clamp.</summary>
    public LabBounds Canvas { get; }

    public double Scale { get; }

    public double OffsetX { get; }

    public double OffsetY { get; }

    public LabPoint MapTarget(LabPoint target) =>
        new(
            OffsetX + target.X * Scale,
            OffsetY + target.Y * Scale);

    public LabTarget MapTarget(LabTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        var center = MapTarget(new LabPoint(target.X, target.Y));

        return target with
        {
            X = center.X,
            Y = center.Y,
            Radius = MapLength(target.Radius)
        };
    }

    public double MapLength(double length) => length * Scale;

    public LabPoint ClampCursor(LabPoint cursor) => Canvas.Clamp(cursor);

    /// <summary>A mapping that leaves an already canvas-sized arena unchanged.</summary>
    public static LabCanvasMapping ForCanvas(
        double canvasWidth,
        double canvasHeight) =>
        new(
            LabBounds.FromSize(canvasWidth, canvasHeight),
            canvasWidth,
            canvasHeight);

    private static bool IsFinitePositive(double value) =>
        double.IsFinite(value) && value > 0;
}
