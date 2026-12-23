using UAM.Core.Models;
using UAM.GameFeedback;

namespace UAM.Desktop.ViewModels;

/// <summary>What kind of line the assistant just read.</summary>
public enum AssistantMessageKind
{
    Tip,
    GameComment,
    Compliment
}

/// <summary>One line the assistant showed and tried to speak.</summary>
public sealed record AssistantMessageItem(string KindLabel, string Text);

/// <summary>
/// The stored facts the assistant may talk about. Every field comes from an
/// application service or from nothing; the assistant never invents a result.
/// </summary>
public sealed record AssistantContext
{
    public int SessionCount { get; init; }

    public int ObservationCount { get; init; }

    public int GameCount { get; init; }

    public int PendingApprovalCount { get; init; }

    public string? ActiveProfileGameId { get; init; }

    public GameFeedbackRunSummary? LatestFeedbackRun { get; init; }

    /// <summary>
    /// Older feedback runs, used only for a like-for-like inferred-share
    /// comparison. Never required for a single-run comment.
    /// </summary>
    public IReadOnlyList<GameFeedbackRunSummary> EarlierFeedbackRuns { get; init; } = [];

    public TransformationRunSummary? LatestTransformationRun { get; init; }

    /// <summary>False when the feedback store could not be read.</summary>
    public bool FeedbackRunsAvailable { get; init; } = true;

    /// <summary>False when the transformation run store could not be read.</summary>
    public bool TransformationRunsAvailable { get; init; } = true;
}

/// <summary>
/// Selects a fixed, pre-recorded line for the stored context and turn number.
/// Tips and compliments use every eligible line in documented order; game
/// comments use only the first matching branch. The same context and turn
/// always give the same line.
///
/// Game comments follow the same honesty rules as the feedback page: they
/// never claim an enemy was hit, that aim improved or that gains helped, and
/// any detected hitmarker figure is labelled as inferred from audio. A
/// comparison is made only between two validated runs of the same game,
/// profile version and audio source, each with enough trigger pulls, and is
/// always described as descriptive only, never as proof that a setting helped.
/// </summary>
public static class AssistantMessages
{
    /// <summary>
    /// Minimum observed trigger pulls in each of two validated runs before the
    /// assistant compares their inferred share. This is a comment rule, not
    /// part of the 50-pull calibration gate.
    /// </summary>
    public const long MinimumComparableTriggerPulls = 50;

    public const string BranchIncomplete = "capture-incomplete";
    public const string BranchAutoFire = "capture-auto-fire";
    public const string BranchNoPulls = "capture-no-pulls";
    public const string BranchComparisonHigher = "comparison-higher";
    public const string BranchComparisonLower = "comparison-lower";
    public const string BranchComparisonSame = "comparison-same";
    public const string BranchRate = "capture-rate";
    public const string BranchRateHidden = "capture-rate-hidden";
    public const string BranchTransformation = "transformation";
    public const string BranchSessions = "sessions";
    public const string BranchNoData = "no-data";

    public static AssistantLine SelectTip(AssistantContext context, int turn)
    {
        ArgumentNullException.ThrowIfNull(context);

        var pool = AssistantVoiceLines.All
            .Where(line => line.Kind == AssistantMessageKind.Tip &&
                TipApplies(line.Condition, context))
            .ToList();

        return pool[PositiveModulo(turn, pool.Count)];
    }

    public static AssistantLine SelectGameComment(AssistantContext context, int turn)
    {
        ArgumentNullException.ThrowIfNull(context);

        var branch = GameCommentBranch(context);
        var pool = AssistantVoiceLines.ForCondition(
            AssistantMessageKind.GameComment,
            branch);

        if (pool.Count == 0)
        {
            throw new InvalidOperationException(
                $"The voice line manifest has no game comment for branch {branch}.");
        }

        return pool[PositiveModulo(turn, pool.Count)];
    }

    public static AssistantLine SelectCompliment(AssistantContext context, int turn)
    {
        ArgumentNullException.ThrowIfNull(context);

        var pool = AssistantVoiceLines.All
            .Where(line => line.Kind == AssistantMessageKind.Compliment &&
                ComplimentApplies(line.Condition, context))
            .ToList();

        return pool[PositiveModulo(turn, pool.Count)];
    }

    /// <summary>
    /// The first matching game comment branch, checked in this order:
    /// incomplete or failed capture, unsupported automatic fire, capture with
    /// no trigger pulls, a like-for-like comparison (higher, lower or same),
    /// a single capture with an inferred rate, a capture with pulls but the
    /// rate hidden, a transformation run, sessions without a capture, no data.
    /// </summary>
    public static string GameCommentBranch(AssistantContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.FeedbackRunsAvailable && context.LatestFeedbackRun is { } run)
        {
            var automaticFire =
                run.Status == GameFeedbackRunStatus.AutomaticFireUnsupported ||
                (run.QualityFlags &
                    GameFeedbackQualityFlag.AutomaticFireUnsupported) != 0;
            var captureEnded = run.Status is
                GameFeedbackRunStatus.Completed or
                GameFeedbackRunStatus.AutomaticFireUnsupported;

            if (run.IsPartial || !captureEnded)
            {
                return BranchIncomplete;
            }

            if (automaticFire)
            {
                return BranchAutoFire;
            }

            if (run.TriggerPulls <= 0)
            {
                return BranchNoPulls;
            }

            if (run.CanShowInferredRate)
            {
                if (run.TriggerPulls >= MinimumComparableTriggerPulls &&
                    FindComparablePreviousRun(
                        run,
                        context.EarlierFeedbackRuns) is { } previous)
                {
                    return CompareRates(run, previous) switch
                    {
                        > 0 => BranchComparisonHigher,
                        < 0 => BranchComparisonLower,
                        _ => BranchComparisonSame
                    };
                }

                return BranchRate;
            }

            return BranchRateHidden;
        }

