using System.Runtime.InteropServices;
using UAM.Input.Linux.Native;

namespace UAM.Input.Linux;

/// <summary>
/// Reads physical left-button press and release events from the first
/// readable evdev mouse for calibration. It never grabs the device and does
/// not transform or inject input. UAM's own virtual mouse is skipped by the
/// enumerator, so injected clicks are never seen as trigger pulls.
/// </summary>
public sealed class LinuxPhysicalTriggerSource : IPhysicalTriggerSource
{
    private readonly object _gate = new();
    private Thread? _thread;
    private int _descriptor = -1;
    private volatile bool _stopping;
    private bool _disposed;

    public Task StartAsync(
        Action<bool> onButton,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onButton);

        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(LinuxPhysicalTriggerSource));
        }

        if (!OperatingSystem.IsLinux())
        {
            throw new InvalidOperationException(
                "Physical trigger capture is available only on Linux for " +
                "this source.");
        }

        var devices = EvdevMouseEnumerator.Find(out var refused);
        var device = devices.FirstOrDefault();

        if (device is null)
        {
            throw new InvalidOperationException(
                refused > 0
                    ? "No physical mouse can be opened. Install " +
                      "99-uam-input.rules and add your user to the input group."
                    : "No physical mouse was found under /dev/input.");
        }

        var descriptor = LinuxNative.Open(
            device.Path,
            LinuxNative.ORdonly | LinuxNative.ONonblock);

        if (descriptor < 0)
        {
            throw new InvalidOperationException(
                $"The physical mouse '{device.Name}' could not be opened: " +
                LinuxNative.LastErrorText());
        }

        lock (_gate)
        {
            _descriptor = descriptor;
            _stopping = false;
            _thread = new Thread(() => ReadLoop(descriptor, onButton))
            {
                IsBackground = true,
                Name = "uam-calibration-trigger"
            };
            _thread.Start();
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _stopping = true;
        Thread? thread;

        lock (_gate)
        {
            thread = _thread;
            _thread = null;
        }

        thread?.Join(TimeSpan.FromMilliseconds(500));

        // The reader closes the descriptor on exit; closing here as a fallback
        // keeps dispose safe even if the thread did not start.
        var descriptor = Interlocked.Exchange(ref _descriptor, -1);

        if (descriptor >= 0)
        {
            LinuxNative.Close(descriptor);
        }

        return ValueTask.CompletedTask;
    }

    private void ReadLoop(int descriptor, Action<bool> onButton)
    {
        var poll = new[] { new LinuxNative.PollFd
        {
            FileDescriptor = descriptor,
            Events = LinuxNative.PollIn
        } };
        var buffer = new byte[LinuxNative.EventStructSize * 64];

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
                    if (record.Type != LinuxNative.EvKey ||
                        record.Code != LinuxNative.BtnLeft)
                    {
                        continue;
                    }

                    if (record.Value == 1)
                    {
                        onButton(true);
                    }
                    else if (record.Value == 0)
                    {
                        onButton(false);
                    }
                }
            }
        }
        catch
        {
            // A calibration trigger source must never escape into the caller's
            // input path; stopping simply ends calibration listening.
        }
        finally
        {
            var current = Interlocked.CompareExchange(ref _descriptor, -1, descriptor);

            if (current == descriptor)
            {
                LinuxNative.Close(descriptor);
            }
        }
    }
}
