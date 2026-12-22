using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace UAM.Input.Windows;

/// <summary>
/// Item 4: read-only passive monitoring on Windows. A low-level mouse hook
/// observes movement and always returns to <c>CallNextHookEx</c>, so no
/// movement, button or wheel event is ever swallowed, injected or changed.
/// Injected movement (including UAM's own transformation output) is ignored so
/// the monitor never records synthetic input. The hook lives only while the
/// source is read and is removed when monitoring stops.
/// </summary>
public sealed class WindowsPassiveMouseSource : IMouseInputSource, IAsyncDisposable
{
    private static readonly InputDeviceInfo Device = new()
    {
        DeviceId = "windows-pointer",
        Name = "Windows pointer (low-level hook)",
        CoordinateSystem = InputCoordinateSystem.ScreenDown
    };

    private readonly object _gate = new();
    private Channel<PhysicalMouseSample>? _samples;
    private WindowsLowLevelMouseHook? _hook;
    private long _sequence;
    private long _dropped;
    private long _ignoredInjected;
    private int _lastX;
    private int _lastY;
    private bool _hasLast;
    private bool _disposed;

    /// <summary>Samples dropped because the reader stopped consuming them.</summary>
    public long DroppedSamples => Interlocked.Read(ref _dropped);

    /// <summary>Injected movement events that were seen and ignored.</summary>
    public long IgnoredInjectedEvents => Interlocked.Read(ref _ignoredInjected);

    public async IAsyncEnumerable<PhysicalMouseSample> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException(
                "Passive monitoring on this build uses the Windows low-level " +
                "mouse hook, which is available only on Windows.");
        }

        Channel<PhysicalMouseSample> channel;
        WindowsLowLevelMouseHook hook;

        lock (_gate)
        {
            if (_hook is not null)
            {
                throw new InvalidOperationException(
                    "Passive monitoring is already running.");
            }

            channel = Channel.CreateUnbounded<PhysicalMouseSample>(
                new UnboundedChannelOptions
                {
                    SingleReader = true,
                    SingleWriter = false
                });
            _samples = channel;
            _hasLast = false;
            hook = new WindowsLowLevelMouseHook(OnMove);

            try
            {
                // StartAsync must finish installing the hook before the first
                // sample can arrive. It returns quickly; awaiting outside the
                // lock avoids blocking a concurrent dispose.
            }
            catch
            {
                _samples = null;
                throw;
            }
        }

        try
        {
            await hook.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            hook.Dispose();

            lock (_gate)
            {
                _samples = null;
            }

            throw new InvalidOperationException(
                "Passive monitoring could not start the read-only mouse hook: " +
                exception.Message,
                exception);
        }

        lock (_gate)
        {
            _hook = hook;
        }

        try
        {
            await foreach (var sample in channel.Reader
                .ReadAllAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                yield return sample;
            }
        }
        finally
        {
            channel.Writer.TryComplete();

            lock (_gate)
            {
                _hook = null;
                _samples = null;
            }

            // Disposing unhooks and ends the hook thread. No input state was
            // ever modified while the hook existed.
            hook.Dispose();
        }
    }

    private bool OnMove(int x, int y, bool injected)
    {
        // The return value is always false: the event is passed through
        // untouched whether or not it is recorded.
        if (injected)
        {
            Interlocked.Increment(ref _ignoredInjected);
            return false;
        }

        if (_hasLast)
        {
            var deltaX = x - _lastX;
            var deltaY = y - _lastY;

            if (deltaX != 0 || deltaY != 0)
            {
                var sample = new PhysicalMouseSample
                {
                    TimestampUtc = DateTime.UtcNow,
                    DeltaX = deltaX,
                    DeltaY = deltaY,
                    Device = Device,
                    Sequence = Interlocked.Increment(ref _sequence)
                };

                var writer = _samples?.Writer;

                if (writer is null || !writer.TryWrite(sample))
                {
                    Interlocked.Increment(ref _dropped);
                }
            }
        }

        _lastX = x;
        _lastY = y;
        _hasLast = true;
        return false;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        WindowsLowLevelMouseHook? hook;

        lock (_gate)
        {
            hook = _hook;
            _samples?.Writer.TryComplete();
            _hook = null;
        }

        hook?.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// The Windows passive monitoring factory. Detection does not install a hook:
/// it only reports what the source will do when the user starts monitoring.
/// </summary>
public sealed class WindowsPassiveMouseSourceFactory : IPassiveMouseSourceFactory
{
    public PassiveInputSourceStatus Status { get; } = Detect();

    public IMouseInputSource Create()
    {
        if (!Status.IsAvailable)
        {
            throw new InvalidOperationException(Status.Detail);
        }

        return new WindowsPassiveMouseSource();
    }

    public static PassiveInputSourceStatus Detect()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new PassiveInputSourceStatus
            {
                Platform = "other",
                IsAvailable = false,
                Detail =
                    "Passive monitoring on this build uses the Windows " +
                    "read-only mouse hook and Linux evdev. This host is " +
                    "neither Windows nor Linux."
            };
        }

        return new PassiveInputSourceStatus
        {
            Platform = "windows",
            IsAvailable = true,
            Detail =
                "Read-only Windows low-level mouse hook. Movement is " +
                "observed and passed through untouched: no movement, button " +
                "or wheel event is blocked, injected or changed, and no " +
                "Experimental Mode or application boundary is needed."
        };
    }
}