        if (context.TransformationRunsAvailable &&
            context.LatestTransformationRun is not null)
        {
            return BranchTransformation;
        }

        if (!context.FeedbackRunsAvailable ||
            !context.TransformationRunsAvailable)
        {
            throw new InvalidOperationException(
                "Stored runs could not be read, so no game comment is available.");
        }

        return context.SessionCount > 0 ? BranchSessions : BranchNoData;
    }

    /// <summary>
    /// The most recent earlier run that is like-for-like with the latest one:
    /// both can show an inferred rate, both have at least
    /// <see cref="MinimumComparableTriggerPulls"/> trigger pulls, and they
    /// share game id, calibration profile id and version, and audio source
    /// kind. Different games, profiles or sources are never compared.
    /// </summary>
    public static GameFeedbackRunSummary? FindComparablePreviousRun(
        GameFeedbackRunSummary latest,
        IEnumerable<GameFeedbackRunSummary>? earlierRuns)
    {
        ArgumentNullException.ThrowIfNull(latest);

        if (earlierRuns is null || !latest.CanShowInferredRate ||
            latest.TriggerPulls < MinimumComparableTriggerPulls)
        {
            return null;
        }

        return earlierRuns
            .Where(earlier => IsComparableWith(latest, earlier))
            .OrderByDescending(earlier => earlier.EndedAtUtc)
            .FirstOrDefault();
    }

    /// <summary>
    /// True only when a truthful game comment exists. Branches for sessions
    /// and no data need both stores readable, because they claim that no
    /// capture or run is stored. A known run in either readable store still
    /// permits its branch.
    /// </summary>
    public static bool HasGameComment(AssistantContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return (context.FeedbackRunsAvailable && context.TransformationRunsAvailable) ||
               (context.FeedbackRunsAvailable && context.LatestFeedbackRun is not null) ||
               (context.TransformationRunsAvailable &&
                context.LatestTransformationRun is not null);
    }

    public static string KindLabel(AssistantMessageKind kind) => kind switch
    {
        AssistantMessageKind.Tip => "Tip",
        AssistantMessageKind.GameComment => "Game comment",
        AssistantMessageKind.Compliment => "Compliment",
        _ => "Line"
    };

    private static bool IsComparableWith(
        GameFeedbackRunSummary latest,
        GameFeedbackRunSummary earlier)
    {
        return !string.Equals(earlier.Id, latest.Id, StringComparison.Ordinal) &&
               earlier.EndedAtUtc <= latest.EndedAtUtc &&
               earlier.CanShowInferredRate &&
               earlier.TriggerPulls >= MinimumComparableTriggerPulls &&
               earlier.AudioSourceKind == latest.AudioSourceKind &&
               earlier.ProfileVersion == latest.ProfileVersion &&
               string.Equals(earlier.ProfileId, latest.ProfileId, StringComparison.Ordinal) &&
               string.Equals(earlier.GameId, latest.GameId, StringComparison.OrdinalIgnoreCase);
    }

    private static int CompareRates(
        GameFeedbackRunSummary latest,
        GameFeedbackRunSummary previous)
    {
        // Exact cross-multiplication of TriggerPullsWithHit / TriggerPulls.
        var left = (decimal)latest.TriggerPullsWithHit * previous.TriggerPulls;
        var right = (decimal)previous.TriggerPullsWithHit * latest.TriggerPulls;

        return left.CompareTo(right);
    }

    private static bool TipApplies(string condition, AssistantContext context)
    {
        return condition switch
        {
            "always" => true,
            "sessions" => context.SessionCount > 0,
            "observations" => context.ObservationCount > 0,
            "recommendation" => context.PendingApprovalCount > 0,
            "profile" => HasProfile(context),
            "capture" => context.LatestFeedbackRun is not null,
            "transformation" => context.LatestTransformationRun is not null,
            "first-step" => context.SessionCount == 0 && context.ObservationCount == 0,
            _ => throw new InvalidOperationException(
                $"Unknown tip condition '{condition}'.")
        };
    }

    private static bool ComplimentApplies(string condition, AssistantContext context)
    {
        var hasSessions = context.SessionCount > 0;
        var hasObservations = context.ObservationCount > 0;

        return condition switch
        {
            "sessions" => hasSessions && hasObservations,
            "games" => context.GameCount > 0,
            "profile" => HasProfile(context),
            "first-step" => !(hasSessions && hasObservations) &&
                            context.GameCount <= 0 &&
                            !HasProfile(context),
            _ => throw new InvalidOperationException(
                $"Unknown compliment condition '{condition}'.")
        };
    }

    private static bool HasProfile(AssistantContext context) =>
        !string.IsNullOrWhiteSpace(context.ActiveProfileGameId);

    private static int PositiveModulo(int value, int count) =>
        count <= 0 ? 0 : ((value % count) + count) % count;
}
