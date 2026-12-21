namespace UAM.Input.Windows;

/// <summary>
/// Reads physical left-button press and release events through a temporary
/// low-level mouse hook for game feedback calibration. It never transforms
/// or injects input, and injected or synthetic buttons are filtered out by
/// the hook before they reach the callback.
/// </summary>
public sealed class WindowsPhysicalTriggerSource : IPhysicalTriggerSource
{
    private WindowsLowLevelMouseHook? _hook;
    private bool _disposed;

    public async Task StartAsync(
        Action<bool> onButton,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onButton);

        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WindowsPhysicalTriggerSource));
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException(
                "Physical trigger capture is available only on Windows for " +
                "this source.");
        }

        var hook = new WindowsLowLevelMouseHook(
            (_, _, _) => false,
            onLeftButton: onButton);

        try
        {
            await hook.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            hook.Dispose();
            throw;
        }

        _hook = hook;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _hook?.Dispose();
        _hook = null;

        return ValueTask.CompletedTask;
    }
}
