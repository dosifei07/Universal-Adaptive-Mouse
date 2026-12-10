using UAM.Core.Models;

namespace UAM.Data.Entities;

/// <summary>
/// Persistence-only shape for a saved copy of an approved profile. The profile
/// is stored as canonical JSON, as the approved profile itself is.
/// </summary>
public sealed class ProfileRevisionEntity
{
    public string Id { get; set; } = "";

    public string GameId { get; set; } = "";

    public string ProfileJson { get; set; } = "";

    public string? SourceProfileId { get; set; }

    public string? RecommendationId { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public string Actor { get; set; } = "";

    public string Reason { get; set; } = "";

    public bool IsManuallyEdited { get; set; }

    public ApprovedGainBasis GainBasis { get; set; }
}
