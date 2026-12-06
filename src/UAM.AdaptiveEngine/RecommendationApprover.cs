using UAM.Core.Models;

namespace UAM.AdaptiveEngine;

/// <summary>
/// The explicit boundary between a calculated recommendation and a profile
/// that may be exported or applied. Nothing is approved implicitly.
/// </summary>
public sealed class RecommendationApprover
{
    public GameProfile Approve(
        OptimizationRecommendation recommendation,
        string approvedBy = "local-user")
    {
        ArgumentNullException.ThrowIfNull(recommendation);
        ArgumentException.ThrowIfNullOrWhiteSpace(approvedBy);

        if (!recommendation.IsActionable)
        {
            throw new InvalidOperationException(
                "This recommendation is not actionable and cannot be approved: " +
                recommendation.Reason);
        }

        if (!recommendation.RequiresApproval)
        {
            throw new InvalidOperationException(
                "This recommendation does not require approval.");
        }

        return recommendation.ProposedProfile with
        {
            UpdatedAtUtc = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Approves a recommendation with gains the user supplied. The overrides
    /// are validated here, not by the caller: every value must be finite and
    /// positive, and every key must already exist in the proposed profile, so
    /// a custom approval can never add a direction or speed band that was not
    /// measured. A recommendation that is not actionable still cannot be
    /// approved, with or without overrides.
    /// </summary>
    public GameProfile Approve(
        OptimizationRecommendation recommendation,
        GainOverrides? overrides,
        string approvedBy = "local-user")
    {
        var approved = Approve(recommendation, approvedBy);

        if (overrides is null)
        {
            return approved;
        }

        return approved with
        {
            DirectionalGains = ApplyOverrides(
                approved.DirectionalGains,
                overrides.DirectionalGains,
                "directional"),
            SpeedGains = ApplyOverrides(
                approved.SpeedGains,
                overrides.SpeedGains,
                "speed")
        };
    }

    private static IReadOnlyDictionary<TKey, double> ApplyOverrides<TKey>(
        IReadOnlyDictionary<TKey, double> proposed,
        IReadOnlyDictionary<TKey, double> overrides,
        string kind)
        where TKey : notnull
    {
        var merged = new Dictionary<TKey, double>(proposed);

        foreach (var (key, gain) in overrides)
        {
            if (!proposed.ContainsKey(key))
            {
                throw new InvalidOperationException(
                    $"The {kind} gain '{key}' is not part of the proposed " +
                    "profile, so it cannot be overridden.");
            }

            if (!double.IsFinite(gain) || gain <= 0)
            {
                throw new InvalidOperationException(
                    $"The custom {kind} gain for '{key}' must be a positive " +
                    $"number; received '{gain}'.");
            }

            merged[key] = gain;
        }

        return merged;
    }
}
