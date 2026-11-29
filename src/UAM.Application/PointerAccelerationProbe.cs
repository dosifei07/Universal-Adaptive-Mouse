using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// Reads the operating system's pointer-acceleration setting. Protocol section
/// 5 requires it to be off, and every session records the observed state even
/// when the platform cannot report it.
/// </summary>
public interface IPointerAccelerationProbe
{
    PointerAccelerationState Read();
}

/// <summary>
/// Probe for headless and Linux desktops. It reads
/// <c>UAM_POINTER_ACCELERATION</c> (<c>on</c> or <c>off</c>); anything else is
/// reported as unknown rather than guessed.
/// </summary>
public sealed class EnvironmentPointerAccelerationProbe
    : IPointerAccelerationProbe
{
    public const string VariableName = "UAM_POINTER_ACCELERATION";

    public PointerAccelerationState Read()
    {
        var value = Environment
            .GetEnvironmentVariable(VariableName)?
            .Trim()
            .ToLowerInvariant();

        return value switch
        {
            "on" or "enabled" or "1" or "true" =>
                PointerAccelerationState.Enabled,
            "off" or "disabled" or "0" or "false" =>
                PointerAccelerationState.Disabled,
            _ => PointerAccelerationState.Unknown
        };
    }
}
