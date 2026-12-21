using System.Runtime.InteropServices;
using UAM.Input.Linux.Native;

namespace UAM.Input.Linux;

/// <summary>
/// A running Linux transformation. It grabs each physical mouse with
/// <c>EVIOCGRAB</c>, reads complete evdev frames, passes every non-movement
/// event through, and writes the scaled movement to a virtual uinput mouse.
///
/// Because libinput reads the same event interface as UAM, the result reaches
/// the desktop pointer, X11, Wayland and Flatpak applications alike. The
/// boundary only narrows which window receives the gains: when the compositor
/// cannot report the front window, the session transforms every application.
/// </summary>
internal sealed class LinuxMouseTransformationSession :
    IInputTransformationSession
{
    private const long BoundaryCacheMilliseconds = 250;

    private readonly InputTransformationRequest _request;

    private readonly string _expectedApplication;

    private readonly IForegroundWindowProbe _probe;

    private readonly ITransformationRunObserver? _observer;

    private readonly IGameFeedbackTriggerObserver? _feedbackObserver;

    private readonly List<MouseChannel> _channels = [];

    private readonly List<PosixSignalRegistration> _signals = [];

    private UinputVirtualMouse? _uinput;

    private LinuxKeyboardPanicWatcher? _panicWatcher;

    private Thread? _reader;

    private EventHandler? _processExitHandler;

    private volatile bool _active;

    private volatile bool _stopping;

    private volatile bool _panic;

    private volatile bool _boundaryMatched;

    private long _transformed;

    private long _passedThrough;

    private bool _cachedAllowed;

    private long _cachedAt;

    private bool _wasTransforming;

    private int _released;

    private int _disposed;

    public LinuxMouseTransformationSession(
        InputTransformationRequest request,
        IForegroundWindowProbe probe)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(probe);
        request.Validate();

        _request = request;
        _probe = probe;
        _expectedApplication = request.ApplicationBoundary;
        _observer = request.RunObserver;
        _feedbackObserver = request.GameFeedbackObserver;
    }

    public string ApplicationBoundary => _expectedApplication;

    public string Platform => "linux";

    public double HorizontalGain => _request.HorizontalGain;

    public double VerticalGain => _request.VerticalGain;

    public bool IsActive => _active;

    public long TransformedEvents => Interlocked.Read(ref _transformed);

    public long PassedThroughEvents => Interlocked.Read(ref _passedThrough);

    public InputTransformationDiagnostics Diagnostics => new()
    {
        BoundaryMatched = _boundaryMatched || !_probe.IsAvailable,
        GainModeDescription = _request.GainModeDescription,
        IsBypassed = _panic,
        PanicHotkey = _panicWatcher?.IsReady == true
            ? LinuxKeyboardPanicWatcher.HotkeyText
            : null,
        TransformedEvents = TransformedEvents,
        PassedThroughEvents = PassedThroughEvents
    };

    /// <summary>
    /// Instant restore. The grabs stay in place, so the physical mouse keeps
    /// moving the pointer at 1.0x until <see cref="Resume"/> is called.
    /// </summary>
    public void Panic()
    {
        if (_panic)
        {
            return;
        }

        _panic = true;
        _observer?.RecordPanic();
        _feedbackObserver?.SetBypass(true);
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
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(
                nameof(LinuxMouseTransformationSession));
        }

        if (_request.IsIdentity)
        {
            throw new InputTransformationUnavailableException(
                "Every gain is 1.0, so there is nothing to transform.");
        }

        var mice = EvdevMouseEnumerator.Find(out var refused);

        if (mice.Count == 0)
        {
            throw new InputTransformationUnavailableException(
                refused > 0
                    ? "No mouse device can be opened. Install " +
                      "99-uam-input.rules and add your user to the input group."
                    : "No mouse device was found under /dev/input.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        _uinput = UinputVirtualMouse.Create(mice);

        try
        {
            // udev and libinput must register the virtual device before the
            // physical one disappears from under them. Without the pause the
            // first movement can be lost and the pointer jumps.
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);

            foreach (var mouse in mice)
            {
                var channel = MouseChannel.Open(mouse, _request);

                if (channel is not null)
                {
                    _channels.Add(channel);
                }
            }

            if (_channels.Count == 0)
            {
                throw new InputTransformationUnavailableException(
                    "Every mouse device is busy or cannot be grabbed. Another " +
                    "tool may already own it.");
            }

            _panicWatcher = LinuxKeyboardPanicWatcher.TryCreate(OnPanicHotkey);
            RegisterSignals();

            _reader = new Thread(ReadLoop)
            {
                IsBackground = true,
                Name = "UAM evdev reader"
            };

            _reader.Start();
            _active = true;
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        _active = false;
        _stopping = true;

        _panicWatcher?.Dispose();
        _panicWatcher = null;

        if (_reader is { } reader && reader != Thread.CurrentThread)
        {
            reader.Join(2000);
        }

        _reader = null;

        UnregisterSignals();
        ReleaseDeviceNodes();
        _probe.Dispose();

        return ValueTask.CompletedTask;
    }

    private void ReadLoop()
    {
        var pollFds = new LinuxNative.PollFd[_channels.Count];

        for (var index = 0; index < _channels.Count; index++)
        {
            pollFds[index] = new LinuxNative.PollFd
            {
                FileDescriptor = _channels[index].Descriptor,
                Events = LinuxNative.PollIn
            };
        }

        var buffer = new byte[LinuxNative.EventStructSize * 64];

        while (!_stopping)
        {
            var ready = LinuxNative.Poll(pollFds, (nuint)pollFds.Length, 200);

            if (ready <= 0)
            {
                continue;
            }

            for (var index = 0; index < pollFds.Length; index++)
            {
                var events = pollFds[index].Revents;

                if ((events & (LinuxNative.PollIn | LinuxNative.PollErr)) == 0)
                {
                    continue;
                }

                ReadChannel(_channels[index], buffer);
            }
        }
    }

    private void ReadChannel(MouseChannel channel, byte[] buffer)
    {
        while (!_stopping)
        {
            var count = LinuxNative.Read(
                channel.Descriptor,
                buffer,
                (nuint)buffer.Length);

            if (count <= 0)
            {
                return;
            }

            var records = MemoryMarshal.Cast<byte, LinuxNative.RawInputEvent>(
                buffer.AsSpan(0, (int)count));

            foreach (var record in records)
            {
                var frame = channel.Append(new LinuxInputEvent(
                    record.Type,
                    record.Code,
                    record.Value));

                if (frame is not null)
                {
                    Apply(channel, frame);
                }
            }
        }
    }

    /// <summary>
    /// Sends one frame: the scaled (or passed-through) movement plus every
    /// non-movement event, so clicks and wheel input keep working.
    /// </summary>
    private void Apply(MouseChannel channel, LinuxInputFrame frame)
    {
        var shouldTransform = !_panic && IsBoundaryActive();

        if (shouldTransform != _wasTransforming)
        {
            // A panic or a window change is a new input context. The carried
            // sub-pixel remainder no longer applies.
            foreach (var value in _channels)
            {
                value.Reset();
            }

            _wasTransforming = shouldTransform;
        }

        var deltaX = 0;
        var deltaY = 0;

        if (frame.HasMovement)
        {
            if (shouldTransform)
            {
                (deltaX, deltaY) = channel.Transform(frame.DeltaX, frame.DeltaY);
                Interlocked.Increment(ref _transformed);
                _observer?.RecordTransformed(frame.DeltaX, frame.DeltaY);
            }
            else
            {
                deltaX = frame.DeltaX;
                deltaY = frame.DeltaY;
                Interlocked.Increment(ref _passedThrough);
            }
        }

        if (_feedbackObserver is not null)
        {
            // Physical left-button press and release are the semi-automatic
            // trigger pulls used by the feedback capture. Injected events
            // never reach this physical device path.
            foreach (var value in frame.PassThrough)
            {
                if (value.Type == LinuxNative.EvKey &&
                    value.Code == LinuxNative.BtnLeft)
                {
                    if (value.Value == 1)
                    {
                        _feedbackObserver.RecordPhysicalTriggerPress();
                    }
                    else if (value.Value == 0)
                    {
                        _feedbackObserver.RecordPhysicalTriggerRelease();
                    }
                }
            }
        }

        var emitted = _uinput?.EmitFrame(
            frame.PassThrough,
            deltaX,
            deltaY,
            frame.HasMovement) ?? true;

        if (frame.HasMovement && !emitted)
        {
            _observer?.RecordInjectionFailure();
        }
    }

    private bool IsBoundaryActive()
    {
        if (!_probe.IsAvailable)
        {
            // Global mode: the compositor cannot name the front window, so
            // every application receives the gains.
            if (!_boundaryMatched)
            {
                _boundaryMatched = true;
                _observer?.RecordBoundary(true);
                _feedbackObserver?.SetBoundaryMatched(true);
            }

            _observer?.RecordBoundaryProbeUnavailable();
            return true;
        }

        var now = Environment.TickCount64;

        if (now - _cachedAt < BoundaryCacheMilliseconds)
        {
            return _cachedAllowed;
        }

        var application = _probe.Current();
        var allowed = application?.Matches(_expectedApplication) == true;

        if (allowed != _cachedAllowed)
        {
            _wasTransforming = false;
        }

        _cachedAt = now;
        _cachedAllowed = allowed;

        if (allowed != _boundaryMatched)
        {
            _boundaryMatched = allowed;
            _observer?.RecordBoundary(allowed);
            _feedbackObserver?.SetBoundaryMatched(allowed);
        }

        return allowed;
    }

    private void OnPanicHotkey()
    {
        if (_active)
        {
            Panic();
        }
    }

    private void RegisterSignals()
    {
        foreach (var signal in new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM })
        {
            try
            {
                _signals.Add(PosixSignalRegistration.Create(signal, _ =>
                     ReleaseDeviceNodes()));
            }
            catch (PlatformNotSupportedException)
            {
                // The process-exit handler below still releases the devices.
            }
        }

        _processExitHandler = (_, _) => ReleaseDeviceNodes();
        AppDomain.CurrentDomain.ProcessExit += _processExitHandler;
    }

    private void UnregisterSignals()
    {
        foreach (var registration in _signals)
        {
            registration.Dispose();
        }

        _signals.Clear();

        if (_processExitHandler is { } handler)
        {
            AppDomain.CurrentDomain.ProcessExit -= handler;
            _processExitHandler = null;
        }
    }

    /// <summary>
    /// Releases the grabs and destroys the virtual device. It is idempotent and
    /// safe to call from a signal handler or the process-exit event, so a crash
    /// or Ctrl+C never leaves the physical mouse frozen.
    /// </summary>
    private void ReleaseDeviceNodes()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0)
        {
            return;
        }

        _stopping = true;

        foreach (var channel in _channels)
        {
            channel.Dispose();
        }

        _channels.Clear();

        _uinput?.Dispose();
        _uinput = null;
    }
}
