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

    private WindowsLowLevelMouseHook? _hook;
    private int _lastX;
    private int _lastY;
    private bool _hasLast;
    private double _carryX;
    private double _carryY;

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
    }

    public string ApplicationBoundary { get; }

    public string Platform => "windows";

    public double HorizontalGain => _gainX;

    public double VerticalGain => _gainY;

    public bool IsActive => _active;

    public long TransformedEvents => Interlocked.Read(ref _transformed);

    public long PassedThroughEvents => Interlocked.Read(ref _passedThrough);

    /// <summary>True when the gains cannot change a physical movement.</summary>
    public bool IsIdentity => _gainX == 1.0 && _gainY == 1.0;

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
                "Both gains are 1.0, so there is nothing to transform.");
        }

        _hook = new WindowsLowLevelMouseHook(OnMove);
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

        // Sub-pixel movement is carried into the next event so a slow drag is
        // not rounded away.
        var targetX = _carryX + (deltaX * _gainX);
        var targetY = _carryY + (deltaY * _gainY);
        var outputX = (int)Math.Round(targetX, MidpointRounding.AwayFromZero);
        var outputY = (int)Math.Round(targetY, MidpointRounding.AwayFromZero);
        _carryX = targetX - outputX;
        _carryY = targetY - outputY;

        if (outputX == 0 && outputY == 0)
        {
            // Swallow the physical move; the remainder is still carried.
            Interlocked.Increment(ref _transformed);
            return true;
        }

        if (!TrySendRelativeMove(outputX, outputY))
        {
            // Injection failed, so the scaled movement was never delivered.
            // Letting the physical event through unscaled is the safe failure:
            // the pointer still moves and nothing is lost.
            Interlocked.Increment(ref _passedThrough);
            return false;
        }

        Interlocked.Increment(ref _transformed);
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

        _cachedWindow = window;
        _cachedAllowed = allowed;
        _cachedAt = now;

        return allowed;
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
