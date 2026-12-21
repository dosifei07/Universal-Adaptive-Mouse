namespace UAM.Input.Windows;

/// <summary>
/// A running transformation. While the named application is in the foreground
/// the session swallows each physical movement and sends a scaled movement
/// instead; outside that boundary it touches nothing.
///
/// Honest limits: this is a cursor-level transformation. It affects
/// applications that read the cursor position or <c>WM_MOUSEMOVE</c>. A game
/// that reads raw device input through Raw Input or DirectInput keeps seeing
/// the physical movement, so the transformation does not apply to it. It is
/// also detectable by anti-cheat software and is used at the user's own risk.
/// </summary>
internal sealed class WindowsMouseTransformationSession :
    IInputTransformationSession
{
    private const long BoundaryCacheMilliseconds = 250;

    private readonly string _expectedProcessName;
    private readonly double _gainX;
    private readonly double _gainY;
    private readonly IGainTransform _transform;
    private readonly ITransformationRunObserver? _observer;
    private readonly IGameFeedbackTriggerObserver? _feedbackObserver;

    private WindowsLowLevelMouseHook? _hook;
    private int _lastX;
    private int _lastY;
    private bool _hasLast;
    private volatile bool _boundaryMatched;
    private volatile bool _panic;

    private nint _cachedWindow;
    private bool _cachedAllowed;
    private long _cachedAt;

    private long _transformed;
    private long _passedThrough;

    private volatile bool _active;
    private bool _disposed;

    public WindowsMouseTransformationSession(InputTransformationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        ApplicationBoundary = request.ApplicationBoundary;
        _expectedProcessName = request.ApplicationBoundary;
        _gainX = request.HorizontalGain;
        _gainY = request.VerticalGain;
        _transform = request.GainMode == InputGainMode.EightSector
            ? new SectorGainTransform(request.SectorGainsAsProfile())
            : new SimpleGainTransform(request.HorizontalGain, request.VerticalGain);
        _observer = request.RunObserver;
        _feedbackObserver = request.GameFeedbackObserver;
    }

    public string ApplicationBoundary { get; }

    public string Platform => "windows";

    public double HorizontalGain => _gainX;

    public double VerticalGain => _gainY;

    public bool IsActive => _active;

    public long TransformedEvents => Interlocked.Read(ref _transformed);

    public long PassedThroughEvents => Interlocked.Read(ref _passedThrough);

    public InputTransformationDiagnostics Diagnostics => new()
    {
        BoundaryMatched = _boundaryMatched,
        GainModeDescription = _transform.ModeDescription,
        IsBypassed = _panic,
        PanicHotkey = _hook?.PanicHotkeyRegistered == true
            ? WindowsLowLevelMouseHook.PanicHotkeyText
            : null,
        TransformedEvents = TransformedEvents,
        PassedThroughEvents = PassedThroughEvents
    };

    /// <summary>
    /// Instant restore. The hook stays installed and every physical movement
    /// passes through unscaled until <see cref="Resume"/> is called, so the
    /// pointer keeps moving at the physical rate.
    /// </summary>
    public void Panic()
    {
        if (!_panic)
        {
            _panic = true;
            _observer?.RecordPanic();
            _feedbackObserver?.SetBypass(true);
        }

        ClearRemainder();
    }

    public void Resume()
    {
        if (!_panic)
        {
            return;
        }

        _panic = false;
        _observer?.RecordResume();
        _feedbackObserver?.SetBypass(false);

        // The physical position is unknown after a bypass, so the next event
        // is treated as the first one instead of as one large jump.
        _hasLast = false;
        ClearRemainder();
    }

    /// <summary>True when the gains cannot change a physical movement.</summary>
    public bool IsIdentity => _transform.IsIdentity;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(
                nameof(WindowsMouseTransformationSession));
        }

        if (IsIdentity)
        {
            throw new InputTransformationUnavailableException(
                "Every gain is 1.0, so there is nothing to transform.");
        }

        _hook = new WindowsLowLevelMouseHook(OnMove, OnPanicHotkey, OnLeftButton);
        await _hook.StartAsync(cancellationToken).ConfigureAwait(false);
        _active = true;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _active = false;
        _hook?.Dispose();
        _hook = null;

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Runs on the hook thread for every mouse move. Returns true when the
    /// physical event must be suppressed because a scaled replacement was
    /// injected.
    /// </summary>
    private bool OnMove(int x, int y, bool injected)
    {
        if (!_active)
        {
            return false;
        }

        if (injected)
        {
            Interlocked.Increment(ref _passedThrough);
            return false;
        }

        if (_panic)
        {
            // Instant restore: the physical movement is delivered unchanged.
            // Keeping the last position current means resuming the gains does
            // not start from a stale coordinate.
            _lastX = x;
            _lastY = y;
            _hasLast = true;
            Interlocked.Increment(ref _passedThrough);
            return false;
        }

        if (!IsBoundaryActive())
        {
            // Keep the physical position current so the first event inside the
            // boundary is not treated as one huge jump.
            _lastX = x;
            _lastY = y;
            _hasLast = true;
            Interlocked.Increment(ref _passedThrough);
            return false;
        }

        if (!_hasLast)
        {
            _lastX = x;
            _lastY = y;
            _hasLast = true;
            Interlocked.Increment(ref _passedThrough);
            return false;
        }

        var deltaX = x - _lastX;
        var deltaY = y - _lastY;
        _lastX = x;
        _lastY = y;

        if (deltaX == 0 && deltaY == 0)
        {
            Interlocked.Increment(ref _passedThrough);
            return false;
        }

        // The gain model of the session scales the movement. Sub-pixel
        // movement is carried into the next event so a slow drag is not
        // rounded away.
        var (outputX, outputY) = _transform.Apply(deltaX, deltaY);

        if (outputX == 0 && outputY == 0)
        {
            // Swallow the physical move; the remainder is still carried.
            Interlocked.Increment(ref _transformed);
            _observer?.RecordTransformed(deltaX, deltaY);
            return true;
        }

        if (!TrySendRelativeMove(outputX, outputY))
        {
            // Injection failed, so the scaled movement was never delivered.
            // Letting the physical event through unscaled is the safe failure:
            // the pointer still moves and nothing is lost.
            Interlocked.Increment(ref _passedThrough);
            _observer?.RecordInjectionFailure();
            return false;
        }

        Interlocked.Increment(ref _transformed);
        _observer?.RecordTransformed(deltaX, deltaY);
        return true;
    }

    private bool IsBoundaryActive()
    {
        var window = NativeMethods.GetForegroundWindow();
        var now = Environment.TickCount64;

        if (window != 0 &&
            window == _cachedWindow &&
            now - _cachedAt < BoundaryCacheMilliseconds)
        {
            return _cachedAllowed;
        }

        var allowed = WindowsProcessBoundary.IsForegroundWindowProcess(
            window,
            _expectedProcessName);

        if (window != _cachedWindow)
        {
            // A new foreground window is a new input context. The old cursor
            // position and any sub-pixel remainder no longer apply, so tabbing
            // back into the boundary never produces a coordinate jump.
            _hasLast = false;
            ClearRemainder();
        }

        _cachedWindow = window;
        _cachedAllowed = allowed;
        _cachedAt = now;

        if (allowed != _boundaryMatched)
        {
            _boundaryMatched = allowed;
            _observer?.RecordBoundary(allowed);
            _feedbackObserver?.SetBoundaryMatched(allowed);
        }

        return allowed;
    }

    private void OnLeftButton(bool pressed)
    {
        if (!_active)
        {
            return;
        }

        if (pressed)
        {
            _feedbackObserver?.RecordPhysicalTriggerPress();
        }
        else
        {
            _feedbackObserver?.RecordPhysicalTriggerRelease();
        }
    }

    private void OnPanicHotkey()
    {
        if (_active)
        {
            Panic();
        }
    }

    private void ClearRemainder()
    {
        _transform.Reset();
    }

    private static bool TrySendRelativeMove(int deltaX, int deltaY)
    {
        var inputs = new[]
        {
            new NativeMethods.Input
            {
                Type = NativeMethods.InputMouse,
                Mouse = new NativeMethods.MouseInput
                {
                    Dx = deltaX,
                    Dy = deltaY,
                    Flags = NativeMethods.MouseEventMove,
                    ExtraInfo = NativeMethods.TransformationMarker
                }
            }
        };

        return NativeMethods.SendInput(
            1,
            inputs,
            System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.Input>()) == 1;
    }
}
