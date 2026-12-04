using UAM.Core.Models;

namespace UAM.Analytics;

public sealed record LeaveOneSessionOutResult
{
    public required string PlayerId { get; init; }

    /// <summary>The session that was excluded from the prior model.</summary>
    public required string HeldOutSessionId { get; init; }

    /// <summary>
    /// The held-out session's observations, in input order. They are returned
    /// so the caller can evaluate a prediction against data the prior never saw.
    /// </summary>
    public required IReadOnlyList<TrainingObservation> HeldOutObservations { get; init; }

    /// <summary>
    /// Model fitted only from the other sessions. Its timestamp is the latest
    /// contributing observation, so the result is deterministic.
    /// </summary>
    public required PlayerModel PriorModel { get; init; }
}

/// <summary>
/// Builds evaluation priors that never include the session being evaluated
/// (protocol section 14.6). The method is pure: it does not mutate its input
/// and identical input always produces identical estimates.
/// </summary>
public static class LeaveOneSessionOut
{
    public static LeaveOneSessionOutResult BuildPriors(
        string playerId,
        string heldOutSessionId,
        IEnumerable<TrainingObservation> observations,
        PerformanceAnalyzer? analyzer = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(heldOutSessionId);
        ArgumentNullException.ThrowIfNull(observations);

        analyzer ??= new PerformanceAnalyzer();

        var all = observations.ToList();
        var heldOut = all
            .Where(x => string.Equals(
                x.SessionId,
                heldOutSessionId,
                StringComparison.Ordinal))
            .ToList();

        if (heldOut.Count == 0)
        {
            throw new ArgumentException(
                $"No observation belongs to the held-out session " +
                $"'{heldOutSessionId}'.",
                nameof(heldOutSessionId));
        }

        var remaining = all
            .Where(x => !string.Equals(
                x.SessionId,
                heldOutSessionId,
                StringComparison.Ordinal))
            .ToList();

        var model = analyzer.Analyze(playerId, remaining) with
        {
            UpdatedAtUtc = remaining.Count == 0
                ? DateTime.MinValue
                : remaining.Max(x => x.TimestampUtc)
        };

        return new LeaveOneSessionOutResult
        {
            PlayerId = playerId,
            HeldOutSessionId = heldOutSessionId,
            HeldOutObservations = heldOut,
            PriorModel = model
        };
    }
}
