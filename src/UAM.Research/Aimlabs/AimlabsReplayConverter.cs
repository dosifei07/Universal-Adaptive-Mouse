using UAM.Core.Models;

namespace UAM.Research.Aimlabs;

public sealed record AimlabsReplayConversionOptions
{
    public string? SessionId { get; init; }

    public string? ScenarioId { get; init; }

    /// <summary>
    /// Optional real session start supplied by the caller. When omitted the
    /// document carries replay-relative seconds only; the converter never
    /// invents a wall-clock date.
    /// </summary>
    public DateTime? StartUtc { get; init; }

    /// <summary>
    /// Provisional scale from camera degrees per second to UAM's pixel-per-
    /// second speed field. The replay does not expose DPI, FOV or resolution,
    /// so this is a unit bridge for analysis experiments, not a measurement.
    /// </summary>
    public double PixelsPerDegree { get; init; } = 1.0;

    public MovementKindTracking TrackingKind { get; init; } = new();
}

public sealed record MovementKindTracking
{
    public double MicroCorrectionBelowDegreesPerSecond { get; init; } = 30;

    public double FlickAtOrAboveDegreesPerSecond { get; init; } = 300;
}

/// <summary>
/// Converts recovered camera samples into a research document. This is not a
/// canonical <see cref="TrainingDocument"/>: the replay exposes no shot events,
/// so hit/miss, signed endpoint error and trial identity are left null rather
/// than filled with false/zero/default values.
/// </summary>
public static class AimlabsReplayConverter
{
    public const string GameId = "aimlabs";

    public const string CaptureMethod = "aimlabs-replay-camera";

    public static AimlabsReplayDocument ToResearchDocument(
        AimlabsReplayReport report,
        AimlabsReplayConversionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.Movement.Count == 0)
        {
            throw new InvalidOperationException(
                "The replay has no movement samples, so no observations can " +
                "be built.");
        }

        var settings = options ?? new AimlabsReplayConversionOptions();
        var sessionId = settings.SessionId
            ?? Path.GetFileNameWithoutExtension(report.FilePath);
        var scenarioId = settings.ScenarioId
            ?? report.Metadata?.TaskName
            ?? "aimlabs-replay";

        var sessionStart = NormalizeUtc(settings.StartUtc);
        var observations = report.Movement
            .Select((sample, index) => new AimlabsReplayObservation
            {
                SampleIndex = index,
                ReplayTimeSeconds = sample.TimeSeconds,
                TimestampUtc = sessionStart?.AddSeconds(sample.TimeSeconds),
                DeltaSeconds = sample.DeltaSeconds,
                YawDeltaDegrees = sample.YawDeltaDegrees,
                PitchDeltaDegrees = sample.PitchDeltaDegrees,
                DirectionDegrees = sample.DirectionDegrees,
                AngularSpeedDegreesPerSecond =
                    sample.AngularSpeedDegreesPerSecond,
                ProvisionalSpeedPixelsPerSecond =
                    sample.AngularSpeedDegreesPerSecond *
                    settings.PixelsPerDegree,
                MovementKind = ClassifyMovement(sample, settings.TrackingKind),
                Hit = null,
                SignedErrorRatio = null,
                TrialIndex = null,
                OutcomeStatus = AimlabsOutcomeStatus.Unknown,
                SignedErrorStatus = AimlabsOutcomeStatus.Unavailable
            })
            .ToList();

        var metadata = report.Metadata;

        return new AimlabsReplayDocument
        {
            Provider = ProviderRegistry.Aimlabs,
            CaptureMethod = CaptureMethod,
            SourceSessionId = sessionId,
            ScenarioId = scenarioId,
            TaskName = metadata?.TaskName,
            SessionStartUtc = sessionStart,
            TimeBasis = sessionStart is null
                ? "replay-relative seconds from task start; no wall-clock " +
                  "session timestamp was supplied or invented"
                : "observation timestamps derive from the explicit " +
                  "--start-utc session start supplied by the caller",
            TrialIndexBasis =
                "no gameplay-trial identity is decoded; trialIndex is null and " +
                "sampleIndex only orders decoded movement samples",
            PixelsPerDegree = settings.PixelsPerDegree,
            ImportStatus =
                "not imported; Aimlabs remains Research / PermissionRequested",
            SourceFile = Path.GetFileName(report.FilePath),
            Performance = metadata is null
                ? null
                : new
                {
                    metadata.Shots,
                    metadata.Hits,
                    metadata.Misses,
                    metadata.Accuracy,
                    metadata.Kills,
                    metadata.Targets,
                    metadata.Damage,
                    metadata.TimePerKill,
                    metadata.Bodyshots,
                    metadata.Headshots
                },
            MetadataRaw = metadata?.Raw,
            MetadataWarnings = metadata?.ConsistencyWarnings ?? [],
            Observations = observations,
            CameraSelection = report.CameraSelection,
            ScalarSeries = report.ScalarSeries,
            UnknownRanges = report.UnknownRanges,
            Warnings = report.Warnings,
            TrackFit = report.TrackFit,
            Decoded = new
            {
                cameraOrientation = report.Camera is not null,
                targetTracks = report.TargetTracks.Count > 0,
                movementDirection = report.Movement.Count > 0,
                angularSpeed = report.Movement.Count > 0,
                scalarMeaning = false,
                shotEvents = false,
                hitOrMiss = false,
                signedEndpointError = false,
                trialIdentity = false
            }
        };
    }

    /// <summary>
    /// Canonical import is intentionally unavailable from replay movement
    /// samples. Callers must use <see cref="ToResearchDocument"/> until shot
    /// events and trial identity are decoded and validated.
    /// </summary>
    public static TrainingDocument ToTrainingDocument(
        AimlabsReplayReport report,
        AimlabsReplayConversionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        throw new InvalidOperationException(
            "An Aimlabs replay cannot be converted to canonical training " +
            "observations: hit/miss outcomes, signed endpoint error and trial " +
            "identity are not decoded. Use ToResearchDocument and keep the " +
            "result as research data.");
    }

    private static DateTime? NormalizeUtc(DateTime? value)
    {
        if (value is null)
        {
            return null;
        }

        return value.Value.Kind switch
        {
            DateTimeKind.Utc => value.Value,
            DateTimeKind.Local => value.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)
        };
    }

    private static MovementKind ClassifyMovement(
        AimlabsMovementSample sample,
        MovementKindTracking thresholds)
    {
        if (sample.AngularSpeedDegreesPerSecond >=
            thresholds.FlickAtOrAboveDegreesPerSecond)
        {
            return MovementKind.Flick;
        }

        return sample.AngularSpeedDegreesPerSecond <
               thresholds.MicroCorrectionBelowDegreesPerSecond
            ? MovementKind.MicroCorrection
            : MovementKind.Tracking;
    }
}
