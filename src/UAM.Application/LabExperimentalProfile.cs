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

    /// <summary>The study this session belongs to; only the v0.4 study is allowed.</summary>
    public string StudyId { get; init; } = StudyIds.UamV04;

    public required LabGainSet Gains { get; init; }

    /// <summary>The registered gain-selection window W, in milliseconds.</summary>
    public double? GainWindowMilliseconds { get; init; }

    public required bool ParticipantConsented { get; init; }

    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;

    public string GainsHash => Gains.ComputeHash();

    /// <summary>
    /// Creates a Lab-scoped profile for one session. It records the study and
    /// the registered gain window, and the caller must confirm that this
    /// participant consented to this session. There is deliberately no member
    /// that converts the profile into a <see cref="GameProfile"/> or an
    /// approved profile.
    /// </summary>
    public static LabExperimentalProfile CreateForSession(
        string sessionId,
        string participantId,
        LabGainSet gains,
        bool participantConsented,
        string studyId,
        double gainWindowMilliseconds)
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

        if (!string.Equals(studyId, StudyIds.UamV04, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Only the v0.4 study ({StudyIds.UamV04}) may use a Lab " +
                $"experimental profile, not '{studyId}'.",
                nameof(studyId));
        }

        if (!double.IsFinite(gainWindowMilliseconds) ||
            gainWindowMilliseconds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(gainWindowMilliseconds),
                "The gain window must be finite and positive.");
        }

        return new LabExperimentalProfile
        {
            SessionId = sessionId,
            ParticipantId = participantId,
            StudyId = studyId,
            Gains = gains,
            GainWindowMilliseconds = gainWindowMilliseconds,
            ParticipantConsented = true
        };
    }

    /// <summary>
    /// Creates a Lab-scoped profile with the registered default window. Consent
    /// is per session and is not inherited from any earlier session.
    /// </summary>
    public static LabExperimentalProfile Create(
        string sessionId,
        string participantId,
        LabGainSet gains,
        bool participantConsented)
    {
        return CreateForSession(
            sessionId,
            participantId,
            gains,
            participantConsented,
            StudyIds.UamV04,
            MotionGainTransform.DefaultWindowMilliseconds);
    }

    public override string ToString()
    {
        return $"LabExperimentalProfile({SessionId}, gains {GainsHash[..8]})";
    }
}
