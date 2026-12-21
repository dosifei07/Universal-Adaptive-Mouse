using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Platform;
using UAM.Desktop.Shared.Diagnostics;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Controls;

/// <summary>
/// The first-party Lab canvas. During a block the OS cursor is hidden, Avalonia
/// pointer capture keeps receiving events outside the control, and on X11 the
/// hidden pointer is recentred when it reaches the edge. The drawn cursor is
/// driven only by the accumulated relative deltas; recentre echoes are dropped
/// and counted. The control never reads the target position to choose a gain.
/// </summary>
/// <remarks>
/// Hosted on top of the Lab canvas in <c>IntegrationsView</c>: the target is
/// drawn by the view, the own cursor and its trajectory by this control. A
/// click records the own cursor's position, not the OS pointer's, and hands the
/// timestamped trajectory since the previous click to the view model.
/// </remarks>
public sealed class LabCanvasControl : Control
{
    private const double RecentreMargin = 16;

    private static readonly Lazy<Cursor> HiddenCursor = new(
        () => new Cursor(StandardCursorType.None));

    private readonly Stopwatch _clock = new();
    private readonly LabPointerDeltaTracker _deltas = new();
    private readonly LabPointerRecentreGate _recentreGate = new();
    private readonly LabPointerConfinementState _confinement = new();
    private LabPointerSurface? _surface;
    private LabViewModel? _lab;
    private LabViewModel? _subscribedLab;
    private WeakReference<LabViewModel>? _labForReattach;
    private WindowBase? _window;
    private X11PointerWarp? _warp;
    private IPointer? _capturedPointer;
    private bool _isAttached;
    private bool _isReleasingCapture;
    private bool _releaseFromButtonUp;
    private bool _blockArmPending;
    private int _lastBlockNumber;
    private int _trajectoryCheckpoint;
    private int _sessionDropped;
    public static readonly StyledProperty<CrosshairSettings?> CrosshairProperty =
        AvaloniaProperty.Register<LabCanvasControl, CrosshairSettings?>(
            nameof(Crosshair),
            CrosshairSettings.Default);

    private LabGainSet _gains = LabGainSet.Neutral();
    private double _windowMs = MotionGainTransform.DefaultWindowMilliseconds;
    private CrosshairSettings _crosshair = CrosshairSettings.Default;

    public LabCanvasControl()
    {
        // Keyboard focus lets the page see Escape and the scroll keys while a
        // block runs; the pointer is captured, so nothing else competes.
        Focusable = true;
        ClipToBounds = true;
        _clock.Start();
        PointerCaptureLost += OnPointerCaptureLost;
    }

    /// <summary>The running Lab session this canvas feeds.</summary>
    public LabViewModel? Lab
    {
        get => _lab;
        set
        {
            if (ReferenceEquals(_lab, value))
            {
                return;
            }

            UnsubscribeFromLab();

            _lab = value;

            // Keep only a weak reference for re-attachment. The canvas is
            // replaced on every navigation, and a strong reference here would
            // keep the long-lived page view model alive.
            _labForReattach = value is null
                ? null
                : new WeakReference<LabViewModel>(value);

            if (_isAttached)
            {
                SubscribeToLab();
                SyncGains();
            }

            SyncCrosshair();

            ResetSurface();
            UpdateSessionState();
        }
    }

    private void SubscribeToLab()
    {
        if (!_isAttached || _lab is null ||
            ReferenceEquals(_subscribedLab, _lab))
        {
            return;
        }

        UnsubscribeFromLab();
        _lab.PropertyChanged += OnLabPropertyChanged;
        _subscribedLab = _lab;
    }

    private void UnsubscribeFromLab()
    {
        if (_subscribedLab is null)
        {
            return;
        }

        _subscribedLab.PropertyChanged -= OnLabPropertyChanged;
        _subscribedLab = null;
    }

    /// <summary>The crosshair drawn at this canvas's own cursor.</summary>
    public CrosshairSettings? Crosshair
    {
        get => GetValue(CrosshairProperty);
        set => SetValue(CrosshairProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == CrosshairProperty)
        {
            _crosshair = (change.GetNewValue<CrosshairSettings?>() ??
                          CrosshairSettings.Default).Normalize();
            InvalidateVisual();
        }
    }

