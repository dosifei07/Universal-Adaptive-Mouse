namespace UAM.Core.Models;

/// <summary>
/// Version information for the private transformation-run summary format.
/// Summaries are descriptive records, not training observations.
/// </summary>
public static class TransformationRunFormat
{
    public const string CurrentSchemaVersion = "1.0";

    public const int SupportedMajorVersion = 1;

    public const int CurrentMinorVersion = 0;
}

/// <summary>
/// How an opted-in transformation run ended. These values describe the
/// lifecycle only; they carry no quality or outcome judgement.
/// </summary>
public enum TransformationRunStatus
{
    /// <summary>The run was stopped normally by the user.</summary>
    Completed,

    /// <summary>The run stopped because Experimental Mode was turned off.</summary>
    ExperimentalModeDisabled,

    /// <summary>The run ended because the application was shutting down.</summary>
    ApplicationQuit,

    /// <summary>A partial record survived an interrupted run.</summary>
    Interrupted,

    /// <summary>Capture stopped at its documented limit; counts are partial.</summary>
    Truncated,

    /// <summary>The run happened but its summary could not be written.</summary>
    CaptureFailed
}

/// <summary>
/// The fixed coarse buckets used by a transformation-run summary. There are
/// no raw deltas or per-event values in the format; movement is counted into
/// these sectors and magnitude bands only while the boundary matched and the
/// transformation was actually applied.
/// </summary>
public static class TransformationRunBuckets
{
    public const int DirectionSectorCount = 8;

    public const int MagnitudeBucketCount = 6;

    /// <summary>
    /// Labels for the eight 45-degree direction sectors, starting at screen
    /// right and moving counter-clockwise (the same convention as
    /// <see cref="TrainingObservation.DirectionDegrees"/>).
    /// </summary>
    public static IReadOnlyList<string> DirectionSectorLabels { get; } =
    [
        "Right",
        "Up-right",
        "Up",
        "Up-left",
        "Left",
        "Down-left",
        "Down",
        "Down-right"
    ];

    /// <summary>Labels for the coarse per-event movement-magnitude bands.</summary>
    public static IReadOnlyList<string> MagnitudeBucketLabels { get; } =
    [
        "under 1 px",
        "1-4 px",
        "5-15 px",
        "16-50 px",
        "51-150 px",
        "over 150 px"
    ];
}

/// <summary>
/// A private, opt-in record of what one transformation run did. It contains
/// aggregate counters and coarse buckets only: never raw movement, cursor
/// coordinates, per-event timestamps, window titles, keystrokes or game
/// outcomes. The record is descriptive and is deliberately not accepted as
/// evidence for profile adjustment.
/// </summary>
public sealed record TransformationRunSummary
{
    public string SchemaVersion { get; init; } =
        TransformationRunFormat.CurrentSchemaVersion;

    /// <summary>Opaque random identifier generated for this run.</summary>
    public required string Id { get; init; }

    public required DateTime StartedAtUtc { get; init; }

    public required DateTime EndedAtUtc { get; init; }

    public required string AppVersion { get; init; }

    public required string Platform { get; init; }

    public required string ApplicationBoundary { get; init; }

    public string GainModeDescription { get; init; } = string.Empty;

    public double HorizontalGain { get; init; } = 1.0;

    public double VerticalGain { get; init; } = 1.0;

    public string AdapterDescription { get; init; } = string.Empty;

    public TransformationRunStatus Status { get; init; } =
        TransformationRunStatus.Completed;

    /// <summary>Time the boundary matched and transformation could apply.</summary>
    public long BoundaryMatchedMilliseconds { get; init; }

    /// <summary>Time the run was armed and waiting for the boundary.</summary>
    public long BoundaryWaitingMilliseconds { get; init; }

    /// <summary>How many times the boundary moved from waiting to matched.</summary>
    public int BoundaryMatchCount { get; init; }

    public long TransformedEvents { get; init; }

    public long PassedThroughEvents { get; init; }

    public int PanicActivations { get; init; }

    public int ResumeActivations { get; init; }

    public long BypassMilliseconds { get; init; }

    /// <summary>
    /// Eight direction-sector counters for transformed movement only. Every
    /// serialized summary has exactly
    /// <see cref="TransformationRunBuckets.DirectionSectorCount"/> entries.
    /// </summary>
    public IReadOnlyList<long> DirectionSectorCounts { get; init; } = [];

    /// <summary>
    /// Six coarse magnitude-band counters for transformed movement only.
    /// </summary>
    public IReadOnlyList<long> MagnitudeBucketCounts { get; init; } = [];

    /// <summary>True when the platform could not report the foreground boundary.</summary>
    public bool BoundaryProbeUnavailable { get; init; }

    /// <summary>Number of failed injected-event writes reported by the adapter.</summary>
    public long InjectionFailureCount { get; init; }

    /// <summary>True when capture stopped at its documented limit.</summary>
    public bool CapReached { get; init; }

    /// <summary>True when any aggregate section is incomplete.</summary>
    public bool IsPartial { get; init; }
}
