using UAM.Input.Linux.Native;

namespace UAM.Input.Linux;

/// <summary>
/// Watches physical keyboards for Ctrl+Shift+X without grabbing them. Each
/// keyboard is opened read-only, so typing still reaches every application,
/// and the hotkey needs no X11 key grab or Wayland shortcut portal.
/// </summary>
internal sealed class LinuxKeyboardPanicWatcher : IDisposable
{
    public const string HotkeyText = "Ctrl+Shift+X";

    private readonly List<int> _descriptors = [];

    private readonly Action _onTrigger;

    private Thread? _thread;

    private volatile bool _stopping;

    private volatile bool _disposed;

    private bool _ctrlHeld;

    private bool _shiftHeld;

    private bool _xHeld;

    private bool _fired;

    private LinuxKeyboardPanicWatcher(Action onTrigger)
    {
        _onTrigger = onTrigger;
    }

    /// <summary>True when at least one keyboard is readable.</summary>
    public bool IsReady => _descriptors.Count > 0;

    /// <summary>
    /// Starts a watcher, or returns null when no keyboard can be read. A null
    /// watcher is not an error: the Settings button is still the panic route.
    /// </summary>
    public static LinuxKeyboardPanicWatcher? TryCreate(Action onTrigger)
    {
        ArgumentNullException.ThrowIfNull(onTrigger);

        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var watcher = new LinuxKeyboardPanicWatcher(onTrigger);

        foreach (var path in KeyboardPaths())
        {
            var descriptor = LinuxNative.Open(
                path,
                LinuxNative.ORdonly | LinuxNative.ONonblock);

            if (descriptor < 0)
            {
                continue;
            }

            if (!SupportsHotkey(descriptor))
            {
                LinuxNative.Close(descriptor);
                continue;
            }

            watcher._descriptors.Add(descriptor);
        }

        if (watcher._descriptors.Count == 0)
        {
            return null;
        }

        watcher._thread = new Thread(watcher.ReadLoop)
        {
            IsBackground = true,
            Name = "UAM panic hotkey"
        };

        watcher._thread.Start();
        return watcher;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopping = true;

        if (_thread is { } thread && thread != Thread.CurrentThread)
        {
            thread.Join(500);
        }

        foreach (var descriptor in _descriptors)
        {
            LinuxNative.Close(descriptor);
        }

        _descriptors.Clear();
    }

    private static IEnumerable<string> KeyboardPaths()
    {
        string[] paths;

        try
        {
            paths = Directory.GetFiles(
                EvdevMouseEnumerator.DeviceDirectory,
                "event*");
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            DirectoryNotFoundException)
        {
            return [];
        }

        Array.Sort(paths, StringComparer.Ordinal);
        return paths;
    }

    /// <summary>
    /// A keyboard must report the three hotkey keys. The check uses the key
    /// bits only, so a mouse with side buttons is not chosen.
    /// </summary>
    private static bool SupportsHotkey(int descriptor)
    {
        var keys = new byte[96];

        if (LinuxNative.IoctlBytes(
                descriptor,
                LinuxNative.EvIocGBit(LinuxNative.EvKey, keys.Length),
                keys) < 0)
        {
            return false;
        }

        return HasBit(keys, LinuxNative.KeyLeftCtrl) &&
               HasBit(keys, LinuxNative.KeyLeftShift) &&
               HasBit(keys, LinuxNative.KeyX);
    }

    private static bool HasBit(byte[] bits, int bit)
    {
        var index = bit >> 3;

        return index < bits.Length && (bits[index] & (1 << (bit & 7))) != 0;
    }

    private void ReadLoop()
    {
        var pollFds = new LinuxNative.PollFd[_descriptors.Count];

        for (var index = 0; index < _descriptors.Count; index++)
        {
            pollFds[index] = new LinuxNative.PollFd
            {
                FileDescriptor = _descriptors[index],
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

            foreach (var descriptor in pollFds)
            {
                if ((descriptor.Revents & LinuxNative.PollIn) == 0)
                {
                    continue;
                }

                Read(descriptor.FileDescriptor, buffer);
            }
        }
    }

    private void Read(int descriptor, byte[] buffer)
    {
        while (!_stopping)
        {
            var count = LinuxNative.Read(descriptor, buffer, (nuint)buffer.Length);

            if (count <= 0)
            {
                return;
            }

            var events = System.Runtime.InteropServices.MemoryMarshal
                .Cast<byte, LinuxNative.RawInputEvent>(
                    buffer.AsSpan(0, (int)count));

            foreach (var value in events)
            {
                if (value.Type == LinuxNative.EvKey)
                {
                    HandleKey(value.Code, value.Value);
                }
            }
        }
    }

    private void HandleKey(ushort code, int value)
    {
        var pressed = value != 0;

        switch (code)
        {
            case LinuxNative.KeyLeftCtrl:
            case LinuxNative.KeyRightCtrl:
                _ctrlHeld = pressed;
                return;
            case LinuxNative.KeyLeftShift:
            case LinuxNative.KeyRightShift:
                _shiftHeld = pressed;
                return;
            case LinuxNative.KeyX:
                _xHeld = pressed;
                break;
            default:
                return;
        }

        if (!_xHeld)
        {
            // The next press of X may fire again.
            _fired = false;
            return;
        }

        if (_ctrlHeld && _shiftHeld && !_fired)
        {
            _fired = true;
            _onTrigger();
        }
    }
}