    /// <summary>The session surface, created from the arranged canvas size.</summary>
    public LabPointerSurface? Surface => _surface;

    /// <summary>Drops the surface so the next layout starts a fresh session.</summary>
    public void ResetSurface()
    {
        _surface = null;
        _deltas.Reset();
        _sessionDropped = 0;
        _trajectoryCheckpoint = 0;

        InvalidateVisual();
        InvalidateArrange();
    }

    protected override void OnAttachedToVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;

        if (_lab is null &&
            _labForReattach is not null &&
            _labForReattach.TryGetTarget(out var lab))
        {
            _lab = lab;
        }

        SubscribeToLab();

        if (_lab is not null)
        {
            SyncGains();
            SyncCrosshair();
        }

        AttachWindow();
        UpdateSessionState();
    }

    protected override void OnDetachedFromVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        // End confinement first: it releases capture, restores the cursor and
        // still tags a block whose confinement was genuinely running.
        EndConfinement("The Lab canvas left the visual tree.");
        UnsubscribeFromLab();

        // The detached canvas must not keep the long-lived Lab alive. The weak
        // reference lets the same canvas subscribe again if it is re-attached.
        _lab = null;
        _blockArmPending = false;
        _releaseFromButtonUp = false;
        DetachWindow();
        _warp?.Dispose();
        _warp = null;
        _isAttached = false;
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);

        var width = Math.Max(size.Width, 1);
        var height = Math.Max(size.Height, 1);

        // The mapping is session state, not layout state. Keep the surface
        // created at the session's locked size so a page resize cannot move
        // the targets or the cursor in the middle of a block.
        if (_surface is null)
        {
            var mapping = _lab?.CanvasMapping ??
                          LabCanvasMapping.ForCanvas(width, height);

            _surface = new LabPointerSurface(
                mapping,
                new MotionGainTransform(
                    _gains,
                    windowMilliseconds: _windowMs),
                (mapping.Canvas.Left + mapping.Canvas.Right) / 2,
                (mapping.Canvas.Top + mapping.Canvas.Bottom) / 2);

            _deltas.Reset();
            _sessionDropped = 0;
            _trajectoryCheckpoint = 0;
        }

        UpdateSessionState();

        return size;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_surface is null)
        {
            return;
        }

        if (_lab?.IsRunning == true && e.Pointer.Captured != this)
        {
            CapturePointer(e.Pointer, "pointer move");
        }

        var position = e.GetPosition(this);
        var here = new LabPoint(position.X, position.Y);
        var canvas = _surface.Mapping.Canvas;
        var insideCanvas = LabPointerConfinementPolicy.Contains(
            canvas,
            here.X,
            here.Y);

        if (_confinement.IsActive &&
            !_recentreGate.AllowsBoundsEvaluation(insideCanvas))
        {
            // This position was measured before the recentre warp took effect,
            // typically a queued event arriving right after refocus. The
            // pointer is about to be inside the canvas again, so this is not
            // the pointer escaping.
            UamTrace.Write(
                $"Lab pointer position ignored while the recentre was pending " +
                $"({here.X:R}, {here.Y:R}).");
            ArmBlockIfPending();
            return;
        }

        if (_confinement.IsActive && !insideCanvas)
        {
            // The pointer was actually seen outside the canvas, so this is a
            // confinement failure rather than a recoverable capture release.
            _deltas.Reset(here);
            EndConfinement(
                LabPointerConfinementPolicy.DescribeOutside(
                    canvas,
                    here.X,
                    here.Y));
            ReportDroppedEvents();
            return;
        }

        var recentreTo = _confinement.IsActive && ShouldRecentre(position)
            ? CanvasCentre()
            : (LabPoint?)null;

        var emitted = _deltas.TryReadDelta(
            here,
            recentreTo,
            out var delta,
            out var requested);

        if (emitted)
        {
            _surface.ApplyDelta(
                delta.X,
                delta.Y,
                _clock.Elapsed.TotalMilliseconds);

            InvalidateVisual();
        }

        if (requested is { } target)
        {
            if (!TryWarpTo(target))
            {
                // Keep the tracker aligned with where the pointer really is
                // after a failed warp, then stop claiming confinement.
                _deltas.Reset(here);
                EndConfinement(
                    _warpError ?? "The X11 pointer warp failed.");
                ReportDroppedEvents();
                return;
            }
        }

        if (_confinement.IsActive)
        {
            _lab?.ReportPointerMoved(
                here.X,
                here.Y,
                canvas,
                _confinement.Detail,
                _sessionDropped);
        }

        ReportDroppedEvents();
        ArmBlockIfPending();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (_surface is null || _lab is null || !_lab.HasCurrentTarget)
        {
            return;
        }

        // A click can be the first event after a block change. Arm before the
        // click so the finished block keeps any echo that preceded it.
        ArmBlockIfPending();

        if (_lab.IsRunning && e.Pointer.Captured != this)
        {
            CapturePointer(e.Pointer, "pointer press");
        }

        var trajectory = _surface.Trajectory
            .Skip(_trajectoryCheckpoint)
            .ToList();

        _trajectoryCheckpoint = _surface.Trajectory.Count;

        _lab.RecordClick(
            _surface.Cursor.X,
            _surface.Cursor.Y,
            trajectory);

        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_lab?.IsRunning != true)
        {
            return;
        }

        // Avalonia releases the implicit capture in MouseUp's finally block,
        // after PointerReleased has been raised. Remember why the coming
        // PointerCaptureLost is expected so it is not treated as a failure.
        _releaseFromButtonUp = true;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        context.DrawRectangle(
            Brushes.Transparent,
            null,
            new Rect(Bounds.Size));

        if (_surface is null)
        {
            return;
        }

        CrosshairRenderer.Draw(
            context,
            new Point(_surface.Cursor.X, _surface.Cursor.Y),
            _crosshair);
    }

    private void AttachWindow()
    {
        DetachWindow();

        _window = TopLevel.GetTopLevel(this) as WindowBase;

        if (_window is null)
        {
            return;
        }

        _window.Deactivated += OnWindowDeactivated;
        _window.Activated += OnWindowActivated;
    }

    private void DetachWindow()
    {
        if (_window is null)
        {
            return;
        }

        _window.Deactivated -= OnWindowDeactivated;
        _window.Activated -= OnWindowActivated;
        _window = null;
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        EndConfinement("The Lab window lost focus.");
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        UpdateSessionState();
    }

    private void UpdateSessionState()
    {
        if (!_isAttached || _lab is null)
        {
            EndConfinement("The Lab is not attached.");
            return;
        }

        var focused = _window?.IsActive ?? true;

        _lab.ReportWindowFocus(focused);

        if (!LabPointerCursorPolicy.ShouldHideOsCursor(
                _lab.IsRunning,
                focused))
        {
            EndConfinement(
                _lab.IsRunning
                    ? "The Lab window lost focus."
                    : "The session is not running.");

            return;
        }

        if (_surface is null)
        {
            // The surface is created by the next arrange pass. Do not claim
            // confinement failed just because layout has not completed yet.
            return;
        }

        Cursor = HiddenCursor.Value;

        if (!BeginConfinement())
        {
            // Keep the drawn cursor available even when the OS pointer cannot
            // be confined; the warning explains why the session is tagged.
            _lab.ReportPointerConfinement(
                false,
                _confinement.Detail,
                _sessionDropped);

            return;
        }

        _lab.ReportPointerConfinement(
            true,
            _confinement.Detail,
            _sessionDropped);
    }

    private bool BeginConfinement()
    {
        if (_confinement.IsActive)
        {
            return true;
        }

        if (_warp is null)
        {
            _warp = X11PointerWarp.TryCreate(out var detail);

            if (_warp is null)
            {
                _confinement.Refused(detail);
                UamTrace.Write(
                    $"Lab pointer confinement unavailable ({detail}).");
                return false;
            }
        }

        _confinement.Started(_warp.Detail);

        // Bring the pointer to the canvas as soon as the block starts, rather
        // than waiting for an event that might be generated outside it. The
        // tracker marks the echo so it is not recorded as a movement sample.
        var centre = CanvasCentre();
        _deltas.MarkRecentre(centre);

        if (TryWarpTo(centre))
        {
            // The warp's own motion event can be overtaken by a position
            // queued before it, so one stale out-of-bounds read is ignored.
            _recentreGate.Arm();

            if (_isAttached && !IsFocused)
            {
                Focus();
            }

            UamTrace.Write(
                $"Lab pointer confinement started ({_confinement.Detail}).");
            return true;
        }

        _confinement.Refused(
            _warpError ?? "The initial X11 pointer recentre failed.");
        _deltas.ResetPosition();

        UamTrace.Write(
            $"Lab pointer confinement unavailable ({_confinement.Detail}).");

        return false;
    }

    private void EndConfinement(string reason)
    {
        var dropped = _sessionDropped;

        // Only confinement that was actually running can fail. A canvas that is
        // not attached yet, or a page rebuilt after navigation whose old canvas
        // still receives the page's session, ends confinement it never started:
        // that cleans up but reports no failure, even mid-block.
        var wasActive = _confinement.End(reason);

        _releaseFromButtonUp = false;
        Cursor = null;
        ReleaseCapture("confinement ended: " + reason);
        _deltas.ResetPosition();
        _recentreGate.Reset();
        _sessionDropped = dropped;

        var running = _lab?.IsRunning == true;

        UamTrace.Write(
            $"Lab pointer confinement ended ({reason}; wasActive={wasActive}, " +
            $"block running={running}).");

        // Only a running block can be tagged, and only when the confinement it
        // had was ended here. Reset and completion must not turn the "Not
        // started" state into a confinement failure.
        if (wasActive && running)
        {
            _lab!.ReportPointerConfinement(false, reason, dropped);
        }
    }

    private void CapturePointer(IPointer pointer, string reason)
    {
        if (pointer.Captured == this)
        {
            return;
        }

        pointer.Capture(this);
        _capturedPointer = pointer;

        var captured = pointer.Captured == this;

        UamTrace.Write(
            $"Lab pointer capture gained ({reason}; captured={captured}).");

        if (captured && _confinement.IsActive)
        {
            _lab?.ReportPointerCaptureGained(
                "X11 pointer capture and recentre.",
                _sessionDropped);
        }
    }

    private void ReacquireCapture(IPointer pointer, string reason)
    {
        if (pointer.Captured == this)
        {
            return;
        }

        CapturePointer(pointer, "reacquired after " + reason);

        if (pointer.Captured != this)
        {
            // The next pointer move makes one more attempt before the canvas
            // decides whether the pointer has actually escaped.
            UamTrace.Write(
                $"Lab pointer capture could not be reacquired after {reason}; " +
                "the next move will try again.");
        }
    }

    private void ReleaseCapture(string reason)
    {
        if (_capturedPointer is null)
        {
            return;
        }

        _isReleasingCapture = true;

        try
        {
            UamTrace.Write(
                $"Lab pointer capture lost by the app ({reason}).");
            _capturedPointer.Capture(null);
        }
        finally
        {
            _capturedPointer = null;
            _isReleasingCapture = false;
        }
    }

    private void OnPointerCaptureLost(
        object? sender,
        PointerCaptureLostEventArgs e)
    {
        if (_isReleasingCapture)
        {
            return;
        }

        var appInitiated = _releaseFromButtonUp;
        _releaseFromButtonUp = false;
        _capturedPointer = null;

        var windowFocused = _window?.IsActive ?? true;

        if (_lab?.IsRunning != true)
        {
            UamTrace.Write(
                "Lab pointer capture lost (no block is running).");
            return;
        }

        if (LabPointerConfinementPolicy.CaptureLossIsFailure(windowFocused))
        {
            UamTrace.Write(
                "Lab pointer capture lost (the Lab window lost focus).");
            EndConfinement("The Lab window lost focus.");
            return;
        }

        var reason = appInitiated
            ? "the Lab's own button release"
            : "the platform while the window remained focused";

        UamTrace.Write(
            $"Lab pointer capture lost ({reason}); reacquiring because the " +
            "session is still running and focused.");

        _lab.ReportPointerCaptureLost(
            "Avalonia pointer capture was released by " + reason + ".",
            appInitiated,
            windowFocused,
            _sessionDropped);

        if (LabPointerConfinementPolicy.ShouldReacquireCapture(windowFocused))
        {
            ReacquireCapture(e.Pointer, reason);
        }
    }

    private bool ShouldRecentre(Point position)
    {
        return position.X <= RecentreMargin ||
               position.Y <= RecentreMargin ||
               position.X >= Bounds.Width - RecentreMargin ||
               position.Y >= Bounds.Height - RecentreMargin;
    }

    private LabPoint CanvasCentre()
    {
        var canvas = _surface?.Mapping.Canvas ??
                     LabBounds.FromSize(Bounds.Width, Bounds.Height);

        return new LabPoint(
            (canvas.Left + canvas.Right) / 2,
            (canvas.Top + canvas.Bottom) / 2);
    }

    private string? _warpError;

    private bool TryWarpTo(LabPoint target)
    {
        if (_warp is null)
        {
            _warpError = "No X11 pointer warp is available.";
            return false;
        }

        // The canvas can be scrolled, or the window moved, since the block
        // began. Its screen origin is therefore read now, at warp time, rather
        // than reused from a value cached at block start.
        var origin = this.PointToScreen(new Point(0, 0));
        var renderScale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var screen = LabWarpTarget.ToScreen(
            target,
            new LabPoint(origin.X, origin.Y),
            renderScale);

        if (_warp.TryWarp(
                (int)Math.Round(screen.X),
                (int)Math.Round(screen.Y),
                out var error))
        {
            _warpError = null;
            return true;
        }

        _warpError = error;
        return false;
    }

    private void ReportDroppedEvents()
    {
        var dropped = _deltas.DroppedEventCount;

        if (dropped <= _sessionDropped)
        {
            return;
        }

        _sessionDropped = dropped;

        Trace.WriteLine(
            $"Lab pointer confinement dropped recentre echo " +
            $"#{dropped}; it is not a trajectory sample.");

        if (_lab is not null)
        {
            _lab.ReportPointerConfinement(
                _confinement.IsActive,
                _confinement.Detail,
                dropped);
        }
    }

    private void OnLabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not LabViewModel lab)
        {
            return;
        }

        if (e.PropertyName == nameof(LabViewModel.SessionId))
        {
            _blockArmPending = false;
            _lastBlockNumber = 0;
            ResetSurface();
            UpdateSessionState();
        }
        else if (e.PropertyName == nameof(LabViewModel.IsRunning))
        {
            UpdateSessionState();
        }
        else if (e.PropertyName == nameof(LabViewModel.CurrentBlockNumber))
        {
            var blockNumber = lab.CurrentBlockNumber;

            if (blockNumber == _lastBlockNumber)
            {
                return;
            }

            _lastBlockNumber = blockNumber;

            // The target has advanced into the next block. Arm it on the next
            // pointer event, after that event's dropped echoes are counted, so
            // an echo from the finished block stays with the finished block.
            _blockArmPending = true;
        }
        else if (e.PropertyName is
                 nameof(LabViewModel.CurrentAppliedGains) or
                 nameof(LabViewModel.CurrentGainWindowMilliseconds))
        {
            SyncGains();
        }
        else if (e.PropertyName == nameof(LabViewModel.Crosshair))
        {
            SyncCrosshair();
        }
    }

    private void ArmBlockIfPending()
    {
        if (!_blockArmPending)
        {
            return;
        }

        _blockArmPending = false;
        UamTrace.Write($"Lab block arming (block {_lab?.CurrentBlockNumber}).");
        _lab?.ArmCurrentBlock();
    }

    private void SyncCrosshair()
    {
        Crosshair = _lab?.Crosshair ?? CrosshairSettings.Default;
    }

    private void SyncGains()
    {
        _gains = _lab?.CurrentAppliedGains ?? LabGainSet.Neutral();
        _windowMs = _lab?.CurrentGainWindowMilliseconds ??
                    MotionGainTransform.DefaultWindowMilliseconds;

        _surface?.UpdateTransform(
            new MotionGainTransform(
                _gains,
                windowMilliseconds: _windowMs));
    }
}
