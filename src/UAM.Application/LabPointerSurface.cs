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
    private bool _hasTimestamp;

    public LabPointerSurface(
        double width,
        double height,
        MotionGainTransform transform,
        double startX,
        double startY)
        : this(
            LabCanvasMapping.ForCanvas(width, height),
            transform,
            startX,
            startY)
    {
    }

    public LabPointerSurface(
        LabCanvasMapping mapping,
        MotionGainTransform transform,
        double startX,
        double startY)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(transform);

        var canvas = mapping.Canvas;

        if (!double.IsFinite(startX) || startX < canvas.Left ||
            startX > canvas.Right ||
            !double.IsFinite(startY) || startY < canvas.Top ||
            startY > canvas.Bottom)
        {
            throw new ArgumentOutOfRangeException(
                nameof(startX),
                "The starting cursor must lie inside the canvas.");
        }

        Mapping = mapping;
        Width = canvas.Width;
        Height = canvas.Height;
        Transform = transform;
        Cursor = new LabPoint(startX, startY);
    }

    public LabCanvasMapping Mapping { get; }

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

        // The first sample of a surface is the origin of relative movement, not
        // a sample that lasted since session time zero. Carrying the whole
        // elapsed session time would weight the delta down to almost nothing in
        // the trailing window and understate the first window's speed.
        var deltaSeconds = _hasTimestamp
            ? (timestampMilliseconds - _lastTimestamp) / 1000.0
            : 0.0;

        _lastTimestamp = timestampMilliseconds;
        _hasTimestamp = true;

        var gained = Transform.Apply(deltaX, deltaY, deltaSeconds);

        Cursor = Mapping.ClampCursor(
            new LabPoint(Cursor.X + gained.X, Cursor.Y + gained.Y));

        _trajectory.Add(new LabTrajectoryPoint(
            Cursor.X,
            Cursor.Y,
            timestampMilliseconds,
            gained.X,
            gained.Y));

        return Cursor;
    }
}
