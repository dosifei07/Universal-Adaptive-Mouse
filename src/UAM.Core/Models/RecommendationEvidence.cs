namespace UAM.Core.Models;

/// <summary>
/// One game's contribution to a recommendation's evidence: which sessions and
/// rows informed the model.
/// </summary>
public sealed record GameContribution
{
    public required string GameId { get; init; }

    public int SessionCount { get; init; }

    public int ObservationCount { get; init; }
}

/// <summary>
/// One direction or speed-band row in the evidence behind a recommendation.
/// The row keeps the game estimate, the leave-one-game prior estimate and the
/// blended value separate so the user can see what each contributed.
/// </summary>
public sealed record RecommendationEstimateEvidence
{
    /// <summary>"direction" or "speed".</summary>
    public required string Kind { get; init; }

    public required string Label { get; init; }

    public int? Sector { get; init; }

    public SpeedBand? Band { get; init; }

    public int GameSampleCount { get; init; }

    public int GameSessionCount { get; init; }

    public int PriorSampleCount { get; init; }

    public int PriorSessionCount { get; init; }

    public double? GameError { get; init; }

    public double? PriorError { get; init; }

    public double BlendedError { get; init; }

    public double? GameConfidence { get; init; }

    public double? PriorConfidence { get; init; }

    /// <summary>Sample-count-based blended confidence before quality adjustment.</summary>
    public double BaseConfidence { get; init; }

    /// <summary>
    /// Confidence after accounting for dispersion and cross-session tracking
    /// quality, not just sample count.
    /// </summary>
    public double CalibratedConfidence { get; init; }

    /// <summary>Population variance of signed error in the game bucket.</summary>
    public double Variance { get; init; }

    /// <summary>Cross-session reliability in [0, 1].</summary>
    public double CrossSessionReliability { get; init; }

    /// <summary>Share of the blended error that came from the leave-one-game prior.</summary>
    public double PriorWeightShare { get; init; }

    /// <summary>Share of the blended error that came from the selected game.</summary>
    public double GameWeightShare { get; init; }

    public double Gain { get; init; }

    public double Adjustment => Gain - 1.0;

    public bool Adjusted { get; init; }
}

/// <summary>
/// Complete explanation behind one recommendation: contributing games and
/// sessions, leave-one-game prior influence, sample counts, dispersion,
/// tracking quality and the per-estimate gains.
/// </summary>
public sealed record RecommendationEvidence
{
    public IReadOnlyList<RecommendationEstimateEvidence> Estimates { get; init; } = [];

    public IReadOnlyList<GameContribution> ContributingGames { get; init; } = [];

    public int GameObservationCount { get; init; }

    public int GameSessionCount { get; init; }

    public int PriorObservationCount { get; init; }

    public int PriorSessionCount { get; init; }

    /// <summary>Average share of the blend supplied by the leave-one-game prior.</summary>
    public double PriorInfluenceShare { get; init; }

    /// <summary>Mean cross-session reliability across estimates with game data.</summary>
    public double MeanCrossSessionReliability { get; init; }

    /// <summary>Mean variance (dispersion) across estimates with game data.</summary>
    public double MeanVariance { get; init; }

    /// <summary>Short human-readable assessment of tracking quality.</summary>
    public string TrackingQuality { get; init; } = "";

    public string Summary { get; init; } = "";
}
