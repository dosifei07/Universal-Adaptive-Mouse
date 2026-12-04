using System.Text.Json.Serialization;

namespace UAM.Core.Models;

public enum MovementKind
{
    Flick,
    Tracking,
    MicroCorrection
}

public enum SpeedBand
{
    Slow,
    Medium,
    Fast
}

/// <summary>
/// The provider-neutral unit of training data. Every training provider must
/// eventually produce this shape, regardless of whether the source is a
/// benchmark, a game integration, or a synthetic dataset.
/// </summary>
public sealed record TrainingObservation
{
    public required string SessionId { get; init; }

    public required string GameId { get; init; }

    public required string ScenarioId { get; init; }

    /// <summary>Study participant id; null for legacy and non-study data.</summary>
    public string? ParticipantId { get; init; }

    public DateTime TimestampUtc { get; init; }

    /// <summary>
    /// Movement direction in degrees, measured counter-clockwise from screen
    /// right (0 = right, 90 = up, 180 = left, 270 = down).
    /// </summary>
    public double DirectionDegrees { get; init; }

    /// <summary>Mouse movement speed in pixels per second.</summary>
    public double SpeedPixelsPerSecond { get; init; }

    /// <summary>
    /// Signed endpoint error divided by target distance.
    /// Positive means overshoot, negative means undershoot.
    /// </summary>
    public double SignedErrorRatio { get; init; }

    public double AcquisitionTimeMs { get; init; }

    public bool Hit { get; init; }

    public MovementKind MovementKind { get; init; }

    /// <summary>
    /// Experimental condition. Legacy documents and rows are treated as the
    /// baseline condition A.
    /// </summary>
    public StudyCondition Condition { get; init; } = StudyConditions.Default;

    public StudyPhase StudyPhase { get; init; } = StudyConditions.DefaultPhase;

    /// <summary>True for the final A block of a session (written A').</summary>
    public bool IsReturnToBaseline { get; init; }

    /// <summary>Warm-up trials are recorded but never scored.</summary>
    public bool IsWarmUp { get; init; }

    public int BlockIndex { get; init; }

    public int TrialIndex { get; init; }

    public LabGainSet? AppliedGains { get; init; }

    public string? GainsHash { get; init; }

    public long? RandomSeed { get; init; }

    public int? LatinSquareRow { get; init; }

    /// <summary>Study identifier the row belongs to; null for legacy data.</summary>
    public string? StudyId { get; init; }

    /// <summary>Gain-selection window in milliseconds; null when not recorded.</summary>
    public double? GainWindowMilliseconds { get; init; }

    /// <summary>
    /// Session-level exclusion tag repeated on every stored row so consumers
    /// that read observations without their source document can still exclude
    /// the session. It is not part of the canonical JSON: documents carry the
    /// tag once at document level, and serialising it on every row would
    /// change existing content hashes.
    /// </summary>
    [JsonIgnore]
    public string? ExclusionReason { get; init; }

    /// <summary>Distance from the trial start to the target centre.</summary>
    public double? TargetDistancePixels { get; init; }

    /// <summary>Target diameter in the same logical units as the canvas.</summary>
    public double? TargetDiameterPixels { get; init; }
}

public static class TrainingObservationExtensions
{
    /// <summary>
    /// True when the row carries a session-level exclusion tag. The row stays
    /// stored for the record, but no page may fit a model on it.
    /// </summary>
    public static bool IsExcluded(this TrainingObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);

        return !string.IsNullOrWhiteSpace(observation.ExclusionReason);
    }

    /// <summary>
    /// True for the explicitly unscored warm-up block. This is the shared
    /// definition of a warm-up row; the first 16 trials of a scored block are
    /// a separate protocol 9.2 adaptation rule, not warm-up rows.
    /// </summary>
    public static bool IsWarmUpTrial(this TrainingObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);

        return observation.IsWarmUp;
    }

    /// <summary>
    /// The one shared rule for rows that may enter a model or a score: not
    /// tagged for exclusion and not an explicit warm-up trial. Consumers add
    /// their own study, condition and phase filters on top.
    /// </summary>
    public static bool IsScorableTrial(this TrainingObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);

        return !observation.IsExcluded() && !observation.IsWarmUpTrial();
    }
}
