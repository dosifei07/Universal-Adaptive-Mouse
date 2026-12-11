namespace UAM.Input.Linux;

/// <summary>
/// The Linux <see cref="IInputTransformationAdapter"/>. It reads physical mice
/// through evdev and writes scaled movement through a virtual uinput mouse, so
/// the desktop, X11 and Wayland applications, and Flatpak games that read raw
/// input all see the change. No elevation is needed at runtime when the udev
/// rule from <c>99-uam-input.rules</c> is installed.
/// </summary>
public sealed class LinuxInputTransformationAdapter : IInputTransformationAdapter
{
    public LinuxInputTransformationAdapter()
    {
        Status = LinuxInputHostStatus.Detect();
    }

    public InputTransformationStatus Status { get; }

    public async Task<IInputTransformationSession> StartAsync(
        InputTransformationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        if (!OperatingSystem.IsLinux() || !Status.IsAvailable)
        {
            throw new InputTransformationUnavailableException(Status.Detail);
        }

        var session = new LinuxMouseTransformationSession(
            request,
            LinuxForegroundWindowProbe.Create());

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

/// <summary>
/// Checks what this host can do before the UI offers transformation. The check
/// opens nothing it does not close, so it can run when Settings is built.
/// </summary>
internal static class LinuxInputHostStatus
{
    public static InputTransformationStatus Detect()
    {
        if (!OperatingSystem.IsLinux())
        {
            return new InputTransformationStatus
            {
                Platform = "other",
                IsAvailable = false,
                Detail =
                    "Input transformation on this build uses Linux evdev and " +
                    "uinput. This host is not Linux."
            };
        }

        using var probe = LinuxForegroundWindowProbe.Create();
        var uinput = UinputVirtualMouse.IsAccessible(out var uinputDetail);
        var mice = EvdevMouseEnumerator.Find(out var refused);
        var available = uinput && mice.Count > 0;

        return new InputTransformationStatus
        {
            Platform = "linux",
            IsAvailable = available,
            Detail = Describe(available, uinputDetail, mice.Count, refused, probe)
        };
    }

    private static string Describe(
        bool available,
        string uinputDetail,
        int mouseCount,
        int refused,
        IForegroundWindowProbe probe)
    {
        var detection = probe is GlobalForegroundWindowProbe global
            ? global.Detail
            : probe.Description;

        if (available)
        {
            return
                "Ready (uinput available). Physical mice are read through " +
                "/dev/input and the scaled movement is sent through 'UAM " +
                "Virtual Mouse', so every application is affected, including " +
                "Flatpak and raw-input games. Panic hotkey: Ctrl+Shift+X. " +
                $"Front-window detection: {detection}";
        }

        if (mouseCount == 0)
        {
            return refused > 0
                ? "No mouse device can be opened. Install 99-uam-input.rules " +
                  "and add your user to the input group (sudo usermod -aG " +
                  "input $USER), then log out and back in."
                : "No mouse device was found under /dev/input.";
        }

        return $"{uinputDetail} Front-window detection: {detection}";
    }
}
