using System.Text;

namespace UAM.Input.Windows;

/// <summary>
/// Resolves the foreground application so a transformation can be limited to
/// one named process. Matching is by image file name, case-insensitively, and
/// accepts the name with or without its ".exe" suffix.
/// </summary>
internal static class WindowsProcessBoundary
{
    public static string? ForegroundProcessName()
    {
        var window = NativeMethods.GetForegroundWindow();
        return window == 0 ? null : ProcessNameForWindow(window);
    }

    /// <summary>
    /// Names the foreground application for the boundary picker. The process
    /// id is returned too, so a window without a readable image name still
    /// has a boundary value the matcher accepts.
    /// </summary>
    public static ForegroundApplicationInfo? CurrentForeground()
    {
        var window = NativeMethods.GetForegroundWindow();

        if (window == 0)
        {
            return null;
        }

        NativeMethods.GetWindowThreadProcessId(window, out var processId);

        if (processId == 0)
        {
            return null;
        }

        return new ForegroundApplicationInfo
        {
            ProcessName = ProcessNameForProcess(processId),
            ProcessId = processId <= int.MaxValue ? (int)processId : null
        };
    }

    public static bool IsForegroundWindowProcess(
        nint window,
        string expectedProcessName)
    {
        if (window == 0)
        {
            return false;
        }

        var actual = ProcessNameForWindow(window);
        return actual is not null && Matches(actual, expectedProcessName);
    }

    public static bool Matches(string actualFileName, string expected)
    {
        var name = Path.GetFileName(expected.Trim());

        if (name.Length == 0)
        {
            return false;
        }

        if (string.Equals(actualFileName, name, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var stem = Path.GetFileNameWithoutExtension(name);

        return stem.Length > 0 &&
               string.Equals(
                   Path.GetFileNameWithoutExtension(actualFileName),
                   stem,
                   StringComparison.OrdinalIgnoreCase);
    }

    private static string? ProcessNameForWindow(nint window)
    {
        NativeMethods.GetWindowThreadProcessId(window, out var processId);

        return processId == 0 ? null : ProcessNameForProcess(processId);
    }

    private static string? ProcessNameForProcess(uint processId)
    {
        var handle = NativeMethods.OpenProcess(
            NativeMethods.ProcessQueryLimitedInformation,
            false,
            processId);

        if (handle == 0)
        {
            return null;
        }

        try
        {
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;

            return NativeMethods.QueryFullProcessImageNameW(
                handle,
                0,
                buffer,
                ref size)
                ? Path.GetFileName(buffer.ToString())
                : null;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }
}
