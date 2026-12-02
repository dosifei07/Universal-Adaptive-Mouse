using System.Text.Json;
using UAM.Core.Models;

namespace UAM.Research.Aimlabs;

public sealed record AimlabsReplayConversionOptions
{
    public string? SessionId { get; init; }

    public string? ScenarioId { get; init; }

    /// <summary>
    /// Fixed base timestamp used for replay-relative times. Aimlabs replays
    /// carry seconds from task start, not wall-clock time, so the caller must
    /// supply an actual session start when one is known.
    /// </summary>
    public DateTime StartUtc { get; init; } = new(
        2000,
        1,
        1,
        0,
        0,
        0,
        DateTimeKind.Utc);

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
/// Converts the recovered camera stream into the provider-neutral observation
/// shape. This is a best-effort research conversion: direction and angular
/// speed are recovered from the camera stream, but shot/hit events and the
/// signed endpoint error have not been decoded from the replay. Those fields
/// are therefore neutral and the provenance payload says so explicitly.
/// </summary>
public static class AimlabsReplayConverter
{
    public const string GameId = "aimlabs";

    public const string CaptureMethod = "aimlabs-replay-camera";

    public static TrainingDocument ToTrainingDocument(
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

        var start = settings.StartUtc.Kind == DateTimeKind.Local
            ? settings.StartUtc.ToUniversalTime()
            : DateTime.SpecifyKind(settings.StartUtc, DateTimeKind.Utc);

        var observations = report.Movement
            .Select((sample, index) => new TrainingObservation
            {
                SessionId = sessionId,
                GameId = GameId,
                ScenarioId = scenarioId,
                TimestampUtc = start.AddSeconds(sample.TimeSeconds),
                DirectionDegrees = sample.DirectionDegrees,
                SpeedPixelsPerSecond =
                    sample.AngularSpeedDegreesPerSecond * settings.PixelsPerDegree,
                SignedErrorRatio = 0,
                AcquisitionTimeMs = sample.DeltaSeconds * 1000,
                Hit = false,
                MovementKind = ClassifyMovement(sample, settings.TrackingKind),
                BlockIndex = 0,
                TrialIndex = index
            })
            .ToList();

        var capture = JsonSerializer.SerializeToElement(new
        {
            source = "aimlabs-replay",
            file = report.FilePath,
            cameraSamples = report.Camera?.Count,
            targetTracks = report.TargetTracks.Count,
            trackFit = report.TrackFit,
            metadata = report.Metadata?.Raw,
            warnings = report.Warnings,
            decoded = new
            {
                cameraOrientation = true,
                targetTracks = report.TargetTracks.Count > 0,
                movementDirection = true,
                angularSpeed = true,
                shotEvents = false,
                hitOrMiss = false,
                signedEndpointError = false
            },
            units = new
            {
                direction = "degrees counter-clockwise from screen right",
                speed = "camera angular degrees per second multiplied by " +
                        $"pixelsPerDegree={settings.PixelsPerDegree}",
                time = "seconds from task start"
            }
        });

        return new TrainingDocument
        {
            Provider = ProviderRegistry.Aimlabs,
            CaptureMethod = CaptureMethod,
            SourceSessionId = sessionId,
            Observations = observations,
            Capture = capture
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
