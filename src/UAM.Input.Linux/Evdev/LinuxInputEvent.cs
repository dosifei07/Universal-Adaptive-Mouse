namespace UAM.Input.Linux;

/// <summary>
/// One decoded evdev event. The kernel writes these one after another and ends
/// a frame with <c>EV_SYN / SYN_REPORT</c>; a horizontal and a vertical move of
/// one movement arrive as two separate records before that marker.
/// </summary>
public readonly record struct LinuxInputEvent(ushort Type, ushort Code, int Value)
{
    public bool IsSynReport => Type == 0 && Code == 0;

    public bool IsSynDropped => Type == 0 && Code == 3;
}

/// <summary>
/// One complete evdev frame: the accumulated relative movement plus every
/// event that must reach the virtual device unchanged (buttons, wheel, and
/// anything else).
/// </summary>
public sealed record LinuxInputFrame
{
    public required int DeltaX { get; init; }

    public required int DeltaY { get; init; }

    public required IReadOnlyList<LinuxInputEvent> PassThrough { get; init; }

    public bool HasMovement => DeltaX != 0 || DeltaY != 0;
}

/// <summary>
/// Collects evdev records until a SYN_REPORT and returns the frame. Relative
/// X and Y are added together, so a diagonal movement reaches the gain model
/// as one vector and the movement angle stays correct.
/// </summary>
public sealed class EvdevFrameBatcher
{
    private readonly List<LinuxInputEvent> _passThrough = [];

    private int _deltaX;

    private int _deltaY;

    /// <summary>
    /// Adds one record. Returns a frame only when the record ends a frame;
    /// otherwise it returns null and the caller keeps reading.
    /// </summary>
    public LinuxInputFrame? Append(LinuxInputEvent value)
    {
        if (value.Type == 2 && value.Code == 0)
        {
            _deltaX += value.Value;
            return null;
        }

        if (value.Type == 2 && value.Code == 1)
        {
            _deltaY += value.Value;
            return null;
        }

        if (value.IsSynDropped)
        {
            // The kernel dropped events: the accumulated delta is no longer a
            // real movement, so it is discarded instead of applied.
            Reset();
            return null;
        }

        if (!value.IsSynReport)
        {
            _passThrough.Add(value);
            return null;
        }

        var frame = new LinuxInputFrame
        {
            DeltaX = _deltaX,
            DeltaY = _deltaY,
            PassThrough = [.. _passThrough]
        };

        Reset();
        return frame;
    }

    /// <summary>Drops the accumulated movement and any queued pass-through.</summary>
    public void Reset()
    {
        _deltaX = 0;
        _deltaY = 0;
        _passThrough.Clear();
    }
}
