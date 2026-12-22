using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Threading;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views;

namespace UAM.Desktop.Platform;

/// <summary>
/// Creates and owns the crosshair overlay window. The overlay is off until
/// the user asks for it, is never restored on the next launch, and closes on
/// app exit. It covers one chosen monitor (the primary monitor when none is
/// chosen) and draws the crosshair at its centre or following the pointer.
/// If the window cannot be made click-through it is closed at once and the
/// reason is reported to the Crosshair page.
/// </summary>
internal sealed class CrosshairOverlayHost : ICrosshairOverlay
{
    private CrosshairOverlayWindow? _window;
    private string? _lastError;
    private string? _placementNote;
    private CrosshairOverlayPlacement? _appliedPlacement;
    private CrosshairOverlayCursor? _cursor;
    private DispatcherTimer? _cursorTimer;

    public bool IsSupported => OperatingSystem.IsWindows() ||
        (OperatingSystem.IsLinux() && HasX11Display());

    public string? UnsupportedReason => IsSupported
        ? null
        : OperatingSystem.IsLinux()
            ? "The crosshair overlay needs an X11 display (DISPLAY) so the " +
              "window can be made click-through. Native Wayland has no " +
              "crosshair-overlay protocol UAM can use; the window is refused " +
              "instead of blocking clicks."
            : "The crosshair overlay is implemented for Windows and X11 Linux only in this build.";

    public IReadOnlyList<CrosshairMonitorInfo> Monitors
    {
        get
        {
            var screens = CurrentScreens();

            if (screens.Count == 0)
            {
                return [];
            }

            var monitors = new List<CrosshairMonitorInfo>(screens.Count);

            for (var index = 0; index < screens.Count; index++)
            {
                var screen = screens[index];
                var label =
                    $"Monitor {index + 1}" +
                    (screen.IsPrimary ? " (primary)" : string.Empty) +
                    $" - {screen.Bounds.Width}x{screen.Bounds.Height}";
                monitors.Add(new CrosshairMonitorInfo(
                    index,
                    label,
                    screen.IsPrimary));
            }

            return monitors;
        }
    }

    public bool IsVisible => _window is { IsVisible: true };

    public event EventHandler? VisibilityChanged;

    public string? LastError => _lastError;

    public string? PlacementNote => _placementNote;

    private static bool HasX11Display() =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"));

    private static IReadOnlyList<Screen> CurrentScreens()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is
            IClassicDesktopStyleApplicationLifetime desktop &&
            desktop.MainWindow?.Screens is { All.Count: > 0 } screens)
        {
            return screens.All;
        }

        return [];
    }

    public bool TryShow(
        CrosshairSettings settings,
        CrosshairOverlayPlacement placement,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(placement);
        placement = placement.Normalize();

        if (_window is { IsVisible: true } existing)
        {
            existing.Crosshair = settings;
            ApplyPlacement(existing, placement);
            error = null;
            return true;
        }

        _lastError = null;
        _placementNote = null;
        _appliedPlacement = null;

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

                ApplyPlacement(window, placement);
                window.Opacity = 1;
            };

            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_window, window))
                {
                    _window = null;
                    StopPlacement();
                    VisibilityChanged?.Invoke(this, EventArgs.Empty);
                }
            };

            _window = window;
            window.Show();

            if (failure is not null || !window.IsVisible)
            {
                _window = null;
                StopPlacement();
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
            StopPlacement();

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

    public void Update(
        CrosshairSettings settings,
        CrosshairOverlayPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        placement = placement.Normalize();

        if (_window is { IsVisible: true } window)
        {
            window.Crosshair = settings;
            ApplyPlacement(window, placement);
        }
    }

    private void ApplyPlacement(
        CrosshairOverlayWindow window,
        CrosshairOverlayPlacement placement)
    {
        var normalized = placement.Normalize();

        if (_appliedPlacement == normalized && window.IsVisible)
        {
            return;
        }

        _appliedPlacement = normalized;
        _placementNote = null;

        window.FitToMonitor(normalized.MonitorIndex, out var monitorNote);
        window.CursorPosition = null;

        if (!string.IsNullOrWhiteSpace(monitorNote))
        {
            _placementNote = monitorNote;
        }

        var follow = normalized.Mode == CrosshairOverlayMode.FollowCursor;

        if (!follow)
        {
            StopFollowing();
            window.FollowCursor = false;
            return;
        }

        if (EnsureFollowing())
        {
            window.FollowCursor = true;
            UpdateCursor(window);
            return;
        }

        // The pointer position is unavailable on this host: the crosshair
        // stays centred and the page says why instead of showing a crosshair
        // that silently never moves.
        window.FollowCursor = false;
    }

    private bool EnsureFollowing()
    {
        if (_cursor is not null)
        {
            _cursorTimer?.Start();
            return true;
        }

        if (!CrosshairOverlayCursor.TryCreate(out var cursor, out var detail) ||
            cursor is null)
        {
            _placementNote = string.IsNullOrWhiteSpace(_placementNote)
                ? detail
                : _placementNote + " " + detail;
            return false;
        }

        _cursor = cursor;
        _cursorTimer ??= CreateCursorTimer();
        _cursorTimer.Start();
        return true;
    }

    private DispatcherTimer CreateCursorTimer()
    {
        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        timer.Tick += OnCursorTick;
        return timer;
    }

    private void OnCursorTick(object? sender, EventArgs e)
    {
        if (_window is { IsVisible: true } window)
        {
            UpdateCursor(window);
        }
    }

    private void UpdateCursor(CrosshairOverlayWindow window)
    {
        if (_cursor is { } cursor &&
            cursor.TryGetPosition(out var screenX, out var screenY) &&
            window.TryGetCursorPoint(screenX, screenY, out var point))
        {
            window.CursorPosition = point;
        }
        else
        {
            window.CursorPosition = null;
        }
    }

    private void StopFollowing()
    {
        _cursorTimer?.Stop();
        _cursor?.Dispose();
        _cursor = null;
    }

    private void StopPlacement()
    {
        StopFollowing();
        _appliedPlacement = null;
        _placementNote = null;
    }

    public void Hide()
    {
        var window = _window;
        _window = null;
        _lastError = null;
        StopPlacement();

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
