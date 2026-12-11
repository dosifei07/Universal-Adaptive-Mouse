using UAM.Input.Linux.Native;

namespace UAM.Input.Linux;

/// <summary>
/// One grabbed physical mouse: its descriptor, its frame batcher and its gain
/// model. Each device keeps its own sub-pixel remainder, so two mice never
/// share a carried fraction of a pixel.
/// </summary>
internal sealed class MouseChannel : IDisposable
{
    private readonly EvdevFrameBatcher _batcher = new();

    private readonly IGainTransform _transform;

    private int _descriptor;

    private MouseChannel(
        int descriptor,
        string name,
        InputTransformationRequest request)
    {
        _descriptor = descriptor;
        Name = name;
        _transform = request.GainMode == InputGainMode.EightSector
            ? new SectorGainTransform(request.SectorGainsAsProfile())
            : new SimpleGainTransform(
                request.HorizontalGain,
                request.VerticalGain);
    }

    public string Name { get; }

    public int Descriptor => _descriptor;

    /// <summary>
    /// Opens the device and grabs it exclusively, so the compositor stops
    /// reading the physical packets. Returns null when another process holds
    /// the device or the open fails.
    /// </summary>
    public static MouseChannel? Open(
        EvdevMouseDevice device,
        InputTransformationRequest request)
    {
        var descriptor = LinuxNative.Open(
            device.Path,
            LinuxNative.ORdonly | LinuxNative.ONonblock);

        if (descriptor < 0)
        {
            return null;
        }

        var grab = 1;

        if (LinuxNative.IoctlInt(descriptor, LinuxNative.EvIocGrab, ref grab) < 0)
        {
            LinuxNative.Close(descriptor);
            return null;
        }

        return new MouseChannel(descriptor, device.Name, request);
    }

    public LinuxInputFrame? Append(LinuxInputEvent value) => _batcher.Append(value);

    /// <summary>Scales one frame's movement and returns whole-device counts.</summary>
    public (int X, int Y) Transform(int deltaX, int deltaY) =>
        _transform.Apply(deltaX, deltaY);

    /// <summary>Drops the carried sub-pixel remainder after a mode change.</summary>
    public void Reset() => _transform.Reset();

    public void Dispose()
    {
        if (_descriptor < 0)
        {
            return;
        }

        // Releasing the grab returns the physical device to the compositor.
        var release = 0;
        LinuxNative.IoctlInt(_descriptor, LinuxNative.EvIocGrab, ref release);
        LinuxNative.Close(_descriptor);
        _descriptor = -1;
    }
}
