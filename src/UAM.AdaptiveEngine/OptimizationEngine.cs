using UAM.Core.Models;

namespace UAM.AdaptiveEngine;

/// <summary>
/// Safety and behavior limits for the optimization engine. The defaults are
/// intentionally conservative; the engine never proposes a large jump from a
/// single analysis pass.
/// </summary>
public sealed record OptimizationEngineOptions
{
    public double MaximumAdjustment { get; init; } = 0.02;

    public double CorrectionStrength { get; init; } = 0.15;

    /// <summary>
    /// Corrections smaller than this are treated as noise and left at neutral.
    /// This keeps the approval workflow focused on meaningful changes.
    /// </summary>
    public double MinimumActionableAdjustment { get; init; } = 0.001;

    /// <summary>
    /// Pseudo-count that controls how quickly game-specific data overrides the
    /// global player model.
    /// </summary>
    public double PriorWeight { get; init; } = 30.0;

    /// <summary>
    /// Below this confidence an estimate cannot produce an adjustment.
    /// </summary>
    public double MinimumConfidence { get; init; } = 0.20;

    public int DirectionSectors { get; init; } = 8;

    public double BaseSensitivity { get; init; } = 1.0;
}

/// <summary>
/// Translates performance estimates into conservative, game-specific gain
/// recommendations. This type has no knowledge of mice, drivers, games, or
/// operating systems, which keeps the mathematics independently testable.
/// </summary>
public sealed class OptimizationEngine
{
    private const double GainEpsilon = 1e-12;

    private readonly OptimizationEngineOptions _options;

    public OptimizationEngine(OptimizationEngineOptions? options = null)
    {
        _options = options ?? new OptimizationEngineOptions();

        if (_options.MaximumAdjustment <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "MaximumAdjustment must be positive.");
        }

