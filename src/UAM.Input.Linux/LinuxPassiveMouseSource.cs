using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using UAM.Input.Linux.Native;

namespace UAM.Input.Linux;

/// <summary>
/// Item 4: read-only passive monitoring on Linux. The first readable physical
/// mouse is opened under <c>/dev/input/event*</c> without <c>EVIOCGRAB</c>, so
/// the kernel, libinput, X11, Wayland and games keep receiving every event
/// unchanged. Nothing is written to uinput or any device and no button, wheel
/// or movement is suppressed. UAM's own virtual mouse is skipped by the
/// enumerator, so transformed output is never recorded as physical movement.
/// </summary>
public sealed class LinuxPassiveMouseSource : IMouseInputSource, IAsyncDisposable
{
    private readonly object _gate = new();
    private Thread? _thread;
    private int _descriptor = -1;
    private volatile bool _stopping;
    private long _dropped;
    private bool _disposed;

    public long DroppedSamples => Interlocked.Read(ref _dropped);

    public async IAsyncEnumerable<PhysicalMouseSample> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!OperatingSystem.IsLinux())
        {
            throw new InvalidOperationException(
                "Passive monitoring on this build uses Linux evdev, which is " +
                "available only on Linux.");
        }

        var devices = EvdevMouseEnumerator.Find(out var refused);
        var device = devices.FirstOrDefault();

        if (device is null)
        {
            throw new InvalidOperationException(
                refused > 0
                    ? "No physical mouse can be opened for passive monitoring. " +
                      "Install 99-uam-input.rules and add your user to the " +
                      "input group (sudo usermod -aG input $USER), then log " +
                      "out and back in."
                    : "No physical mouse was found under /dev/input.");
        }

        // O_RDONLY without EVIOCGRAB: reading never takes the device away
        // from the desktop or from a game.
        var descriptor = LinuxNative.Open(
            device.Path,
            LinuxNative.ORdonly | LinuxNative.ONonblock);

        if (descriptor < 0)
        {
            throw new InvalidOperationException(
                $"The physical mouse '{device.Name}' could not be opened for " +
                $"passive monitoring: {LinuxNative.LastErrorText()}");
        }

        var channel = Channel.CreateUnbounded<PhysicalMouseSample>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = true
            });

        lock (_gate)
        {
            if (_thread is not null)
            {
                LinuxNative.Close(descriptor);
                throw new InvalidOperationException(
                    "Passive monitoring is already running.");
            }

            _descriptor = descriptor;
            _stopping = false;
            _thread = new Thread(() => ReadLoop(descriptor, device, channel.Writer))
            {
                IsBackground = true,
                Name = "uam-passive-monitor"
            };
            _thread.Start();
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
            _stopping = true;
            channel.Writer.TryComplete();
            Thread? thread;

            lock (_gate)
            {
                thread = _thread;
                _thread = null;
            }

            thread?.Join(TimeSpan.FromMilliseconds(600));

            var fd = Interlocked.Exchange(ref _descriptor, -1);

            if (fd >= 0)
            {
                LinuxNative.Close(fd);
            }
        }
    }

    private void ReadLoop(
        int descriptor,
        EvdevMouseDevice device,
        ChannelWriter<PhysicalMouseSample> writer)
    {
        var poll = new[]
        {
            new LinuxNative.PollFd
            {
                FileDescriptor = descriptor,
                Events = LinuxNative.PollIn
            }
        };
        var buffer = new byte[LinuxNative.EventStructSize * 64];
        var deviceInfo = new InputDeviceInfo
        {
            DeviceId = device.Path,
            Name = device.Name,
            CoordinateSystem = InputCoordinateSystem.ScreenDown
        };
        var deltaX = 0;
        var deltaY = 0;
        long sequence = 0;

        try
        {
            while (!_stopping)
            {
                var ready = LinuxNative.Poll(poll, 1, 200);

                if (ready <= 0)
                {
                    continue;
                }

                var count = LinuxNative.Read(descriptor, buffer, (nuint)buffer.Length);

                if (count <= 0)
                {
                    return;
                }

                var records = MemoryMarshal.Cast<byte, LinuxNative.RawInputEvent>(
                    buffer.AsSpan(0, (int)count));

                foreach (var record in records)
                {
                    if (record.Type == LinuxNative.EvRel)
                    {
                        if (record.Code == LinuxNative.RelX)
                        {
                            deltaX += record.Value;
                        }
                        else if (record.Code == LinuxNative.RelY)
                        {
                            deltaY += record.Value;
                        }

                        continue;
                    }

                    if (record.Type != LinuxNative.EvSyn)
                    {
                        // Buttons and wheel are observed as "not movement" and
                        // left entirely to the desktop.
                        continue;
                    }

                    if (record.Code == LinuxNative.SynDropped)
                    {
                        deltaX = 0;
                        deltaY = 0;
                        continue;
                    }

                    if (record.Code != LinuxNative.SynReport)
                    {
                        continue;
                    }

                    if (deltaX != 0 || deltaY != 0)
                    {
                        var sample = new PhysicalMouseSample
                        {
                            TimestampUtc = DateTime.UtcNow,
                            DeltaX = deltaX,
                            DeltaY = deltaY,
                            Device = deviceInfo,
                            Sequence = ++sequence
                        };

                        if (!writer.TryWrite(sample))
                        {
                            Interlocked.Increment(ref _dropped);
                        }
                    }

                    deltaX = 0;
                    deltaY = 0;
                }
            }
        }
        catch
        {
            // A passive reader must never escape into the caller's input path.
            // Stopping simply ends monitoring.
        }
        finally
        {
            writer.TryComplete();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _stopping = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// The Linux passive monitoring factory. Detection opens each candidate only
/// to identify it and closes it again; it never grabs a device, so it can run
/// while the page is built.
/// </summary>
public sealed class LinuxPassiveMouseSourceFactory : IPassiveMouseSourceFactory
{
    public PassiveInputSourceStatus Status { get; } = Detect();

    public IMouseInputSource Create()
    {
        if (!Status.IsAvailable)
        {
            throw new InvalidOperationException(Status.Detail);
        }

        return new LinuxPassiveMouseSource();
    }

    public static PassiveInputSourceStatus Detect()
    {
        if (!OperatingSystem.IsLinux())
        {
            return new PassiveInputSourceStatus
            {
                Platform = "other",
                IsAvailable = false,
                Detail =
                    "Passive monitoring on this build uses the Linux evdev " +
                    "read-only source and the Windows mouse hook. This host " +
                    "is neither Linux nor Windows."
            };
        }

        var mice = EvdevMouseEnumerator.Find(out var refused);

        if (mice.Count == 0)
        {
            return new PassiveInputSourceStatus
            {
                Platform = "linux",
                IsAvailable = false,
                Detail = refused > 0
                    ? "No physical mouse can be opened for passive " +
                      "monitoring. Install 99-uam-input.rules and add your " +
                      "user to the input group, then log out and back in."
                    : "No physical mouse was found under /dev/input."
            };
        }

        return new PassiveInputSourceStatus
        {
            Platform = "linux",
            IsAvailable = true,
            Detail =
                $"Read-only evdev source ({mice.Count} mouse(s) visible). " +
                "The device is opened without EVIOCGRAB: every event reaches " +
                "the desktop and games unchanged, nothing is written to " +
                "uinput, and no Experimental Mode or boundary is needed."
        };
    }
}
