using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using UAM.Core.Models;

namespace UAM.Core.Serialization;

/// <summary>Thrown when a document declares an unsupported schema version.</summary>
public sealed class TrainingDocumentVersionException : Exception
{
    public TrainingDocumentVersionException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Reads and writes the canonical, versioned training document. A document is
/// a JSON object with provenance plus an observations array. For backwards
/// compatibility a bare observation array is still accepted and wrapped in a
/// canonical envelope. Documents written before schema 1.1 are treated as
/// baseline (condition A) calibration data.
/// </summary>
public static class TrainingDocumentJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    public static TrainingDocument Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        using var parsed = JsonDocument.Parse(json);

        if (parsed.RootElement.ValueKind == JsonValueKind.Array)
        {
            var legacy = Normalize(FromLegacyArray(json, parsed.RootElement));
            Validate(legacy);
            return legacy;
        }

        if (parsed.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException(
                "A training document must be a JSON object or a legacy " +
                "observation array.");
        }

        var document = JsonSerializer.Deserialize<TrainingDocument>(json, Options)
            ?? throw new JsonException("The training document was empty.");

        ValidateVersion(document);
        var normalized = Normalize(document);
        Validate(normalized);
        return normalized;
    }

    public static bool TryDeserialize(
        string json,
        out TrainingDocument? document,
        out string? error)
    {
        try
        {
            document = Deserialize(json);
            error = null;
            return true;
        }
        catch (Exception exception) when (
            exception is JsonException or
            TrainingDocumentVersionException or
            ArgumentException)
        {
            document = null;
            error = exception.Message;
            return false;
        }
    }

    public static string Serialize(TrainingDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var normalized = Normalize(document);
        Validate(normalized);
        return JsonSerializer.Serialize(normalized, Options);
    }

    /// <summary>
    /// Applies document-level block metadata to rows and validates the result.
    /// Importers call this for documents built in memory (for example by UAM
    /// Lab) rather than read from JSON.
    /// </summary>
    public static TrainingDocument Prepare(TrainingDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var normalized = Normalize(document);
        Validate(normalized);
        return normalized;
    }

    /// <summary>
    /// Lower-case SHA-256 of the exact document bytes. The hash is part of the
    /// import identity, so white-space changes count as a different document.
    /// </summary>
    public static string ComputeContentHash(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexStringLower(bytes);
    }

    private static TrainingDocument FromLegacyArray(
        string json,
        JsonElement root)
    {
        var observations = JsonSerializer.Deserialize<List<TrainingObservation>>(
            root.GetRawText(),
            Options) ?? [];

        if (observations.Count == 0)
        {
            throw new JsonException("No training observations were found.");
        }

        var sourceSessionId = observations
            .Select(x => x.SessionId)
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))
            ?? "legacy-" + ComputeContentHash(json)[..12];

        return new TrainingDocument
        {
            SchemaVersion = TrainingDocumentFormat.CurrentSchemaVersion,
            Provider = ProviderRegistry.CanonicalJson,
            CaptureMethod = "legacy-json",
            SourceSessionId = sourceSessionId,
            Observations = observations
        };
    }

    private static void ValidateVersion(TrainingDocument document)
    {
        if (string.IsNullOrWhiteSpace(document.SchemaVersion))
        {
            throw new JsonException("The document has no schema version.");
        }

        var parts = document.SchemaVersion.Split('.');

        if (parts.Length < 2 ||
            !int.TryParse(parts[0], out var major) ||
            !int.TryParse(parts[1], out _))
        {
            throw new TrainingDocumentVersionException(
                $"Schema version '{document.SchemaVersion}' is not a valid version.");
        }

        if (major > TrainingDocumentFormat.SupportedMajorVersion)
        {
            throw new TrainingDocumentVersionException(
                $"Schema version '{document.SchemaVersion}' is newer than this " +
                $"build supports (major {TrainingDocumentFormat.SupportedMajorVersion}).");
        }

        if (major < 1)
        {
            throw new TrainingDocumentVersionException(
                $"Schema version '{document.SchemaVersion}' is not supported.");
        }
    }

    private static void Validate(TrainingDocument document)
    {
        ValidateVersion(document);

        if (string.IsNullOrWhiteSpace(document.Provider))
        {
            throw new JsonException("The document has no provider.");
        }

        if (string.IsNullOrWhiteSpace(document.CaptureMethod))
        {
            throw new JsonException("The document has no capture method.");
        }

        if (string.IsNullOrWhiteSpace(document.SourceSessionId))
        {
            throw new JsonException("The document has no source session id.");
        }

        if (!Enum.IsDefined(document.Condition))
        {
            throw new JsonException(
                $"The document has an unknown condition: {document.Condition}.");
        }

        if (!Enum.IsDefined(document.StudyPhase))
        {
            throw new JsonException(
                $"The document has an unknown study phase: {document.StudyPhase}.");
        }

        if (document.Observations is null || document.Observations.Count == 0)
        {
            throw new JsonException("The document contains no observations.");
        }

        if (StudyConditions.IsAdjusted(document.Condition) &&
            document.AppliedGains is null)
        {
            throw new JsonException(
                "The document claims an adjusted condition without recorded gains.");
        }

        ValidateGainWindow(
            document.GainWindowMilliseconds,
            "The document");

        ValidateStudyBlock(
            document.Condition,
            document.StudyPhase,
            document.AppliedGains,
            "The document");

        foreach (var observation in document.Observations)
        {
            if (!Enum.IsDefined(observation.Condition))
            {
                throw new JsonException(
                    $"Observation '{observation.SessionId}' has an unknown " +
                    $"condition: {observation.Condition}.");
            }

            if (!Enum.IsDefined(observation.StudyPhase))
            {
                throw new JsonException(
                    $"Observation '{observation.SessionId}' has an unknown " +
                    $"study phase: {observation.StudyPhase}.");
            }

            if (!Enum.IsDefined(observation.MovementKind))
            {
                throw new JsonException(
                    $"Observation '{observation.SessionId}' has an unknown " +
                    $"movement kind: {observation.MovementKind}.");
            }

            if (StudyConditions.IsAdjusted(observation.Condition) &&
                observation.AppliedGains is null)
            {
                throw new JsonException(
                    $"Observation '{observation.SessionId}' claims condition " +
                    $"{observation.Condition} without recorded gains.");
            }

            ValidateGainWindow(
                observation.GainWindowMilliseconds,
                $"Observation '{observation.SessionId}'");

            ValidateStudyBlock(
                observation.Condition,
                observation.StudyPhase,
                observation.AppliedGains,
                $"Observation '{observation.SessionId}'");
        }
    }

    /// <summary>
    /// Protocol section 14.1: a recorded gain-selection window must be a
    /// positive, finite number of milliseconds.
    /// </summary>
    private static void ValidateGainWindow(double? window, string label)
    {
        if (window is null)
        {
            return;
        }

        if (!double.IsFinite(window.Value) || window.Value <= 0)
        {
            throw new JsonException(
                $"{label} records an invalid gain window: {window.Value}.");
        }
    }

    /// <summary>
    /// Protocol section 13.1: adjusted conditions only exist in the
    /// experimental phase, and a baseline calibration block must record
    /// neutral gains (or none at all).
    /// </summary>
    private static void ValidateStudyBlock(
        StudyCondition condition,
        StudyPhase phase,
        LabGainSet? gains,
        string label)
    {
        if (StudyConditions.IsAdjusted(condition) &&
            phase != StudyPhase.Experimental)
        {
            throw new JsonException(
                $"{label} claims adjusted condition {condition} outside the " +
                "experimental phase.");
        }

        if (condition == StudyCondition.A &&
            phase == StudyPhase.Calibration &&
            gains is not null &&
            !gains.IsNeutral())
        {
            throw new JsonException(
                $"{label} records non-neutral gains for a baseline " +
                "calibration block.");
        }
    }

    /// <summary>
    /// Applies the document's block metadata to rows that did not carry their
    /// own. Legacy (1.0) documents therefore normalise to condition A during
    /// calibration without inventing any adjusted-condition data.
    /// </summary>
    private static TrainingDocument Normalize(TrainingDocument document)
    {
        var documentHasExplicitBlock =
            document.Condition != StudyConditions.Default ||
            document.StudyPhase != StudyConditions.DefaultPhase ||
            document.IsReturnToBaseline ||
            document.BlockIndex != 0;

        var documentGains = document.AppliedGains;
        var documentHash = documentGains?.ComputeHash() ?? document.GainsHash;

        if (document.GainsHash is not null &&
            documentGains is not null &&
            !string.Equals(
                document.GainsHash,
                documentHash,
                StringComparison.Ordinal))
        {
            throw new JsonException(
                "The document gainsHash does not match its applied gains.");
        }

        var observations = document.Observations
            .Select(observation =>
            {
                var condition = documentHasExplicitBlock
                    ? document.Condition
                    : observation.Condition;

                var phase = documentHasExplicitBlock
                    ? document.StudyPhase
                    : observation.StudyPhase;

                var returnToBaseline = documentHasExplicitBlock
                    ? document.IsReturnToBaseline
                    : observation.IsReturnToBaseline;

                var blockIndex = documentHasExplicitBlock
                    ? document.BlockIndex
                    : observation.BlockIndex;

                var gains = observation.AppliedGains ?? documentGains;
                var hash = gains?.ComputeHash() ?? observation.GainsHash;

                if (observation.GainsHash is not null &&
                    gains is not null &&
                    !string.Equals(
                        observation.GainsHash,
                        hash,
                        StringComparison.Ordinal))
                {
                    throw new JsonException(
                        $"Observation '{observation.SessionId}' has a gainsHash " +
                        "that does not match its applied gains.");
                }

                return observation with
                {
                    Condition = condition,
                    StudyPhase = phase,
                    IsReturnToBaseline = returnToBaseline,
                    BlockIndex = blockIndex,
                    AppliedGains = gains,
                    GainsHash = hash,
                    RandomSeed = observation.RandomSeed ?? document.RandomSeed,
                    LatinSquareRow =
                        observation.LatinSquareRow ?? document.LatinSquareRow,
                    ParticipantId =
                        observation.ParticipantId ?? document.ParticipantId,
                    StudyId = observation.StudyId ?? document.StudyId,
                    GainWindowMilliseconds =
                        observation.GainWindowMilliseconds ??
                        document.GainWindowMilliseconds,
                    ExclusionReason =
                        observation.ExclusionReason ?? document.ExclusionReason
                };
            })
            .ToList();

        return document with
        {
            AppliedGains = documentGains,
            GainsHash = documentHash,
            Observations = observations
        };
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        options.Converters.Add(
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));

        return options;
    }
}
