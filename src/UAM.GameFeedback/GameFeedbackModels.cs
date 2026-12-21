namespace UAM.GameFeedback;

/// <summary>Version information for the local game feedback format.</summary>
public static class GameFeedbackFormat
{
    public const string CurrentSchemaVersion = "1.0";

    public const int SupportedMajorVersion = 1;

    /// <summary>Audio is always processed as 48 kHz mono float frames.</summary>
    public const int SampleRate = 48_000;

    /// <summary>Detector frame length: 10 ms at 48 kHz.</summary>
    public const int FrameSamples = 480;

    public const long FrameMilliseconds = 10;

    /// <summary>Number of frequency-band features in one feature vector.</summary>
    public const int FeatureCount = 16;

    /// <summary>Documented validation gate for showing an inferred rate.</summary>
    public const int MinimumValidationTriggerPulls = 50;

    public const double MinimumValidationPrecision = 0.95;

    public const double MinimumValidationRecall = 0.80;
}

/// <summary>Lifecycle state of one locally calibrated game profile.</summary>
public enum GameFeedbackProfileStatus
{
    Unvalidated,
    Validated,
    Disabled
}

/// <summary>How one inferred-feedback run ended.</summary>
public enum GameFeedbackRunStatus
{
    Completed,
    AudioUnavailable,
    ProfileInvalid,
    Interrupted,
    Truncated,
    CaptureFailed,
    AutomaticFireUnsupported
}

/// <summary>Where the audio passed through the in-memory detector buffer.</summary>
public enum GameFeedbackAudioSourceKind
{
    PerProcess,
    SystemWide
}

/// <summary>Non-fatal capture quality notes. These never prove a game outcome.</summary>
[Flags]
public enum GameFeedbackQualityFlag
{
    None = 0,
    AudioSourceChanged = 1,
    PacketLoss = 2,
    AudioGap = 4,
    ProfileUnvalidated = 8,
    AutomaticFireUnsupported = 16,
    RunIncomplete = 32,
    Truncated = 64,
    SourceSystemWide = 128
}

/// <summary>
/// A compact local calibration profile. It stores only a derived feature
/// template and validation metadata: never raw audio, clips or spectrograms.
/// </summary>
public sealed record GameFeedbackProfile
{
    public string SchemaVersion { get; init; } =
        GameFeedbackFormat.CurrentSchemaVersion;

    public required string Id { get; init; }

    public required string GameId { get; init; }

    public string Boundary { get; init; } = string.Empty;

    public required string Platform { get; init; }

    public DateTime CreatedAtUtc { get; init; }

    public DateTime UpdatedAtUtc { get; init; }

    public int ProfileVersion { get; init; } = 1;

    public int TemplateVersion { get; init; } = 1;

    /// <summary>Normalized derived feature template; no sample data.</summary>
    public IReadOnlyList<double> FeatureVector { get; init; } = [];

    public int ClickWindowMilliseconds { get; init; } = 150;

    public double DetectionThreshold { get; init; } = 0.85;

    /// <summary>Labelled trigger pulls used for calibration/validation.</summary>
    public int ValidationTriggerPulls { get; init; }

    public int ValidationHits { get; init; }

    public int ValidationFalsePositives { get; init; }

    public int ValidationFalseNegatives { get; init; }

    public double ValidationPrecision { get; init; }

    public double ValidationRecall { get; init; }

    public GameFeedbackProfileStatus Status { get; init; } =
        GameFeedbackProfileStatus.Unvalidated;

    /// <summary>Whether this profile was calibrated per-process or system-wide.</summary>
    public GameFeedbackAudioSourceKind AudioSourceKind { get; init; } =
        GameFeedbackAudioSourceKind.SystemWide;

    /// <summary>
    /// True only when the user accepted that system-wide capture includes
    /// other audio such as voice chat or music.
    /// </summary>
    public bool SystemAudioAcknowledged { get; init; }

