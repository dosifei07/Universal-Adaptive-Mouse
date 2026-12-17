using System.Runtime.InteropServices;
using System.Text;
using UAM.Input.Linux.Native;

namespace UAM.Input.Linux;

/// <summary>
/// The virtual mouse UAM writes to. It advertises the axes and buttons of the
/// physical mice it replaces, so the compositor treats it as the same kind of
/// device and every application — including a Flatpak game that reads raw
/// input — receives the movement UAM produced.
/// </summary>
internal sealed class UinputVirtualMouse : IDisposable
{
    public const string DeviceName = "UAM Virtual Mouse";

    public const string DevicePath = "/dev/uinput";

    private readonly List<LinuxNative.RawInputEvent> _frame = [];

    private readonly HashSet<ushort> _keys;

    private readonly HashSet<ushort> _relativeAxes;

    private int _descriptor;

    private bool _disposed;

    private UinputVirtualMouse(
        int descriptor,
        HashSet<ushort> keys,
        HashSet<ushort> relativeAxes)
    {
        _descriptor = descriptor;
        _keys = keys;
        _relativeAxes = relativeAxes;
    }

    /// <summary>True when the node exists and this user may write to it.</summary>
    public static bool IsAccessible(out string detail)
    {
        if (!OperatingSystem.IsLinux())
        {
            detail = "This host is not Linux.";
            return false;
        }

        if (!File.Exists(DevicePath))
        {
            detail =
                "The uinput module is not loaded. Run: sudo modprobe uinput";
            return false;
        }

        if (LinuxNative.Access(DevicePath, LinuxNative.WOk) != 0)
        {
            detail =
                "Missing /dev/uinput permission. Install 99-uam-input.rules " +
                "and add your user to the input group.";
            return false;
        }

        detail = "uinput is available.";
        return true;
    }

    /// <summary>
    /// Opens <c>/dev/uinput</c> and creates the virtual mouse. The device
    /// mirrors the union of the physical mice's keys and axes, so a side
    /// button keeps working while a session runs. Throws
    /// <see cref="InputTransformationUnavailableException"/> with the errno
    /// text when the device cannot be created.
    /// </summary>
    public static UinputVirtualMouse Create(
        IReadOnlyCollection<EvdevMouseDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);

        var keys = new HashSet<ushort> { LinuxNative.BtnLeft };
        var axes = new HashSet<ushort>
        {
            LinuxNative.RelX,
            LinuxNative.RelY
        };

        foreach (var device in devices)
        {
            keys.UnionWith(device.Keys);
            axes.UnionWith(device.RelativeAxes);
        }

        var descriptor = LinuxNative.Open(
            DevicePath,
            LinuxNative.OWronly | LinuxNative.ONonblock);

        if (descriptor < 0)
        {
            throw new InputTransformationUnavailableException(
                $"Cannot open {DevicePath}: {LinuxNative.LastErrorText()}. " +
                "Install 99-uam-input.rules and add your user to the input " +
                "group.");
        }

        try
        {
            EnableCapabilities(descriptor, keys, axes);
            Configure(descriptor);

            if (LinuxNative.Ioctl(
                    descriptor,
                    LinuxNative.UiDevCreate,
                    0) < 0)
            {
                throw new InputTransformationUnavailableException(
                    "Cannot create the virtual mouse: " +
                    LinuxNative.LastErrorText());
            }
        }
        catch
        {
            LinuxNative.Close(descriptor);
            throw;
        }

