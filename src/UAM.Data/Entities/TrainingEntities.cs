using Microsoft.EntityFrameworkCore;
using UAM.Core.Models;

namespace UAM.Data.Entities;

/// <summary>
/// Persistence-only shape. Domain models never depend on EF Core.
/// </summary>
public sealed class TrainingSessionEntity
{
    public string SessionId { get; set; } = "";

    public string GameId { get; set; } = "";

    public string ScenarioId { get; set; } = "";

    public string? ParticipantId { get; set; }

    /// <summary>Study id shared by the session's v0.4 rows.</summary>
    public string? StudyId { get; set; }

    public double? GainWindowMilliseconds { get; set; }

    public DateTime FirstObservationUtc { get; set; }

    public DateTime LastObservationUtc { get; set; }

    public int ObservationCount { get; set; }

    public List<TrainingObservationEntity> Observations { get; set; } = [];
}

public sealed class TrainingObservationEntity
{
    public long Id { get; set; }

    public string SessionId { get; set; } = "";

    public string GameId { get; set; } = "";

    public string ScenarioId { get; set; } = "";

    public string? ParticipantId { get; set; }

    public DateTime TimestampUtc { get; set; }

    public double DirectionDegrees { get; set; }

    public double SpeedPixelsPerSecond { get; set; }

    public double SignedErrorRatio { get; set; }

    public double AcquisitionTimeMs { get; set; }

    public bool Hit { get; set; }

    public MovementKind MovementKind { get; set; }

    public StudyCondition Condition { get; set; } = StudyConditions.Default;

    public StudyPhase StudyPhase { get; set; } = StudyConditions.DefaultPhase;

    public bool IsReturnToBaseline { get; set; }

    public bool IsWarmUp { get; set; }

    public int BlockIndex { get; set; }

    public int TrialIndex { get; set; }

    /// <summary>Serialized <see cref="LabGainSet"/>; null when not adjusted.</summary>
    public string? AppliedGainsJson { get; set; }

    public string? GainsHash { get; set; }

    public long? RandomSeed { get; set; }

    public int? LatinSquareRow { get; set; }

    public string? StudyId { get; set; }

    public double? GainWindowMilliseconds { get; set; }

    /// <summary>Session-level exclusion tag; null for included data.</summary>
    public string? ExclusionReason { get; set; }

    public double? TargetDistancePixels { get; set; }

    public double? TargetDiameterPixels { get; set; }

    public TrainingSessionEntity? Session { get; set; }
}