    public bool MeetsValidationGate =>
        ValidationTriggerPulls >= GameFeedbackFormat.MinimumValidationTriggerPulls &&
        ValidationPrecision >= GameFeedbackFormat.MinimumValidationPrecision &&
        ValidationRecall >= GameFeedbackFormat.MinimumValidationRecall;

    public bool SourceModeAllowed =>
        AudioSourceKind == GameFeedbackAudioSourceKind.PerProcess ||
        SystemAudioAcknowledged;

    public bool IsValidated =>
        Status == GameFeedbackProfileStatus.Validated &&
        MeetsValidationGate &&
        SourceModeAllowed &&
        FeatureVector.Count == GameFeedbackFormat.FeatureCount;
}

/// <summary>
/// Aggregate record of one inferred-feedback run. It is deliberately separate
/// from TransformationRuns and stores no raw audio, samples, clips,
/// spectrograms, coordinates, per-event timestamps, titles, keystrokes, game
/// state or outcomes. Counts are an inferred proxy, not game telemetry.
/// </summary>
public sealed record GameFeedbackRunSummary
{
    public string SchemaVersion { get; init; } =
        GameFeedbackFormat.CurrentSchemaVersion;

    public required string Id { get; init; }

    /// <summary>Optional link to the transformation run summary.</summary>
    public string? TransformationRunId { get; init; }

    public required string ProfileId { get; init; }

    public required string GameId { get; init; }

    public int ProfileVersion { get; init; } = 1;

    public required DateTime StartedAtUtc { get; init; }

    public required DateTime EndedAtUtc { get; init; }

    public required string Platform { get; init; }

    public GameFeedbackAudioSourceKind AudioSourceKind { get; init; } =
        GameFeedbackAudioSourceKind.SystemWide;

    public string AudioSourceDescription { get; init; } = string.Empty;

    public GameFeedbackRunStatus Status { get; init; } =
        GameFeedbackRunStatus.Completed;

    public long TriggerPulls { get; init; }

    public long TriggerPullsWithHit { get; init; }

    public long HitmarkerEvents { get; init; }

    public long MultiHitTriggerPulls { get; init; }

    public long AmbiguousEvents { get; init; }

    public long AudioFramesProcessed { get; init; }

    public long AudioGapMilliseconds { get; init; }

    public int ValidationTriggerPullsSnapshot { get; init; }

    public double ValidationPrecisionSnapshot { get; init; }

    public double ValidationRecallSnapshot { get; init; }

    public GameFeedbackQualityFlag QualityFlags { get; init; } =
        GameFeedbackQualityFlag.None;

    public bool IsPartial { get; init; }

    /// <summary>
    /// True only when the validation gate passed, the run completed, the
    /// audio source stayed stable and the fire mode was supported. Only then
    /// may the inferred rate be shown.
    /// </summary>
    public bool CanShowInferredRate =>
        Status == GameFeedbackRunStatus.Completed &&
        !IsPartial &&
        TriggerPulls > 0 &&
        ValidationTriggerPullsSnapshot >= GameFeedbackFormat.MinimumValidationTriggerPulls &&
        ValidationPrecisionSnapshot >=
            GameFeedbackFormat.MinimumValidationPrecision &&
        ValidationRecallSnapshot >= GameFeedbackFormat.MinimumValidationRecall &&
        (QualityFlags & (GameFeedbackQualityFlag.AudioSourceChanged |
                         GameFeedbackQualityFlag.PacketLoss |
                         GameFeedbackQualityFlag.AudioGap |
                         GameFeedbackQualityFlag.ProfileUnvalidated |
                         GameFeedbackQualityFlag.AutomaticFireUnsupported |
                         GameFeedbackQualityFlag.RunIncomplete |
                         GameFeedbackQualityFlag.Truncated)) == 0;
}

public static class GameFeedbackClaims
{
    public const string PlainStatement =
        "This is inferred from audio and click timing. It is not game " +
        "telemetry, does not prove an enemy was hit, and is not evidence " +
        "that the gains helped.";
}