        return new UinputVirtualMouse(descriptor, keys, axes);
    }

    /// <summary>
    /// Writes one frame: every pass-through event, the scaled movement, and a
    /// single SYN_REPORT in one write so the kernel applies them together.
    /// A key or axis the device does not advertise is dropped, because the
    /// kernel would reject the whole frame and lose the movement with it.
    /// </summary>
    public bool EmitFrame(
        IReadOnlyList<LinuxInputEvent> passThrough,
        int deltaX,
        int deltaY,
        bool hasMovement)
    {
        if (_descriptor < 0)
        {
            return false;
        }

        _frame.Clear();

        foreach (var value in passThrough)
        {
            if (!CanCarry(value))
            {
                continue;
            }

            _frame.Add(new LinuxNative.RawInputEvent
            {
                Type = value.Type,
                Code = value.Code,
                Value = value.Value
            });
        }

        if (hasMovement)
        {
            if (deltaX != 0)
            {
                _frame.Add(Relative(LinuxNative.RelX, deltaX));
            }

            if (deltaY != 0)
            {
                _frame.Add(Relative(LinuxNative.RelY, deltaY));
            }
        }

        if (_frame.Count == 0)
        {
            return true;
        }

        _frame.Add(new LinuxNative.RawInputEvent
        {
            Type = LinuxNative.EvSyn,
            Code = LinuxNative.SynReport,
            Value = 0
        });

        var bytes = new byte[_frame.Count * LinuxNative.EventStructSize];
        MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_frame)).CopyTo(bytes);

        // A short write or an error leaves the pointer where it is; the caller
        // counts the frame either way. There is no safe retry for a movement
        // that has already been swallowed from the physical device. The return
        // value lets an opted-in summary count the failed injection.
        var written = LinuxNative.Write(
            _descriptor,
            bytes,
            (nuint)bytes.Length);

        return written == bytes.Length;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_descriptor < 0)
        {
            return;
        }

        // Destroying the device releases every button it holds down, so a
        // stopped session never leaves a click stuck.
        LinuxNative.Ioctl(_descriptor, LinuxNative.UiDevDestroy, 0);
        LinuxNative.Close(_descriptor);
        _descriptor = -1;

        _keys.Clear();
        _relativeAxes.Clear();
    }

    private bool CanCarry(LinuxInputEvent value) => value.Type switch
    {
        LinuxNative.EvKey => _keys.Contains(value.Code),
        LinuxNative.EvRel => _relativeAxes.Contains(value.Code),
        _ => false
    };

    private static LinuxNative.RawInputEvent Relative(ushort code, int value) =>
        new()
        {
            Type = LinuxNative.EvRel,
            Code = code,
            Value = value
        };

    private static void EnableCapabilities(
        int descriptor,
        HashSet<ushort> keys,
        HashSet<ushort> axes)
    {
        Enable(descriptor, LinuxNative.UiSetEvBit, LinuxNative.EvSyn);
        Enable(descriptor, LinuxNative.UiSetEvBit, LinuxNative.EvKey);
        Enable(descriptor, LinuxNative.UiSetEvBit, LinuxNative.EvRel);

        foreach (var code in axes)
        {
            Enable(descriptor, LinuxNative.UiSetRelBit, code);
        }

        foreach (var code in keys)
        {
            Enable(descriptor, LinuxNative.UiSetKeyBit, code);
        }
    }

    private static void Enable(int descriptor, nuint request, ushort code)
    {
        // UI_SET_*BIT take the code itself as the ioctl argument, not a
        // pointer to it (unlike EVIOCGRAB). Passing a pointer here made the
        // kernel read an address as the bit number and reject it with EINVAL.
        if (LinuxNative.Ioctl(descriptor, request, (nint)code) < 0)
        {
            throw new InputTransformationUnavailableException(
                "Cannot describe the virtual mouse: " +
                LinuxNative.LastErrorText());
        }
    }

    private static void Configure(int descriptor)
    {
        var name = new byte[80];
        var text = Encoding.UTF8.GetBytes(DeviceName);
        Array.Copy(text, 0, name, 0, Math.Min(text.Length, name.Length - 1));

        var setup = new LinuxNative.UinputSetup
        {
            Id = new LinuxNative.InputId
            {
                BusType = LinuxNative.BusUsb,
                Vendor = 0x1209,
                Product = 0x0001,
                Version = 1
            },
            Name = name,
            FfEffectsMax = 0
        };

        if (LinuxNative.IoctlSetup(descriptor, LinuxNative.UiDevSetup, ref setup) < 0)
        {
            throw new InputTransformationUnavailableException(
                "Cannot configure the virtual mouse: " +
                LinuxNative.LastErrorText());
        }
    }
}
