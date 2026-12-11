namespace UAM.Input.Linux;

/// <summary>
/// One window that is in front. X11 reports <c>WM_CLASS</c> and a process id;
/// Wayland compositors report an app id, which is often the same name as the
/// Flatpak app (for example <c>org.vinegarhq.Sober</c>).
/// </summary>
public sealed record ForegroundApplication
{
    public string? AppId { get; init; }

    public string? ProcessName { get; init; }

    public int? ProcessId { get; init; }

    public string DisplayName =>
        AppId ?? ProcessName ?? ProcessId?.ToString() ?? "unknown";

    /// <summary>
    /// True when the front window matches the boundary the user typed. A
    /// process image name (<c>sober</c>, <c>sober.exe</c>, <c>notepad.exe</c>),
    /// a full app id (<c>org.vinegarhq.Sober</c>) and a window class all match;
    /// the comparison ignores case and a <c>.exe</c> suffix, and compares the
    /// last dot-separated part so <c>org.vinegarhq.Sober</c> also finds
    /// <c>sober</c>.
    /// </summary>
    public bool Matches(string expected)
    {
        if (string.IsNullOrWhiteSpace(expected))
        {
            return false;
        }

        var wanted = expected.Trim();

        if (int.TryParse(wanted, out var processId) && ProcessId == processId)
        {
            return true;
        }

        var actualNames = new[] { AppId, ProcessName }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .SelectMany(value => Names(value!));

        foreach (var actual in actualNames)
        {
            foreach (var candidate in Names(wanted))
            {
                if (string.Equals(actual, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static IEnumerable<string> Names(string value)
    {
        var trimmed = value.Trim();

        if (trimmed.Length == 0)
        {
            yield break;
        }

        var fileName = Path.GetFileName(trimmed);
        var stem = Path.GetFileNameWithoutExtension(fileName);

        yield return trimmed;
        yield return fileName;

        if (!string.IsNullOrEmpty(stem))
        {
            yield return stem;
        }

        // org.vinegarhq.Sober → Sober. This is the only reliable link between
        // a desktop app id and the process name a Flatpak app runs under.
        var lastDot = trimmed.LastIndexOf('.');

        if (lastDot >= 0 && lastDot < trimmed.Length - 1)
        {
            yield return trimmed[(lastDot + 1)..];
        }
    }
}

/// <summary>
/// Finds the application in front. Each display server answers differently,
/// so the session talks to this interface and never to a compositor directly.
/// </summary>
public interface IForegroundWindowProbe : IDisposable
{
    /// <summary>How the front window is found, for the status readout.</summary>
    string Description { get; }

    /// <summary>
    /// False when the compositor does not report the front window. A session
    /// then treats the boundary as always matched, which is the global mode.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>The front window, or null when it cannot be read right now.</summary>
    ForegroundApplication? Current();
}

/// <summary>
/// The fallback for a compositor with no window introspection: nothing is
/// reported, so the boundary cannot narrow the transformation.
/// </summary>
public sealed class GlobalForegroundWindowProbe(string detail) : IForegroundWindowProbe
{
    /// <summary>The only name a status readout needs to show.</summary>
    public const string GlobalModeText = "All applications (global mode)";

    public string Description => GlobalModeText;

    public bool IsAvailable => false;

    public ForegroundApplication? Current() => null;

    /// <summary>Why the boundary is global, for the status readout.</summary>
    public string Detail { get; } = detail;

    public void Dispose()
    {
    }
}
