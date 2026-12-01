namespace UAM.Application;

/// <summary>
/// The OS cursor is hidden only while a block is actually running in a focused
/// window. Completion, abort and focus loss all restore it; the Lab's drawn
/// cursor and the recorded trajectory are unaffected.
/// </summary>
public static class LabPointerCursorPolicy
{
    public static bool ShouldHideOsCursor(
        bool isSessionRunning,
        bool isWindowFocused)
    {
        return isSessionRunning && isWindowFocused;
    }
}
