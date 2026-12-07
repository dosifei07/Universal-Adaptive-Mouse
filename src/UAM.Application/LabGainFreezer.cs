using System.Security.Cryptography;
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

    /// <summary>Calibration rows excluded because they predate registration.</summary>
    public int PreRegistrationExcludedCount { get; init; }

    public DateTime? RegisteredAtUtc { get; init; }

    /// <summary>Lower-case SHA-256 of the registration marker file.</summary>
    public string? RegistrationFileHash { get; init; }

    /// <summary>True once the protocol file matched the marker's hash.</summary>
    public bool ProtocolHashVerified { get; init; }

    public string? ProtocolSha256 { get; init; }
}

public sealed record FrozenLabGains
{
    public required LabGainSet Gains { get; init; }

    public required string GainsHash { get; init; }

    public required LabGainFreezeInputs Inputs { get; init; }
}

/// <summary>
/// Calibration-derived gains for a pilot rehearsal, taken before a registration
/// marker exists. It is deliberately a different type from
/// <see cref="FrozenLabGains"/>: pilot gains carry no registration marker hash
/// and are labelled unfrozen, so they can never satisfy the study hash check
/// (protocol section 13.1).
/// </summary>
public sealed record PilotLabGains
{
    /// <summary>The label the panel and exported metadata show for pilot gains.</summary>
    public const string UnfrozenLabel = "pilot-unfrozen";

    public required LabGainSet Gains { get; init; }

    public required IReadOnlyList<string> SessionIds { get; init; }

    public int ObservationCount { get; init; }

    /// <summary>Always false: pilot gains are never frozen study gains.</summary>
    public bool IsFrozen => false;

    public string Label => UnfrozenLabel;

    public string GainsHash => Gains.ComputeHash();
}

/// <summary>
/// Protocol sections 3.2, 13.1 and 14.8. Freezing is the single audited path
/// from calibration data to the gains used by conditions B, C, D and N.
///
/// Only rows tagged with the v0.4 study id, in condition A, in the calibration
/// phase, without a session exclusion tag and with neutral (or absent) gains
/// count. Earlier Lab data, imports, excluded sessions and adjusted blocks never
/// enter the fit. The unmodified
/// <see cref="OptimizationEngine"/> computes the gains once; the result is
/// deterministic and independent of observation order.
/// </summary>
public static class LabGainFreezer
{
    public const int MinimumCalibrationSessions = 2;

    /// <summary>Beyond the study tag, only post-registration data counts.</summary>
    public static FrozenLabGains Freeze(
        IEnumerable<TrainingObservation> observations)
    {
        return Freeze(observations, StudyRegistrationFile.LoadDefault());
    }

    public const string PlayerId = "uam-v0.4-calibration";

    public const string GameId = "uam-lab";

    public static FrozenLabGains Freeze(
        IEnumerable<TrainingObservation> observations,
        StudyRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(observations);
        ArgumentNullException.ThrowIfNull(registration);

        if (!string.Equals(
                registration.StudyId,
                StudyIds.UamV04,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Frozen Lab gains need the v0.4 registration, not " +
                $"'{registration.StudyId}'.");
        }

        VerifyProtocol(registration);

        var candidates = observations
            .Where(IsEligibleCalibrationObservation)
            .ToList();

        var eligible = candidates
            .Where(x => AsUtc(x.TimestampUtc) >=
                        registration.RegisteredAtUtc)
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

        var gains = Fit(eligible);

        return new FrozenLabGains
        {
            Gains = gains,
            GainsHash = gains.ComputeHash(),
            Inputs = new LabGainFreezeInputs
            {
                StudyId = StudyIds.UamV04,
                SessionCount = sessionIds.Count,
                SessionIds = sessionIds,
                ObservationCount = eligible.Count,
                PreRegistrationExcludedCount =
                    candidates.Count - eligible.Count,
                RegisteredAtUtc = registration.RegisteredAtUtc,
                RegistrationFileHash = registration.FileHash,
                ProtocolHashVerified = true,
                ProtocolSha256 = registration.ProtocolSha256
            }
        };
    }

    /// <summary>
    /// Pilot rehearsal before registration. It fits the same eligible
    /// calibration rows (v0.4 study, condition A, calibration phase, neutral
    /// gains) but applies no registration boundary, because a pilot runs before
    /// one exists. The result is <see cref="PilotLabGains"/>: labelled
    /// unfrozen, with no marker hash, and therefore unusable as study gains.
    /// </summary>
    public static PilotLabGains FreezePilot(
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
                $"Pilot Lab gains require at least " +
                $"{MinimumCalibrationSessions} calibration sessions with " +
                $"studyId '{StudyIds.UamV04}'; found {sessionIds.Count}. " +
                "Pilot sessions run before registration, so no marker is " +
                "needed, but the calibration data still is.");
        }

        return new PilotLabGains
        {
            Gains = Fit(eligible),
            SessionIds = sessionIds,
            ObservationCount = eligible.Count
        };
    }

    /// <summary>
    /// The single fit used by both freezes, so a pilot and a study freeze over
    /// the same rows produce identical gains.
    /// </summary>
    private static LabGainSet Fit(IReadOnlyList<TrainingObservation> eligible)
    {
        var model = new PerformanceAnalyzer().Analyze(PlayerId, eligible);

        // Both models come from the same calibration data because the study
        // has no game-specific block yet; the engine is used unmodified.
        var recommendation = new OptimizationEngine().BuildRecommendation(
            GameId,
            model,
            PlayerModel.Empty(GameId));

        return ToLabGainSet(recommendation.ProposedProfile);
    }

    /// <summary>
    /// Protocol 14.10 / 16.1: the registered protocol must still be the file
    /// the marker names. Any post-registration edit refuses the freeze.
    /// </summary>
    private static void VerifyProtocol(StudyRegistration registration)
    {
        var path = registration.ProtocolPath;

        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"The registered protocol file was not found at '{path}'.",
                path);
        }

        var actual = Convert.ToHexStringLower(
            SHA256.HashData(File.ReadAllBytes(path)));

        if (!string.Equals(
                actual,
                registration.ProtocolSha256,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The protocol file no longer matches the registration marker " +
                $"(sha256 {actual} != recorded {registration.ProtocolSha256}). " +
                "Post-registration changes go through the amendment log.");
        }
    }

    private static DateTime AsUtc(DateTime value)
    {
        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
    }

    private static bool IsEligibleCalibrationObservation(
        TrainingObservation observation)
    {
        // Shared warm-up/exclusion rule. The freezer deliberately keeps every
        // scorable calibration trial, including the first 16 scored trials of
        // a block; those are protocol 9.2 analysis adaptation trials, not
        // warm-up rows, and dropping them here would change the frozen gains.
        return string.Equals(
                   observation.StudyId,
                   StudyIds.UamV04,
                   StringComparison.Ordinal)
               && observation.IsScorableTrial()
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
