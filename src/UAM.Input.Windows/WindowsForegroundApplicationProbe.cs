namespace UAM.Input.Windows;

/// <summary>
/// Names the application in front on Windows for the boundary picker. It reads
/// the foreground window and its process image name; it never changes input.
/// </summary>
public static class WindowsForegroundApplicationProbe
{
    public static ForegroundApplicationInfo? Current() =>
        OperatingSystem.IsWindows()
            ? WindowsProcessBoundary.CurrentForeground()
            : null;
}
