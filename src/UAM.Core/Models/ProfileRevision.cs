namespace UAM.Core.Models;

/// <summary>
/// A saved copy of an approved profile, written just before that profile is
/// replaced. It is what lets the user undo a bad tweak: the copy still carries
/// the gains, the approval tag and the source recommendation, so a restore is a
/// normal approved profile again.
/// </summary>
public sealed record ProfileRevision
{
    public required string Id { get; init; }

    public required string GameId { get; init; }

    public required GameProfile Profile { get; init; }

    /// <summary>The approved profile this copy replaced.</summary>
    public string? SourceProfileId { get; init; }

    /// <summary>The recommendation the replaced profile came from.</summary>
    public string? RecommendationId { get; init; }

    public required DateTime CreatedAtUtc { get; init; }

    /// <summary>Who owned the profile that was replaced.</summary>
    public string Actor { get; init; } = "local-user";

    /// <summary>Why the copy exists, e.g. <see cref="ProfileRevisionReasons.Superseded"/>.</summary>
    public string Reason { get; init; } = ProfileRevisionReasons.Superseded;

    public bool IsManuallyEdited { get; init; }

    public ApprovedGainBasis GainBasis { get; init; } = ApprovedGainBasis.Recommended;
}

/// <summary>The recorded reasons a revision exists.</summary>
public static class ProfileRevisionReasons
{
    /// <summary>A newer approved profile replaced this one.</summary>
    public const string Superseded = "superseded";

    /// <summary>An older revision was restored, so the replaced profile was kept.</summary>
    public const string Restored = "restored";
}
