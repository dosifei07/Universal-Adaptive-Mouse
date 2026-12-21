namespace UAM.Input;

/// <summary>
/// Optional physical left-button capture for the experimental game feedback
/// calibration. It reads only physical button press and release events and
/// never grabs, transforms or injects input. Injected/synthetic events must
/// not be reported.
/// </summary>
public interface IPhysicalTriggerSource : IAsyncDisposable
{
    Task StartAsync(
        Action<bool> onButton,
        CancellationToken cancellationToken = default);
}
