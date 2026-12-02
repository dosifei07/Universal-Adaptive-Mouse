namespace UAM.Application;

/// <summary>
/// Turns a point in the canvas's own coordinate space into screen pixels.
/// The caller supplies the canvas's screen origin at warp time, so scrolling
/// the page or moving the window cannot leave the hidden pointer recentred
/// where the canvas used to be.
/// </summary>
public static class LabWarpTarget
{
    public static LabPoint ToScreen(
        LabPoint canvasPoint,
        LabPoint canvasScreenOrigin,
        double renderScale = 1.0)
    {
        if (!double.IsFinite(canvasPoint.X) || !double.IsFinite(canvasPoint.Y))
        {
            throw new ArgumentOutOfRangeException(
                nameof(canvasPoint),
                "The warp target must be finite.");
        }

        if (!double.IsFinite(canvasScreenOrigin.X) ||
            !double.IsFinite(canvasScreenOrigin.Y))
        {
            throw new ArgumentOutOfRangeException(
                nameof(canvasScreenOrigin),
                "The canvas screen origin must be finite.");
        }

        if (!double.IsFinite(renderScale) || renderScale <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(renderScale),
                "The render scale must be finite and positive.");
        }

        return new LabPoint(
            canvasScreenOrigin.X + canvasPoint.X * renderScale,
            canvasScreenOrigin.Y + canvasPoint.Y * renderScale);
    }
}
