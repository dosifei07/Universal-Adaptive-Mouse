using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.Research;

/// <summary>
/// One evaluation of a held-out session against a prior that never saw it. The
/// prior's dispersion is included so a session effect can be compared with the
/// between-session variability of the same bucket (protocol section 14.6).
/// </summary>
public sealed record SessionEvaluationReport
{
    public required string PlayerId { get; init; }

    public required string HeldOutSessionId { get; init; }

    public required IReadOnlyList<TrainingObservation> HeldOutObservations { get; init; }

    public required PlayerModel PriorModel { get; init; }

    public required DispersionReport PriorDispersion { get; init; }
}

/// <summary>
/// Research wrapper around <see cref="LeaveOneSessionOut"/>. Model-prediction
/// evaluation in this project goes through here, so it can never score a model
/// on the session that was used to fit it.
/// </summary>
public static class SessionEvaluation
{
    public static SessionEvaluationReport BuildForSession(
        string playerId,
        string heldOutSessionId,
        IEnumerable<TrainingObservation> observations,
        PerformanceAnalyzer? analyzer = null)
    {
        var priors = LeaveOneSessionOut.BuildPriors(
            playerId,
            heldOutSessionId,
            observations,
            analyzer);

        return new SessionEvaluationReport
        {
            PlayerId = playerId,
            HeldOutSessionId = priors.HeldOutSessionId,
            HeldOutObservations = priors.HeldOutObservations,
            PriorModel = priors.PriorModel,
            PriorDispersion = Dispersion.Build(priors.PriorModel)
        };
    }
}