        if (_options.CorrectionStrength < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "CorrectionStrength cannot be negative.");
        }

        if (_options.MinimumActionableAdjustment < 0 ||
            _options.MinimumActionableAdjustment >= _options.MaximumAdjustment)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "MinimumActionableAdjustment must be non-negative and below MaximumAdjustment.");
        }

        if (_options.PriorWeight <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "PriorWeight must be positive.");
        }

        if (_options.MinimumConfidence is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "MinimumConfidence must be in [0, 1].");
        }

        if (_options.DirectionSectors <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "DirectionSectors must be positive.");
        }
    }

    public OptimizationRecommendation BuildRecommendation(
        string gameId,
        PlayerModel globalModel,
        PlayerModel gameModel,
        IReadOnlyList<GameContribution>? contributors = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentNullException.ThrowIfNull(globalModel);
        ArgumentNullException.ThrowIfNull(gameModel);

        var directionalGains = new Dictionary<int, double>();
        var speedGains = new Dictionary<SpeedBand, double>();
        var estimateEvidence = new List<RecommendationEstimateEvidence>();

        var highestConfidence = 0.0;
        var highestAdjustedConfidence = 0.0;
        var adjustedEstimateCount = 0;
        var priorShares = new List<double>();
        var variances = new List<double>();
        var reliabilities = new List<double>();

        for (var sector = 0; sector < _options.DirectionSectors; sector++)
        {
            var prior = FindEstimate(globalModel.DirectionalEstimates, sector);
            var game = FindEstimate(gameModel.DirectionalEstimates, sector);

            var blended = Blend(
                prior?.MeanErrorRatio,
                game?.MeanErrorRatio,
                prior?.Confidence,
                game?.Confidence,
                game?.SampleCount ?? 0);
            var quality = QualityFactor(game?.Variance ?? 0, game?.CrossSessionReliability ?? 0);
            var calibrated = Math.Clamp(blended.Confidence * quality, 0, 1);
            var gain = CalculateGain(blended.Error, calibrated);

            directionalGains[sector] = gain;
            highestConfidence = Math.Max(highestConfidence, calibrated);
            priorShares.Add(blended.PriorShare);

            if (game is not null)
            {
                variances.Add(game.Variance);
                reliabilities.Add(game.CrossSessionReliability);
            }

            var adjusted = Math.Abs(gain - 1.0) > GainEpsilon;

            if (adjusted)
            {
                adjustedEstimateCount++;
                highestAdjustedConfidence = Math.Max(highestAdjustedConfidence, calibrated);
            }

            estimateEvidence.Add(new RecommendationEstimateEvidence
            {
                Kind = "direction",
                Label = $"Direction {sector}",
                Sector = sector,
                GameSampleCount = game?.SampleCount ?? 0,
                GameSessionCount = game?.SessionCount ?? 0,
                PriorSampleCount = prior?.SampleCount ?? 0,
                PriorSessionCount = prior?.SessionCount ?? 0,
                GameError = game?.MeanErrorRatio,
                PriorError = prior?.MeanErrorRatio,
                BlendedError = blended.Error,
                GameConfidence = game?.Confidence,
                PriorConfidence = prior?.Confidence,
                BaseConfidence = blended.Confidence,
                CalibratedConfidence = calibrated,
                Variance = game?.Variance ?? 0,
                CrossSessionReliability = game?.CrossSessionReliability ?? 0,
                PriorWeightShare = blended.PriorShare,
                GameWeightShare = 1.0 - blended.PriorShare,
                Gain = gain,
                Adjusted = adjusted
            });
        }

        foreach (var band in Enum.GetValues<SpeedBand>())
        {
            var prior = FindEstimate(globalModel.SpeedEstimates, band);
            var game = FindEstimate(gameModel.SpeedEstimates, band);

            var blended = Blend(
                prior?.MeanErrorRatio,
                game?.MeanErrorRatio,
                prior?.Confidence,
                game?.Confidence,
                game?.SampleCount ?? 0);
            var quality = QualityFactor(game?.Variance ?? 0, game?.CrossSessionReliability ?? 0);
            var calibrated = Math.Clamp(blended.Confidence * quality, 0, 1);
            var gain = CalculateGain(blended.Error, calibrated);

            speedGains[band] = gain;
            highestConfidence = Math.Max(highestConfidence, calibrated);
            priorShares.Add(blended.PriorShare);

            if (game is not null)
            {
                variances.Add(game.Variance);
                reliabilities.Add(game.CrossSessionReliability);
            }

            var adjusted = Math.Abs(gain - 1.0) > GainEpsilon;

            if (adjusted)
            {
                adjustedEstimateCount++;
                highestAdjustedConfidence = Math.Max(highestAdjustedConfidence, calibrated);
            }

            estimateEvidence.Add(new RecommendationEstimateEvidence
            {
                Kind = "speed",
                Label = $"Speed {band}",
                Band = band,
                GameSampleCount = game?.SampleCount ?? 0,
                GameSessionCount = game?.SessionCount ?? 0,
                PriorSampleCount = prior?.SampleCount ?? 0,
                PriorSessionCount = prior?.SessionCount ?? 0,
                GameError = game?.MeanErrorRatio,
                PriorError = prior?.MeanErrorRatio,
                BlendedError = blended.Error,
                GameConfidence = game?.Confidence,
                PriorConfidence = prior?.Confidence,
                BaseConfidence = blended.Confidence,
                CalibratedConfidence = calibrated,
                Variance = game?.Variance ?? 0,
                CrossSessionReliability = game?.CrossSessionReliability ?? 0,
                PriorWeightShare = blended.PriorShare,
                GameWeightShare = 1.0 - blended.PriorShare,
                Gain = gain,
                Adjusted = adjusted
            });
        }

        var isActionable = adjustedEstimateCount > 0;
        var reportedConfidence = isActionable
            ? highestAdjustedConfidence
            : highestConfidence;
        var now = DateTime.UtcNow;

        var profile = new GameProfile
        {
            GameId = gameId,
            BaseSensitivity = _options.BaseSensitivity,
            DirectionalGains = directionalGains,
            SpeedGains = speedGains,
            UpdatedAtUtc = now
        };

        var evidence = new RecommendationEvidence
        {
            Estimates = estimateEvidence,
            ContributingGames = contributors ?? [],
            GameObservationCount = gameModel.DirectionalEstimates.Sum(x => x.SampleCount) +
                gameModel.SpeedEstimates.Sum(x => x.SampleCount),
            GameSessionCount = gameModel.DirectionalEstimates.Count > 0
                ? gameModel.DirectionalEstimates.Max(x => x.SessionCount)
                : gameModel.SpeedEstimates.Count > 0
                    ? gameModel.SpeedEstimates.Max(x => x.SessionCount)
                    : 0,
            PriorObservationCount = globalModel.DirectionalEstimates.Sum(x => x.SampleCount) +
                globalModel.SpeedEstimates.Sum(x => x.SampleCount),
            PriorSessionCount = globalModel.DirectionalEstimates.Count > 0
                ? globalModel.DirectionalEstimates.Max(x => x.SessionCount)
                : globalModel.SpeedEstimates.Count > 0
                    ? globalModel.SpeedEstimates.Max(x => x.SessionCount)
                    : 0,
            PriorInfluenceShare = priorShares.Count == 0 ? 0 : priorShares.Average(),
            MeanVariance = variances.Count == 0 ? 0 : variances.Average(),
            MeanCrossSessionReliability = reliabilities.Count == 0
                ? 0
                : reliabilities.Average(),
            TrackingQuality = DescribeTrackingQuality(variances, reliabilities),
            Summary = BuildEvidenceSummary(
                contributors,
                priorShares,
                variances,
                reliabilities)
        };

        return new OptimizationRecommendation
        {
            GameId = gameId,
            ProposedProfile = profile,
            RequiresApproval = isActionable,
            IsActionable = isActionable,
            Confidence = reportedConfidence,
            CreatedAtUtc = now,
            Evidence = evidence,
            Reason = BuildReason(
                isActionable,
                adjustedEstimateCount,
                reportedConfidence)
        };
    }

    private readonly record struct BlendResult(
        double Error,
        double Confidence,
        double PriorShare);

    /// <summary>
    /// Blends the leave-one-game prior with the selected game using the same
    /// sample-count weight for error and confidence. <see cref="BlendResult.PriorShare"/>
    /// is the fraction of the result supplied by the prior, so a game with few
    /// rows visibly leans on the other games.
    /// </summary>
    private BlendResult Blend(
        double? priorError,
        double? gameError,
        double? priorConfidence,
        double? gameConfidence,
        int gameSampleCount)
    {
        if (priorError is null && gameError is null)
        {
            return new BlendResult(0, gameConfidence ?? priorConfidence ?? 0, 0);
        }

        if (priorError is null)
        {
            return new BlendResult(gameError ?? 0, gameConfidence ?? 0, 0);
        }

        if (gameError is null)
        {
            return new BlendResult(priorError.Value, priorConfidence ?? 0, 1);
        }

        var gameWeight = gameSampleCount / (gameSampleCount + _options.PriorWeight);
        var error = (priorError.Value * (1 - gameWeight)) +
            (gameError.Value * gameWeight);
        var confidence = ((priorConfidence ?? 0) * (1 - gameWeight)) +
            ((gameConfidence ?? 0) * gameWeight);

        return new BlendResult(error, confidence, 1 - gameWeight);
    }

    /// <summary>
    /// Discounts sample-count confidence when the game's error is dispersed or
    /// inconsistent across sessions. With zero variance and zero reliability
    /// (for example a synthetic test model without those fields) the factor is
    /// exactly one, so older confidence expectations stay intact.
    /// </summary>
    private static double QualityFactor(double variance, double reliability)
    {
        var dispersion = Math.Clamp(variance, 0, 10);
        var reliabilityFactor = 1.0 + (0.25 * Math.Clamp(reliability, 0, 1));
        return Math.Clamp(
            (1.0 / (1.0 + dispersion)) * reliabilityFactor,
            0,
            1);
    }

    private static string DescribeTrackingQuality(
        IReadOnlyCollection<double> variances,
        IReadOnlyCollection<double> reliabilities)
    {
        if (variances.Count == 0)
        {
            return "No game-specific tracking data.";
        }

        var meanVariance = variances.Average();
        var meanReliability = reliabilities.Average();
        var stability = meanReliability switch
        {
            >= 0.7 => "stable across sessions",
            >= 0.3 => "moderately consistent across sessions",
            _ => "low cross-session reliability"
        };
        var dispersion = meanVariance switch
        {
            <= 0.01 => "tight dispersion",
            <= 0.05 => "moderate dispersion",
            _ => "wide dispersion"
        };

        return $"{dispersion} (variance {meanVariance:0.0000}), " +
            $"{stability} (reliability {meanReliability:0.00}).";
    }

    private static string BuildEvidenceSummary(
        IReadOnlyList<GameContribution>? contributors,
        IReadOnlyCollection<double> priorShares,
        IReadOnlyCollection<double> variances,
        IReadOnlyCollection<double> reliabilities)
    {
        var games = contributors is { Count: > 0 }
            ? "Contributing games: " + string.Join(", ", contributors.Select(
                x => $"{x.GameId} ({x.SessionCount} session(s), " +
                    $"{x.ObservationCount} observation(s))")) + "."
            : "No per-game contribution list was recorded.";
        var prior = priorShares.Count == 0
            ? "Prior influence: none."
            : $"Leave-one-game prior supplied {priorShares.Average():P0} of the blend on average.";
        var quality = DescribeTrackingQuality(variances, reliabilities);
        return $"{games} {prior} {quality}";
    }

    private static DirectionalEstimate? FindEstimate(
        IReadOnlyList<DirectionalEstimate> estimates,
        int sector)
    {
        return estimates.FirstOrDefault(x => x.Sector == sector);
    }

    private static SpeedEstimate? FindEstimate(
        IReadOnlyList<SpeedEstimate> estimates,
        SpeedBand band)
    {
        return estimates.FirstOrDefault(x => x.Band == band);
    }

    private double CalculateGain(double error, double confidence)
    {
        if (confidence < _options.MinimumConfidence)
        {
            return 1.0;
        }

        var correction = -_options.CorrectionStrength * error * confidence;

        correction = Math.Clamp(
            correction,
            -_options.MaximumAdjustment,
            _options.MaximumAdjustment);

        if (Math.Abs(correction) < _options.MinimumActionableAdjustment)
        {
            return 1.0;
        }

        return 1.0 + correction;
    }

    private string BuildReason(
        bool isActionable,
        int adjustedEstimateCount,
        double confidence)
    {
        if (!isActionable)
        {
            return confidence < _options.MinimumConfidence
                ? "Insufficient evidence: no estimate reached the minimum " +
                  $"confidence of {_options.MinimumConfidence:P0}. " +
                  "No adjustments were proposed."
                : "Analysis found no directional or speed bias large enough " +
                  "to justify an adjustment. No changes were proposed.";
        }

        return $"Generated {adjustedEstimateCount} adjustment(s) from global " +
               $"and game-specific performance data (highest confidence " +
               $"{confidence:P0}).";
    }
}
