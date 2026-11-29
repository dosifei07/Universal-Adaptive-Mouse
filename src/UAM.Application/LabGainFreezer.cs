using UAM.AdaptiveEngine;
using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// The calibration data a frozen gain set was computed from. It is recorded so
/// the freeze is auditable without re-reading the database.
/// </summary>
public sealed record LabGainFreezeInputs
{
    public required string StudyId { get; init; }

    public int SessionCount { get; init; }

    /// <summary>Eligible session ids, sorted ordinally.</summary>
    public required IReadOnlyList<string> SessionIds { get; init; }

    public int ObservationCount { get; init; }
}

public sealed record FrozenLabGains
{
    public required LabGainSet Gains { get; init; }

    public required string GainsHash { get; init; }

    public required LabGainFreezeInputs Inputs { get; init; }
}

/// <summary>
/// Protocol sections 3.2, 13.1 and 14.8. Freezing is the single audited path
/// from calibration data to the gains used by conditions B, C, D and N.
///
/// Only rows tagged with the v0.4 study id, in condition A, in the calibration
/// phase and with neutral (or absent) gains count. Earlier Lab data, imports
/// and adjusted blocks never enter the fit. The unmodified
/// <see cref="OptimizationEngine"/> computes the gains once; the result is
/// deterministic and independent of observation order.
/// </summary>
public static class LabGainFreezer
{
    public const int MinimumCalibrationSessions = 2;

    public const string PlayerId = "uam-v0.4-calibration";

    public const string GameId = "uam-lab";

    public static FrozenLabGains Freeze(
        IEnumerable<TrainingObservation> observations)
    {
        ArgumentNullException.ThrowIfNull(observations);

        var eligible = observations
            .Where(IsEligibleCalibrationObservation)
            .ToList();

        var sessionIds = eligible
            .Select(x => x.SessionId)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        if (sessionIds.Count < MinimumCalibrationSessions)
        {
            throw new InvalidOperationException(
                $"Frozen Lab gains require at least " +
                $"{MinimumCalibrationSessions} calibration sessions with " +
                $"studyId '{StudyIds.UamV04}'; found {sessionIds.Count}.");
        }

        var model = new PerformanceAnalyzer().Analyze(PlayerId, eligible);

        // Both models come from the same calibration data because the study
        // has no game-specific block yet; the engine is used unmodified.
        var recommendation = new OptimizationEngine().BuildRecommendation(
            GameId,
            model,
            PlayerModel.Empty(GameId));

        var gains = ToLabGainSet(recommendation.ProposedProfile);

        return new FrozenLabGains
        {
            Gains = gains,
            GainsHash = gains.ComputeHash(),
            Inputs = new LabGainFreezeInputs
            {
                StudyId = StudyIds.UamV04,
                SessionCount = sessionIds.Count,
                SessionIds = sessionIds,
                ObservationCount = eligible.Count
            }
        };
    }

    private static bool IsEligibleCalibrationObservation(
        TrainingObservation observation)
    {
        return string.Equals(
                   observation.StudyId,
                   StudyIds.UamV04,
                   StringComparison.Ordinal)
               && observation.Condition == StudyCondition.A
               && observation.StudyPhase == StudyPhase.Calibration
               && (observation.AppliedGains is null ||
                   observation.AppliedGains.IsNeutral());
    }

    private static LabGainSet ToLabGainSet(GameProfile profile)
    {
        return new LabGainSet
        {
            GlobalGain = profile.BaseSensitivity,
            DirectionalGains = new Dictionary<int, double>(
                profile.DirectionalGains),
            SpeedGains = new Dictionary<SpeedBand, double>(
                profile.SpeedGains)
        };
    }
}
