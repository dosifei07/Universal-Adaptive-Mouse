namespace UAM.Core.Models;

/// <summary>
/// Aggregate view of a stored training session.
/// </summary>
public sealed record TrainingSessionSummary
{
    public required string SessionId { get; init; }

    public required string GameId { get; init; }

    public required string ScenarioId { get; init; }

    public string? ParticipantId { get; init; }

    public string? StudyId { get; init; }

    public double? GainWindowMilliseconds { get; init; }

    public DateTime FirstObservationUtc { get; init; }

    public DateTime LastObservationUtc { get; init; }

    public int ObservationCount { get; init; }

    /// <summary>Rows in this session carrying an exclusion tag.</summary>
    public int ExcludedObservationCount { get; init; }

    public bool HasExclusions => ExcludedObservationCount > 0;

    /// <summary>True when every stored row of the session is tagged.</summary>
    public bool IsExcluded =>
        ObservationCount > 0 && ExcludedObservationCount >= ObservationCount;
}
