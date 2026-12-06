using System.Text.Json;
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
/// canonical <see cref="TrainingDocument"/>: it keeps one row per movement
/// sample and leaves hit/miss, signed endpoint error and trial identity null
/// rather than filling them with false/zero/default values. The separate
/// <see cref="ToTrainingDocument"/> path carries decoded outcomes.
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
            TrialIndexBasis = report.Gameplay is null
                ? "no gameplay-trial identity is decoded; trialIndex is null " +
                  "and sampleIndex only orders decoded movement samples"
                : "this document still has one row per movement sample; " +
                  "use the experimental training document for one row per " +
                  "decoded hit/miss outcome event",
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
    /// Converts plausible, derived target trials into a canonical training
    /// document. This is an experimental reconstruction, not a decoded shot
    /// log: the document records its hit/error definitions and every caveat in
    /// its capture payload. It refuses when the replay did not produce a
    /// plausible track fit or any usable trial.
    /// </summary>
    public static TrainingDocument ToTrainingDocument(
        AimlabsReplayReport report,
        AimlabsReplayConversionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        var settings = options ?? new AimlabsReplayConversionOptions();

        if (settings.StartUtc is null)
        {
            throw new InvalidOperationException(
                "A canonical Aimlabs replay document needs an explicit session " +
                "start. Pass --start-utc; the converter never invents a " +
                "wall-clock time.");
        }

        if (report.TrainingTrials.Count == 0)
        {
            throw new InvalidOperationException(
                "An Aimlabs replay cannot be converted to canonical training " +
                "observations: no decoded shot produced a usable trial. Check " +
                "the warnings and use ToResearchDocument for inspection.");
        }

        var sessionId = settings.SessionId
            ?? Path.GetFileNameWithoutExtension(report.FilePath);
        var scenarioId = settings.ScenarioId
            ?? report.Metadata?.TaskName
            ?? "aimlabs-replay";
        var sessionStart = NormalizeUtc(settings.StartUtc)!.Value;

        var observations = report.TrainingTrials
            .Select((trial, index) => new TrainingObservation
            {
                SessionId = sessionId,
                GameId = GameId,
                ScenarioId = scenarioId,
                TimestampUtc = sessionStart.AddSeconds(trial.EndTimeSeconds),
                DirectionDegrees = trial.DirectionDegrees,
                SpeedPixelsPerSecond =
                    trial.AngularSpeedDegreesPerSecond *
                    settings.PixelsPerDegree,
                SignedErrorRatio = trial.SignedErrorRatio,
                AcquisitionTimeMs = trial.AcquisitionTimeMs,
                Hit = trial.IsHit,
                MovementKind = ClassifyMovement(
                    trial.AngularSpeedDegreesPerSecond,
                    settings.TrackingKind),
                Condition = StudyConditions.Default,
                StudyPhase = StudyConditions.DefaultPhase,
                TrialIndex = index,
                BlockIndex = 0
            })
            .ToList();

        var gameplay = report.Gameplay;
        var eventBacked = gameplay is not null &&
                          report.TrainingTrials.Any(x =>
                              x.TrialSource.Contains(
                                  "event",
                                  StringComparison.Ordinal));
        var trialSources = report.TrainingTrials
            .GroupBy(x => x.TrialSource, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.Ordinal);

        return new TrainingDocument
        {
            Provider = ProviderRegistry.Aimlabs,
            CaptureMethod = TrainingCaptureMethod,
            SourceSessionId = sessionId,
            Observations = observations,
            Capture = JsonSerializer.SerializeToElement(new
            {
                sourceFile = Path.GetFileName(report.FilePath),
                schemaVersion = gameplay?.SchemaVersion,
                timeBasis = "explicit session start + replay-relative seconds",
                trainingDerivation = eventBacked
                    ? "one trial per recorded target-hit (type 8) or " +
                      "target-miss (type 3) outcome event; player-shot events " +
                      "are only a cross-check because the current client does " +
                      "not emit one for every shot"
                    : "per-target endpoint reconstruction from a plausible " +
                      "track fit; not a decoded shot event",
                hitDefinition = eventBacked
                    ? "the replay's decoded TARGET_HIT event; no threshold is " +
                      "inferred"
                    : $"absolute endpoint error <= {AimlabsReplayTrainingDeriver.HitToleranceDegrees:0.###} degrees; " +
                      "the replay does not expose target size",
                signedErrorDefinition =
                    "positive overshoot, negative undershoot; magnitude is the " +
                    "camera-to-target angle at the shot time and the sign is " +
                    "the direction of camera motion at that time",
                missTargetAttribution = eventBacked
                    ? "a miss event carries no target id, so its error is " +
                      "measured against the nearest target alive at the " +
                      "outcome time; if no target was alive, it falls back " +
                      "to the nearest target that had already spawned. The " +
                      "trial source records which rule applied"
                    : null,
                trialIdentity = eventBacked
                    ? "one trial per hit/miss outcome event, ordered by " +
                      "event time"
                    : "one trial per target track, ordered by the target-track " +
                      "start time in the decoded file",
                trialSemantics = eventBacked
                    ? "tracking modes emit outcome events at roughly 100 Hz, " +
                      "so a trial is a sampled frame of on/off-target contact " +
                      "rather than a click; discrete modes emit one outcome " +
                      "per shot"
                    : null,
                trialCounts = new
                {
                    total = report.TrainingTrials.Count,
                    hits = report.TrainingTrials.Count(x => x.IsHit),
                    misses = report.TrainingTrials.Count(x => !x.IsHit),
                    bySource = trialSources
                },
                decodedPerformance = gameplay is null
                    ? null
                    : new
                    {
                        shots = gameplay.Events.Count(
                            x => x.Type == AimlabsEventType.PlayerShot),
                        hits = gameplay.Events.Count(
                            x => x.Type == AimlabsEventType.TargetHit),
                        misses = gameplay.Events.Count(
                            x => x.Type == AimlabsEventType.TargetMiss),
                        targets = gameplay.Targets.Count
                    },
                pixelsPerDegree = settings.PixelsPerDegree,
                trackFit = report.TrackFit,
                warnings = report.Warnings
            })
        };
    }

    public const string TrainingCaptureMethod =
        "aimlabs-replay-derived-training";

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
        return ClassifyMovement(
            sample.AngularSpeedDegreesPerSecond,
            thresholds);
    }

    private static MovementKind ClassifyMovement(
        double angularSpeedDegreesPerSecond,
        MovementKindTracking thresholds)
    {
        if (angularSpeedDegreesPerSecond >=
            thresholds.FlickAtOrAboveDegreesPerSecond)
        {
            return MovementKind.Flick;
        }

        return angularSpeedDegreesPerSecond <
               thresholds.MicroCorrectionBelowDegreesPerSecond
            ? MovementKind.MicroCorrection
            : MovementKind.Tracking;
    }
}
