namespace UAM.Input;

/// <summary>
/// One application spanning the foreground window, in a platform-neutral
/// shape. The identifiers are the same names a transformation boundary
/// accepts: a desktop app id, a process image name or a process id.
/// </summary>
public sealed record ForegroundApplicationInfo
{
    /// <summary>Desktop app id, for example <c>org.vinegarhq.Sober</c>.</summary>
    public string? AppId { get; init; }

    /// <summary>Process image name, for example <c>sober</c> or <c>cs2.exe</c>.</summary>
    public string? ProcessName { get; init; }

    public int? ProcessId { get; init; }

    /// <summary>
    /// The value to place in the boundary box. Prefer the app id when the
    /// desktop reports one, then the process name, then the process id.
    /// </summary>
    public string? Boundary =>
        !string.IsNullOrWhiteSpace(AppId)
            ? AppId.Trim()
            : !string.IsNullOrWhiteSpace(ProcessName)
                ? ProcessName.Trim()
                : ProcessId?.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The short name for a status line.</summary>
    public string DisplayName => Boundary ?? "unknown";

    /// <summary>
    /// Both the app id and process name when they differ, so the user can see
    /// which process the desktop actually named.
    /// </summary>
    public string Summary =>
        !string.IsNullOrWhiteSpace(AppId) &&
        !string.IsNullOrWhiteSpace(ProcessName) &&
        !string.Equals(AppId, ProcessName, StringComparison.OrdinalIgnoreCase)
            ? $"{AppId.Trim()} ({ProcessName.Trim()})"
            : DisplayName;
}

/// <summary>The answer from looking up the current foreground application.</summary>
public sealed record ForegroundApplicationDetection
{
    public ForegroundApplicationInfo? Application { get; init; }

    /// <summary>Why no application could be named, or null when one was found.</summary>
    public string? FailureReason { get; init; }

    public bool Found => Application is not null;
}

/// <summary>
/// A platform-neutral way to ask which application is in front right now.
/// The platform implementations live outside <c>UAM.Input</c>; this interface
/// keeps the settings view model independent of a display server.
/// </summary>
public interface IForegroundApplicationDetector
{
    /// <summary>How this host reads the foreground window, for the UI.</summary>
    string Description { get; }

    ForegroundApplicationDetection Detect();
}

/// <summary>Used where no platform probe exists.</summary>
public sealed class UnavailableForegroundApplicationDetector(string detail) :
    IForegroundApplicationDetector
{
    public string Description => "Unavailable on this host.";

    public ForegroundApplicationDetection Detect() =>
        new() { FailureReason = detail };
}
