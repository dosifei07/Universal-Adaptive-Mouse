using System.Text;
using UAM.Input.Linux.Native;

namespace UAM.Input.Linux;

/// <summary>A physical mouse that can be opened through evdev.</summary>
public sealed record EvdevMouseDevice
{
    public required string Path { get; init; }

    public required string Name { get; init; }

    public bool HasWheel { get; init; }

    public bool HasHorizontalWheel { get; init; }

    /// <summary>Every key the device reports, including its side buttons.</summary>
    public IReadOnlyList<ushort> Keys { get; init; } = [];

    /// <summary>Every relative axis the device reports.</summary>
    public IReadOnlyList<ushort> RelativeAxes { get; init; } = [];
}

/// <summary>
/// Finds real mice under <c>/dev/input/event*</c>. A device must report
/// <c>EV_REL</c> with <c>REL_X</c> and <c>REL_Y</c>, and <c>EV_KEY</c> with
/// <c>BTN_LEFT</c>, so a keyboard or an accelerometer is never chosen. UAM's
/// own virtual device is skipped, so the transformation cannot read its own
/// output and loop.
/// </summary>
public static class EvdevMouseEnumerator
{
    public const string DeviceDirectory = "/dev/input";

    /// <summary>Readable mice in a stable path order.</summary>
    public static IReadOnlyList<EvdevMouseDevice> Find(out int refused)
    {
        refused = 0;
        var devices = new List<EvdevMouseDevice>();

        if (!OperatingSystem.IsLinux())
        {
            return devices;
        }

        string[] paths;

        try
        {
            paths = Directory.GetFiles(DeviceDirectory, "event*");
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            DirectoryNotFoundException)
        {
            return devices;
        }

        Array.Sort(paths, StringComparer.Ordinal);

        foreach (var path in paths)
        {
            var descriptor = LinuxNative.Open(
                path,
                LinuxNative.ORdonly | LinuxNative.ONonblock);

            if (descriptor < 0)
            {
                // Usually a permission problem: the user is not in the input
                // group. The caller reports the count.
                refused++;
                continue;
            }

            try
            {
                var name = ReadName(descriptor);

                if (name is null ||
                    string.Equals(
                        name,
                        UinputVirtualMouse.DeviceName,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                if (TryReadMouse(
                        descriptor,
                        out var hasWheel,
                        out var hasHorizontalWheel,
                        out var keys,
                        out var axes))
                {
                    devices.Add(new EvdevMouseDevice
                    {
                        Path = path,
                        Name = name,
                        HasWheel = hasWheel,
                        HasHorizontalWheel = hasHorizontalWheel,
                        Keys = keys,
                        RelativeAxes = axes
                    });
                }
            }
            finally
            {
                LinuxNative.Close(descriptor);
            }
        }

        return devices;
    }

    /// <summary>True when the device can be opened for reading right now.</summary>
    public static bool IsReadable(EvdevMouseDevice device)
    {
        var descriptor = LinuxNative.Open(device.Path, LinuxNative.ORdonly);

        if (descriptor < 0)
        {
            return false;
        }

        LinuxNative.Close(descriptor);
        return true;
    }

    private static string? ReadName(int descriptor)
    {
        var buffer = new byte[256];
        var request = LinuxNative.EvIocGName(buffer.Length);

        if (LinuxNative.IoctlBytes(descriptor, request, buffer) < 0)
        {
            return null;
        }

        var end = Array.IndexOf(buffer, (byte)0);

        if (end < 0)
        {
            end = buffer.Length;
        }

        var name = Encoding.UTF8.GetString(buffer, 0, end).Trim();
        return name.Length == 0 ? null : name;
    }

    private static bool TryReadMouse(
        int descriptor,
        out bool hasWheel,
        out bool hasHorizontalWheel,
        out IReadOnlyList<ushort> keys,
        out IReadOnlyList<ushort> relativeAxes)
    {
        hasWheel = false;
        hasHorizontalWheel = false;
        keys = [];
        relativeAxes = [];

        // EV_MAX is 0x1f, so 8 bytes cover every event type.
        var eventTypes = new byte[8];

        if (LinuxNative.IoctlBytes(
                descriptor,
                LinuxNative.EvIocGBit(0, eventTypes.Length),
                eventTypes) < 0)
        {
            return false;
        }

        if (!HasBit(eventTypes, LinuxNative.EvRel) ||
            !HasBit(eventTypes, LinuxNative.EvKey))
        {
            return false;
        }

        // REL_MAX is 0x0f, so 8 bytes cover every relative axis.
        var axes = new byte[8];

        if (LinuxNative.IoctlBytes(
                descriptor,
                LinuxNative.EvIocGBit(LinuxNative.EvRel, axes.Length),
                axes) < 0)
        {
            return false;
        }

        if (!HasBit(axes, LinuxNative.RelX) ||
            !HasBit(axes, LinuxNative.RelY))
        {
            return false;
        }

        hasWheel = HasBit(axes, LinuxNative.RelWheel);
        hasHorizontalWheel = HasBit(axes, LinuxNative.RelHWheel);

        // KEY_MAX is 0x2ff, so 96 bytes cover every key, including the buttons
        // at 0x110 and above.
        var keyBits = new byte[96];

        if (LinuxNative.IoctlBytes(
                descriptor,
                LinuxNative.EvIocGBit(LinuxNative.EvKey, keyBits.Length),
                keyBits) < 0)
        {
            return false;
        }

        if (!HasBit(keyBits, LinuxNative.BtnLeft))
        {
            return false;
        }

        keys = SetBits(keyBits, keyBits.Length * 8);
        relativeAxes = SetBits(axes, axes.Length * 8);
        return true;
    }

    private static IReadOnlyList<ushort> SetBits(byte[] bits, int limit)
    {
        var codes = new List<ushort>();

        for (var bit = 0; bit < limit; bit++)
        {
            if (HasBit(bits, bit))
            {
                codes.Add((ushort)bit);
            }
        }

        return codes;
    }

    private static bool HasBit(byte[] bits, int bit)
    {
        var index = bit >> 3;

        return index < bits.Length && (bits[index] & (1 << (bit & 7))) != 0;
    }
}
