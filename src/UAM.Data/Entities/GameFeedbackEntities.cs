namespace UAM.Data.Entities;

/// <summary>
/// Persistence-only shape for a local game feedback calibration profile. The
/// derived feature template is stored as versioned JSON; no raw audio is kept.
/// </summary>
public sealed class GameFeedbackProfileEntity
{
    public string Id { get; set; } = "";

    public string GameId { get; set; } = "";

    public string Boundary { get; set; } = "";

    public string Platform { get; set; } = "";

    public int Status { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public string ProfileJson { get; set; } = "";
}

/// <summary>
/// Persistence-only shape for one inferred game feedback run. It lives in its
/// own table, separate from TransformationRuns and all training tables.
/// </summary>
public sealed class GameFeedbackRunEntity
{
    public string Id { get; set; } = "";

    public string? TransformationRunId { get; set; }

    public string ProfileId { get; set; } = "";

    public string GameId { get; set; } = "";

    public DateTime StartedAtUtc { get; set; }

    public DateTime EndedAtUtc { get; set; }

    public int Status { get; set; }

    public string SchemaVersion { get; set; } = "";

    public string SummaryJson { get; set; } = "";
}
