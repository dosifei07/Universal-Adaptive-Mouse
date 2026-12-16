namespace UAM.Input;

/// <summary>
/// Lists the applications currently running so the boundary picker can offer
/// a searchable list beside current-window detection and manual entry. It only
/// reads process names; it never starts or changes input.
/// </summary>
public interface IRunningApplicationCatalog
{
    /// <summary>
    /// Process names of running applications, distinct ignoring case and
    /// sorted. Empty when the host cannot list them.
    /// </summary>
    IReadOnlyList<string> ListProcessNames();
}

/// <summary>Used where no process catalog exists.</summary>
public sealed class EmptyRunningApplicationCatalog : IRunningApplicationCatalog
{
    public IReadOnlyList<string> ListProcessNames() => [];
}
