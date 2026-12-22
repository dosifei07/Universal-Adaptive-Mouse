using Avalonia.Threading;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views;

namespace UAM.Desktop.Platform;

/// <summary>
/// Creates and owns the crosshair overlay window. The overlay is off until
/// the user asks for it, is never restored on the next launch, and closes on
/// app exit. If the window cannot be made click-through it is closed at once
/// and the reason is reported to the Crosshair page.
/// </summary>
internal sealed class CrosshairOverlayHost : ICrosshairOverlay
{
    private CrosshairOverlayWindow? _window;
    private string? _lastError;

    public bool IsSupported => OperatingSystem.IsWindows() ||
        (OperatingSystem.IsLinux() && HasX11Display());

    public string? UnsupportedReason => IsSupported
        ? null
        : OperatingSystem.IsLinux()
            ? "The crosshair overlay needs an X11 display (DISPLAY). " +
              "A Wayland session without X11 is not supported."
            : "The crosshair overlay is implemented for Windows and X11 Linux only in this build.";

    public bool IsVisible => _window is { IsVisible: true };

    public event EventHandler? VisibilityChanged;

    public string? LastError => _lastError;

    private static bool HasX11Display() =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"));

    public bool TryShow(CrosshairSettings settings, out string? error)
    {
        if (_window is { IsVisible: true } existing)
        {
            existing.Crosshair = settings;
            error = null;
            return true;
        }

        _lastError = null;

        if (!IsSupported)
        {
            _lastError = UnsupportedReason;
            error = _lastError;
            return false;
        }

        CrosshairOverlayWindow? window = null;

        try
        {
            window = new CrosshairOverlayWindow
            {
                Crosshair = settings,
                // Stay invisible until click-through is active, so the window
                // never blocks clicks while it is being prepared.
                Opacity = 0
            };

            string? failure = null;

            window.Opened += (_, _) =>
            {
                window.FitToPrimaryScreen();

                if (!CrosshairOverlayClickThrough.TryEnable(window, out var reason))
                {
                    failure = reason ?? "The overlay window could not be made click-through.";

                    if (ReferenceEquals(_window, window))
                    {
                        _lastError = failure;
                    }

                    window.Close();
                    return;
                }

                window.Opacity = 1;
            };

            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_window, window))
                {
                    _window = null;
                    VisibilityChanged?.Invoke(this, EventArgs.Empty);
                }
            };

            _window = window;
            window.Show();

            if (failure is not null || !window.IsVisible)
            {
                _window = null;
                error = failure ?? "The overlay window closed before it was shown.";
                _lastError ??= error;
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception exception)
        {
            _window = null;

            try
            {
                window?.Close();
            }
            catch (Exception)
            {
                // The window may already be gone; the error below is what matters.
            }

            _lastError = "The crosshair overlay could not start: " + exception.Message;
            error = _lastError;
            return false;
        }
    }

    public void Update(CrosshairSettings settings)
    {
        if (_window is { IsVisible: true } window)
        {
            window.Crosshair = settings;
        }
    }

    public void Hide()
    {
        var window = _window;
        _window = null;
        _lastError = null;

        if (window is null)
        {
            return;
        }

        try
        {
            window.Close();
        }
        catch (Exception)
        {
            // Closing an overlay that is already gone is not an error.
        }
    }

    public void Dispose()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            Hide();
            return;
        }

        Dispatcher.UIThread.Post(Hide);
    }
}
