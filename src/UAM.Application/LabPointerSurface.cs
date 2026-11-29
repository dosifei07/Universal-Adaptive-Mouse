using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// One timestamped step of the Lab's own cursor. Coordinates are the cursor's
/// post-gain, post-clamp position; the deltas are what the gain transform
/// produced from the relative pointer input.
/// </summary>
public sealed record LabTrajectoryPoint(
    double X,
    double Y,
    double TimeMilliseconds,
    double DeltaX,
    double DeltaY);

/// <summary>
/// Protocol section 5: relative pointer deltas are turned into the Lab's own
/// cursor, never the OS cursor. Direction and speed come from the trailing
/// window inside <see cref="MotionGainTransform"/>, the gain is applied per
/// delta, and the own cursor is clamped to the canvas so it can never leave it.
/// Every step is kept as a timestamped trajectory sample.
/// </summary>
public sealed class LabPointerSurface
{
    private readonly List<LabTrajectoryPoint> _trajectory = [];
    private double _lastTimestamp;

    public LabPointerSurface(
        double width,
        double height,
        MotionGainTransform transform,
        double startX,
        double startY)
    {
        ArgumentNullException.ThrowIfNull(transform);

        if (!double.IsFinite(width) || width <= 0 ||
            !double.IsFinite(height) || height <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "The canvas must be finite and positive.");
        }

        if (!double.IsFinite(startX) || startX < 0 || startX > width ||
            !double.IsFinite(startY) || startY < 0 || startY > height)
        {
            throw new ArgumentOutOfRangeException(
                nameof(startX),
                "The starting cursor must lie inside the canvas.");
        }

        Width = width;
        Height = height;
        Transform = transform;
        Cursor = new LabPoint(startX, startY);
    }

    public double Width { get; }

    public double Height { get; }

    public MotionGainTransform Transform { get; private set; }

    public LabPoint Cursor { get; private set; }

    public IReadOnlyList<LabTrajectoryPoint> Trajectory => _trajectory;

    /// <summary>
    /// Swaps the gain transform between blocks without moving the own cursor
    /// or resetting the trajectory clock.
    /// </summary>
    public void UpdateTransform(MotionGainTransform transform)
    {
        ArgumentNullException.ThrowIfNull(transform);

        Transform = transform;
    }

    /// <summary>
    /// Applies one relative OS pointer delta at an absolute session timestamp
    /// in milliseconds. Returns the new own-cursor position.
    /// </summary>
    public LabPoint ApplyDelta(
        double deltaX,
        double deltaY,
        double timestampMilliseconds)
    {
        if (!double.IsFinite(deltaX) || !double.IsFinite(deltaY))
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaX),
                "Pointer deltas must be finite.");
        }

        if (!double.IsFinite(timestampMilliseconds) ||
            timestampMilliseconds < _lastTimestamp)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timestampMilliseconds),
                "Pointer timestamps must be finite and non-decreasing.");
        }

        var deltaSeconds =
            (timestampMilliseconds - _lastTimestamp) / 1000.0;

        _lastTimestamp = timestampMilliseconds;

        var gained = Transform.Apply(deltaX, deltaY, deltaSeconds);

        Cursor = new LabPoint(
            Math.Clamp(Cursor.X + gained.X, 0, Width),
            Math.Clamp(Cursor.Y + gained.Y, 0, Height));

        _trajectory.Add(new LabTrajectoryPoint(
            Cursor.X,
            Cursor.Y,
            timestampMilliseconds,
            gained.X,
            gained.Y));

        return Cursor;
    }
}
