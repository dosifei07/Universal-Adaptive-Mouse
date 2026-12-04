namespace UAM.Core.Models;

/// <summary>
/// The block discriminator used by import identity. A session may contain
/// blocks with the same condition (A and A'), so the return-to-baseline flag
/// and block index are part of the key.
/// </summary>
public readonly record struct ImportBlock(
    StudyCondition Condition,
    StudyPhase StudyPhase,
    bool IsReturnToBaseline,
    int BlockIndex)
{
    public static ImportBlock From(ImportRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new ImportBlock(
            record.Condition,
            record.StudyPhase,
            record.IsReturnToBaseline,
            record.BlockIndex);
    }

    public static ImportBlock From(TrainingDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new ImportBlock(
            document.Condition,
            document.StudyPhase,
            document.IsReturnToBaseline,
            document.BlockIndex);
    }
}

public enum ImportOutcome
{
    Imported,
    Duplicate,
    Rejected
}

/// <summary>
/// Provenance for one imported document. The base identity is provider +
/// source session + content hash; the block discriminator keeps A and A' (and
/// other blocks sharing a source session) from colliding during duplicate
/// detection.
/// </summary>
public sealed record ImportRecord
{
    public required string Id { get; init; }

    public required string Provider { get; init; }

    public required string SourceSessionId { get; init; }

    public StudyCondition Condition { get; init; } = StudyConditions.Default;

    public StudyPhase StudyPhase { get; init; } = StudyConditions.DefaultPhase;

    public bool IsReturnToBaseline { get; init; }

    public int BlockIndex { get; init; }

    /// <summary>Study identifier recorded on the imported document.</summary>
    public string? StudyId { get; init; }

    /// <summary>Gain-selection window recorded on the imported document.</summary>
    public double? GainWindowMilliseconds { get; init; }

    /// <summary>Lower-case SHA-256 of the exact document content.</summary>
    public required string ContentHash { get; init; }

    public string CaptureMethod { get; init; } = "";

    public int ObservationCount { get; init; }

    public DateTime FirstImportedAtUtc { get; init; }

    public DateTime LastImportedAtUtc { get; init; }

    public int ImportCount { get; init; }
}
