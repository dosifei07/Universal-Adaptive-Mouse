namespace UAM.Input.Windows;

/// <summary>
/// The Windows <see cref="IInputTransformationAdapter"/>. It reports honestly
/// on non-Windows hosts and refuses to start there. On Windows it installs a
/// low-level mouse hook for the duration of a session only.
/// </summary>
public sealed class WindowsInputTransformationAdapter :
    IInputTransformationAdapter
{
    public WindowsInputTransformationAdapter()
    {
        Status = OperatingSystem.IsWindows()
            ? new InputTransformationStatus
            {
                Platform = "windows",
                IsAvailable = true,
                Detail =
                    "A low-level mouse hook can scale movement inside one " +
                    "named application. It affects applications that read the " +
                    "cursor or WM_MOUSEMOVE; games that read raw device input " +
                    "are not transformed. Anti-cheat software may detect " +
                    "injected movement."
            }
            : new InputTransformationStatus
            {
                Platform = "other",
                IsAvailable = false,
                Detail =
                    "Input transformation is implemented for Windows only in " +
                    "this build. No adapter exists for this platform."
            };
    }

    public InputTransformationStatus Status { get; }

    public async Task<IInputTransformationSession> StartAsync(
        InputTransformationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        if (!OperatingSystem.IsWindows() || !Status.IsAvailable)
        {
            throw new InputTransformationUnavailableException(Status.Detail);
        }

        var session = new WindowsMouseTransformationSession(request);

        try
        {
            await session.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return session;
    }
}
