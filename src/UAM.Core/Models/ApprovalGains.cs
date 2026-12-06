namespace UAM.Core.Models;

/// <summary>
/// Where the gains stored in an <see cref="ApprovedProfile"/> came from. A
/// recommendation approved verbatim is <see cref="Recommended"/>; gains the
/// user overrode before approving (or edited afterwards) are
/// <see cref="Custom"/>.
/// </summary>
public enum ApprovedGainBasis
{
    Recommended,

    Custom
}

/// <summary>
/// Gain values the user supplied at approval time instead of accepting the
/// recommendation verbatim. Only gains the proposed profile already carries may
/// be overridden; the approver rejects anything else, so an override can never
/// introduce a direction or speed band that was not measured.
/// </summary>
public sealed record GainOverrides
{
    public required IReadOnlyDictionary<int, double> DirectionalGains { get; init; }

    public required IReadOnlyDictionary<SpeedBand, double> SpeedGains { get; init; }
}
