using UAM.Core.Models;
using UAM.Desktop.Shared.Formatting;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Display wrapper for a stored recommendation. Approvability comes from the
/// domain record itself (<see cref="StoredRecommendation.CanApprove"/>); the
/// view model never decides it independently.
/// </summary>
public sealed class RecommendationItemViewModel
{
    public RecommendationItemViewModel(StoredRecommendation stored)
    {
        ArgumentNullException.ThrowIfNull(stored);

        Stored = stored;

        DirectionalGains = GainRowViewModel.DirectionalRows(
            stored.Recommendation.ProposedProfile.DirectionalGains);
        SpeedGains = GainRowViewModel.SpeedRows(
            stored.Recommendation.ProposedProfile.SpeedGains);
    }

    public StoredRecommendation Stored { get; }

    public string Id => Stored.Id;

    public string GameId => Stored.GameId;

    public RecommendationStatus Status => Stored.Status;

    public string StatusText => UamFormat.Status(Stored.Status);

    public bool IsPending => Stored.Status == RecommendationStatus.Pending;

    public bool IsActionable => Stored.Recommendation.IsActionable;

    public bool CanApprove => Stored.CanApprove;

    public string ConfidenceText => UamFormat.Confidence(Stored.Recommendation.Confidence);

    public string Reason => Stored.Recommendation.Reason;

    public RecommendationEvidence? Evidence => Stored.Recommendation.Evidence;

    public bool HasEvidence => Evidence is not null;

    public string EvidenceSummary => Evidence?.Summary ?? string.Empty;

    public string TrackingQualityText => Evidence is null
        ? string.Empty
        : $"Tracking quality: {Evidence.TrackingQuality}";

    public string PriorInfluenceText => Evidence is null
        ? string.Empty
        : $"Leave-one-game prior influence: {Evidence.PriorInfluenceShare:P0} " +
          $"of the blend on average ({Evidence.PriorObservationCount} prior " +
          $"row(s), {Evidence.PriorSessionCount} session(s); " +
          $"{Evidence.GameObservationCount} game row(s), " +
          $"{Evidence.GameSessionCount} session(s)).";

    public string ContributingGamesText => Evidence is null
        ? string.Empty
        : Evidence.ContributingGames.Count == 0
            ? "Contributing games: not recorded for this recommendation."
            : "Contributing games: " + string.Join(", ", Evidence.ContributingGames
                .Select(x => $"{x.GameId} ({x.SessionCount} session(s), " +
                    $"{x.ObservationCount} row(s))"));

    public IReadOnlyList<RecommendationEvidenceRowViewModel> EvidenceRows =>
        Evidence is null
            ? []
            : Evidence.Estimates
                .Select(x => new RecommendationEvidenceRowViewModel(x))
                .ToList();

    public string CreatedText => UamFormat.Date(Stored.Recommendation.CreatedAtUtc);

    public string DecidedText => UamFormat.Date(Stored.DecidedAtUtc);

    public string? DecisionNote => Stored.DecisionNote;

    public bool HasDecision => Stored.DecidedAtUtc is not null;

    public IReadOnlyList<GainRowViewModel> DirectionalGains { get; }

    public IReadOnlyList<GainRowViewModel> SpeedGains { get; }

    public string Summary => $"{GameId} · {StatusText} · {CreatedText}";
}

/// <summary>Display projection of one estimate row in the evidence panel.</summary>
public sealed class RecommendationEvidenceRowViewModel
{
    public RecommendationEvidenceRowViewModel(RecommendationEstimateEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        Evidence = evidence;
    }

    public RecommendationEstimateEvidence Evidence { get; }

    public string Label => Evidence.Label;

    public string SampleCountsText =>
        $"game {Evidence.GameSampleCount} row(s)/{Evidence.GameSessionCount} " +
        $"session(s), prior {Evidence.PriorSampleCount} row(s)/" +
        $"{Evidence.PriorSessionCount} session(s)";

    public string PriorInfluenceText =>
        $"prior share {Evidence.PriorWeightShare:P0}";

    public string BlendedText =>
        $"error {Evidence.BlendedError:+0.000;-0.000;0.000}";

    public string ConfidenceText =>
        $"confidence {Evidence.CalibratedConfidence:P0} " +
        $"(sample-based {Evidence.BaseConfidence:P0})";

    public string QualityText =>
        $"variance {Evidence.Variance:0.0000}, reliability " +
        $"{Evidence.CrossSessionReliability:0.00}";

    public string GainText =>
        $"gain {Evidence.Gain:0.000}x" +
        (Evidence.Adjusted ? " (adjusted)" : " (no change)");
}
