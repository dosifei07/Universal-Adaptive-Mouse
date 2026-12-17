using UAM.Core.Models;

namespace UAM.Core.Validation;

/// <summary>
/// Rejects a run summary that could not have come from the aggregate-only
/// format. The checks are structural: they keep malformed, oversized or
/// out-of-range records out of storage without adding any raw movement shape.
/// </summary>
public static class TransformationRunSummaryValidator
{
    public static void Validate(TransformationRunSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        if (string.IsNullOrWhiteSpace(summary.SchemaVersion))
        {
            throw new ArgumentException(
                "A transformation run summary needs a schema version.",
                nameof(summary));
        }

        if (string.IsNullOrWhiteSpace(summary.Id))
        {
            throw new ArgumentException(
                "A transformation run summary needs an id.",
                nameof(summary));
        }

        if (summary.Id.Length > 64)
        {
            throw new ArgumentException(
                "A transformation run summary id is limited to 64 characters.",
                nameof(summary));
        }

        if (summary.StartedAtUtc.Kind == DateTimeKind.Local)
        {
            throw new ArgumentException(
                "Transformation run times must be UTC.",
                nameof(summary));
        }

        if (summary.EndedAtUtc.Kind == DateTimeKind.Local)
        {
            throw new ArgumentException(
                "Transformation run times must be UTC.",
                nameof(summary));
        }

        if (summary.EndedAtUtc < summary.StartedAtUtc)
        {
            throw new ArgumentException(
                "A transformation run cannot end before it starts.",
                nameof(summary));
        }

        RequireText(summary.AppVersion, 40, "app version", nameof(summary));
        RequireText(summary.Platform, 40, "platform", nameof(summary));
        RequireText(
            summary.ApplicationBoundary,
            500,
            "application boundary",
            nameof(summary));
        RequireText(
            summary.GainModeDescription,
            200,
            "gain mode description",
            nameof(summary));
        RequireText(
            summary.AdapterDescription,
            500,
            "adapter description",
            nameof(summary));

        if (!double.IsFinite(summary.HorizontalGain) ||
            !double.IsFinite(summary.VerticalGain))
        {
            throw new ArgumentException(
                "Transformation gains must be finite.",
                nameof(summary));
        }

        if (!Enum.IsDefined(summary.Status))
        {
            throw new ArgumentException(
                "The transformation run status is not defined.",
                nameof(summary));
        }

        RequireNonNegative(summary.BoundaryMatchedMilliseconds, "matched time");
        RequireNonNegative(summary.BoundaryWaitingMilliseconds, "waiting time");
        RequireNonNegative(summary.BoundaryMatchCount, "boundary match count");
        RequireNonNegative(summary.TransformedEvents, "transformed event count");
        RequireNonNegative(summary.PassedThroughEvents, "passed-through count");
        RequireNonNegative(summary.PanicActivations, "panic activation count");
        RequireNonNegative(summary.ResumeActivations, "resume activation count");
        RequireNonNegative(summary.BypassMilliseconds, "bypass time");
        RequireNonNegative(summary.InjectionFailureCount, "injection failure count");

        ValidateCounters(
            summary.DirectionSectorCounts,
            TransformationRunBuckets.DirectionSectorCount,
            "direction sector");
        ValidateCounters(
            summary.MagnitudeBucketCounts,
            TransformationRunBuckets.MagnitudeBucketCount,
            "magnitude bucket");
    }

    private static void ValidateCounters(
        IReadOnlyList<long>? counters,
        int expected,
        string label)
    {
        if (counters is null || counters.Count != expected)
        {
            throw new ArgumentException(
                $"A transformation run summary needs exactly {expected} " +
                $"{label} counters.");
        }

        foreach (var value in counters)
        {
            RequireNonNegative(value, label + " count");
        }
    }

    private static void RequireText(
        string? value,
        int maximumLength,
        string label,
        string parameter)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException(
                $"A transformation run summary needs a {label}.",
                parameter);
        }

        if (value.Length > maximumLength)
        {
            throw new ArgumentException(
                $"The {label} is limited to {maximumLength} characters.",
                parameter);
        }
    }

    private static void RequireNonNegative(long value, string label)
    {
        if (value < 0)
        {
            throw new ArgumentException(
                $"The transformation run {label} cannot be negative.",
                "summary");
        }
    }
}
