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
/// any detected hitmarker figure is labelled as inferred from audio.
/// </summary>
public static class AssistantMessages
{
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
            "branch:" + branch);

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
    /// The first matching game comment branch: capture with inferred rate (A),
    /// capture with pulls but rate hidden (B), capture with no pulls (C),
    /// transformation run (D), sessions without capture (E), no data (F).
    /// </summary>
    public static string GameCommentBranch(AssistantContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.FeedbackRunsAvailable && context.LatestFeedbackRun is { } run)
        {
            if (run.TriggerPulls > 0)
            {
                return run.CanShowInferredRate ? "A" : "B";
            }

            return "C";
        }

        if (context.TransformationRunsAvailable &&
            context.LatestTransformationRun is not null)
        {
            return "D";
        }

        if (!context.FeedbackRunsAvailable || !context.TransformationRunsAvailable)
        {
            throw new InvalidOperationException(
                "Stored runs could not be read, so no game comment is available.");
        }

        return context.SessionCount > 0 ? "E" : "F";
    }

    /// <summary>
    /// True only when a truthful game comment exists. Branches E and F need
    /// both stores readable, because they claim that no capture or run is
    /// stored. A known run in either readable store still permits its branch.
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
