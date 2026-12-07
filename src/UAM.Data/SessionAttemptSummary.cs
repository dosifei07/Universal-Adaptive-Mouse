namespace UAM.Data;

/// <summary>
/// One stored session id for a participant, with enough information to decide
/// whether the attempt may be repeated. Exclusion is per observation, so a
/// session is fully excluded only when <see cref="NonExcludedObservationCount"/>
/// is zero.
/// </summary>
public sealed record SessionAttemptSummary(
    string SessionId,
    int ObservationCount,
    int NonExcludedObservationCount,
    DateTime LastObservationUtc);
