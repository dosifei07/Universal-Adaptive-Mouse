namespace UAM.Data.Entities;

/// <summary>
/// Persistence-only shape for an opted-in transformation-run summary. The
/// aggregate payload is stored as canonical versioned JSON in its own table,
/// never in training-session or observation tables.
/// </summary>
public sealed class TransformationRunEntity
{
    public string Id { get; set; } = "";

    public DateTime StartedAtUtc { get; set; }

    public DateTime EndedAtUtc { get; set; }

    public int Status { get; set; }

    public string ApplicationBoundary { get; set; } = "";

    public string SchemaVersion { get; set; } = "";

    public string SummaryJson { get; set; } = "";
}
