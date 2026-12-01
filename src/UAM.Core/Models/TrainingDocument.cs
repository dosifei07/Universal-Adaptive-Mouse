using System.Text.Json;
using System.Text.Json.Serialization;

namespace UAM.Core.Models;

/// <summary>
/// Version information for the canonical training document format. Providers
/// convert their data into this format; the format, not the provider, decides
/// how UAM stores and analyses observations.
/// </summary>
public static class TrainingDocumentFormat
{
    public const string CurrentSchemaVersion = "1.1";

    public const int SupportedMajorVersion = 1;

    public const int CurrentMinorVersion = 1;
}

/// <summary>
/// A versioned, provenance-carrying envelope around provider-neutral training
/// observations. <see cref="Capture"/> is an optional provider-specific payload
/// (for example UAM Lab's raw pointer samples); UAM's analysers only consume
/// <see cref="Observations"/>.
/// </summary>
public sealed record TrainingDocument
{
    public string SchemaVersion { get; init; } =
        TrainingDocumentFormat.CurrentSchemaVersion;

    /// <summary>Registry id of the provider that produced the data.</summary>
    public required string Provider { get; init; }

    /// <summary>How the data was captured, e.g. "json-import" or "2d-canvas".</summary>
    public required string CaptureMethod { get; init; }

    /// <summary>The provider's session identifier. Part of the import identity.</summary>
    public required string SourceSessionId { get; init; }

    /// <summary>Study participant id; null for legacy and non-study data.</summary>
    public string? ParticipantId { get; init; }

    /// <summary>
    /// Condition for this document. A document represents one block, so mixed
    /// conditions in a session are imported as separate block-aware documents
    /// that share the same source session id.
    /// </summary>
    public StudyCondition Condition { get; init; } = StudyConditions.Default;

    public StudyPhase StudyPhase { get; init; } = StudyConditions.DefaultPhase;

    public bool IsReturnToBaseline { get; init; }

    public int BlockIndex { get; init; }

    public LabGainSet? AppliedGains { get; init; }

    public string? GainsHash { get; init; }

    public long? RandomSeed { get; init; }

    public int? LatinSquareRow { get; init; }

    /// <summary>
    /// Study identifier the data belongs to (for example
    /// <see cref="StudyIds.UamV04"/>). Null for pre-v0.4 data.
    /// </summary>
    public string? StudyId { get; init; }

    /// <summary>
    /// True for a pilot rehearsal before registration. The tag follows the
    /// document into its JSON so pilot data is recognisable, and study import
    /// refuses it whatever study id it claims. Omitted when false, so existing
    /// documents and their content hashes are unchanged.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsPilot { get; init; }

    /// <summary>
    /// Session-level exclusion tag. The data is kept and marked, never deleted,
    /// so a report can include and exclude it. Omitted when the session has no
    /// exclusion, which keeps existing documents and hashes unchanged.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExclusionReason { get; init; }

    /// <summary>
    /// Trailing window, in milliseconds, used to select a gain for a movement
    /// sample. Must be positive when present.
    /// </summary>
    public double? GainWindowMilliseconds { get; init; }

    public HardwareMetadata? Hardware { get; init; }

    public DisplayMetadata? Display { get; init; }

    public required IReadOnlyList<TrainingObservation> Observations { get; init; }

    /// <summary>Optional raw capture payload preserved for provenance.</summary>
    public JsonElement? Capture { get; init; }
}
