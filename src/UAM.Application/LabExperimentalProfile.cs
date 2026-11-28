using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// The Lab-scoped experimental profile. It carries the frozen gains for one
/// participant session and is intentionally not a <see cref="GameProfile"/>:
/// it has no export path and no approval path, so it cannot be turned into a
/// game profile or an exported recommendation. UAM Lab may use it only for a
/// session whose participant explicitly consented.
/// </summary>
public sealed record LabExperimentalProfile
{
    public required string SessionId { get; init; }

    public required string ParticipantId { get; init; }

    public required LabGainSet Gains { get; init; }

    public required bool ParticipantConsented { get; init; }

    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;

    public string GainsHash => Gains.ComputeHash();

    /// <summary>
    /// Creates a Lab-scoped profile. Consent is per session and is not
    /// inherited from any earlier session.
    /// </summary>
    public static LabExperimentalProfile Create(
        string sessionId,
        string participantId,
        LabGainSet gains,
        bool participantConsented)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(participantId);
        ArgumentNullException.ThrowIfNull(gains);

        if (!participantConsented)
        {
            throw new InvalidOperationException(
                "A Lab experimental profile requires explicit participant " +
                "consent for this session.");
        }

        return new LabExperimentalProfile
        {
            SessionId = sessionId,
            ParticipantId = participantId,
            Gains = gains,
            ParticipantConsented = true
        };
    }

    public override string ToString()
    {
        return $"LabExperimentalProfile({SessionId}, gains {GainsHash[..8]})";
    }
}
