using System.Text.Json.Serialization;
using UAM.Core.Models;

namespace UAM.Research.Aimlabs;

/// <summary>
/// Aimlabs replay output is research material, not canonical training data.
/// These records deliberately keep hit/miss, signed error and trial identity
/// nullable: the replay decoder does not recover shot events, so none of those
/// values may be invented for a movement sample.
/// </summary>
public static class AimlabsResearchDocumentFormat
{
    public const string CurrentVersion = "1.0";

    public const string Kind = "aimlabs-replay-research";
}

public static class AimlabsOutcomeStatus
{
    public const string Unknown = "unknown";

    public const string Unavailable = "unavailable";
}

public sealed record AimlabsReplayObservation
{
    /// <summary>
    /// Ordinal within the decoded movement list. This is a sample index, not a
    /// gameplay trial number.
    /// </summary>
    public required int SampleIndex { get; init; }

    /// <summary>
    /// Seconds from the start of the replay/task. It is not wall-clock time.
    /// </summary>
    public required double ReplayTimeSeconds { get; init; }

    /// <summary>
    /// Only present when the caller supplied an explicit session start. The
    /// converter never invents a wall-clock timestamp.
    /// </summary>
    public DateTime? TimestampUtc { get; init; }

    public required double DeltaSeconds { get; init; }

    public required double YawDeltaDegrees { get; init; }

    public required double PitchDeltaDegrees { get; init; }

    public required double DirectionDegrees { get; init; }

    /// <summary>View-rotation speed in degrees per second, not mouse pixels.</summary>
    public required double AngularSpeedDegreesPerSecond { get; init; }

    /// <summary>
    /// Provisional degrees-to-pixels bridge controlled by
    /// <c>--pixels-per-degree</c>. It is not a measured mouse speed until FOV,
    /// resolution and DPI are known.
    /// </summary>
    public required double ProvisionalSpeedPixelsPerSecond { get; init; }

    public required MovementKind MovementKind { get; init; }

    /// <summary>Null means the replay did not expose a verifiable hit outcome.</summary>
    public bool? Hit { get; init; }

    /// <summary>Null means signed endpoint error was not decoded.</summary>
    public double? SignedErrorRatio { get; init; }

    /// <summary>Null means this sample has no established gameplay-trial identity.</summary>
    public int? TrialIndex { get; init; }

    public string OutcomeStatus { get; init; } = AimlabsOutcomeStatus.Unknown;

    public string SignedErrorStatus { get; init; } =
        AimlabsOutcomeStatus.Unavailable;
}

public sealed record AimlabsReplayDocument
{
    public string SchemaVersion { get; init; } =
        AimlabsResearchDocumentFormat.CurrentVersion;

    public string Kind { get; init; } = AimlabsResearchDocumentFormat.Kind;

    public required string Provider { get; init; }

    public required string CaptureMethod { get; init; }

    public required string SourceSessionId { get; init; }

    public required string ScenarioId { get; init; }

    public string? TaskName { get; init; }

    /// <summary>Wall-clock session start only when the caller supplied one.</summary>
    public DateTime? SessionStartUtc { get; init; }

    public required string TimeBasis { get; init; }

    public required string TrialIndexBasis { get; init; }

    public required double PixelsPerDegree { get; init; }

    public required string ImportStatus { get; init; }

    /// <summary>Sanitized source file name, never an absolute local path.</summary>
    public required string SourceFile { get; init; }

    public object? Performance { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? MetadataRaw { get; init; }

    public IReadOnlyList<string> MetadataWarnings { get; init; } = [];

    public required IReadOnlyList<AimlabsReplayObservation> Observations { get; init; }

    public AimlabsCameraSelection? CameraSelection { get; init; }

    public IReadOnlyList<AimlabsSeriesSummary> ScalarSeries { get; init; } = [];

    public IReadOnlyList<AimlabsRange> UnknownRanges { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public AimlabsTrackFitResult? TrackFit { get; init; }

    public object Decoded { get; init; } = new
    {
        cameraOrientation = true,
        targetTracks = true,
        movementDirection = true,
        angularSpeed = true,
        shotEvents = false,
        hitOrMiss = false,
        signedEndpointError = false,
        trialIdentity = false
    };
}
