using System.Globalization;
using UAM.Data;

namespace UAM.Application;

/// <summary>Which v0.4 plan a session belongs to.</summary>
public enum StudyPlanKind
{
    InstrumentCheck,
    Calibration,
    Experimental
}

/// <summary>
/// The outcome of choosing an attempt id for a study session. A refused plan
/// carries the message shown to the operator and never reaches the Lab.
/// </summary>
public sealed record StudySessionAttemptDecision
{
    public required bool IsAllowed { get; init; }

    /// <summary>
    /// The distinct id the attempt will use. For a refusal this is the base id
    /// that is already in use, so the message can name it.
    /// </summary>
    public required string SessionId { get; init; }

    /// <summary>1 for a first attempt; 2 and above for a redo.</summary>
    public int AttemptNumber { get; init; }

    public string? RefusalMessage { get; init; }

    public bool IsRedo => AttemptNumber > 1;

    public static StudySessionAttemptDecision Allow(
        string sessionId,
        int attemptNumber)
    {
        return new StudySessionAttemptDecision
        {
            IsAllowed = true,
            SessionId = sessionId,
            AttemptNumber = attemptNumber
        };
    }

    public static StudySessionAttemptDecision Refuse(
        string sessionId,
        string message)
    {
        return new StudySessionAttemptDecision
        {
            IsAllowed = false,
            SessionId = sessionId,
            RefusalMessage = message
        };
    }
}

public interface IStudySessionAttemptService
{
    /// <summary>
    /// Picks the session id for a start, refusing when the database already
    /// holds non-excluded data for the participant, plan and session number.
    /// </summary>
    Task<StudySessionAttemptDecision> PlanAsync(
        string participantId,
        StudyPlanKind kind,
        int sessionNumber,
        bool isPilot,
        long seed,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// One rule for study attempt identity:
///
/// * calibration and experimental sessions are refused when the database has
///   any non-excluded row for the same participant, plan and session number;
/// * a redo is allowed only when every row of the earlier attempt is tagged for
///   exclusion, and it gets an "-attempt-N" id so attempts never share one;
/// * instrument checks are rehearsals: they are always allowed and always take
///   the next attempt id, so they never block a calibration or study session;
/// * pilot sessions are never imported by <see cref="ImportService"/>, so they
///   do not read or change the attempt counter and carry a pilot-specific id.
/// </summary>
public sealed class StudySessionAttemptService : IStudySessionAttemptService
{
    private readonly TrainingStoreFactory _storeFactory;

    public StudySessionAttemptService(TrainingStoreFactory storeFactory)
    {
        _storeFactory = storeFactory
            ?? throw new ArgumentNullException(nameof(storeFactory));
    }

    public async Task<StudySessionAttemptDecision> PlanAsync(
        string participantId,
        StudyPlanKind kind,
        int sessionNumber,
        bool isPilot,
        long seed,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(participantId);

        var baseId = StudySessionIds.BaseSessionId(
            participantId,
            kind,
            sessionNumber);

        if (isPilot)
        {
            // ImportService refuses every pilot document before the store is
            // opened. A pilot therefore needs no database check; the id is
            // distinct so repeated rehearsals cannot collide with each other
            // or with the study attempt that follows.
            return StudySessionAttemptDecision.Allow(
                $"{baseId}-pilot-{seed:x}",
                attemptNumber: 1);
        }

        await using var store = await _storeFactory.CreateAsync(cancellationToken);

        var attempts = (await store.GetSessionAttemptsAsync(
                participantId,
                cancellationToken))
            .Select(summary => new
            {
                Summary = summary,
                Attempt = StudySessionIds.MatchAttempt(
                    summary.SessionId,
                    baseId,
                    kind)
            })
            .Where(x => x.Attempt is not null)
            .Select(x => (x.Summary, Attempt: x.Attempt!.Value))
            .ToList();

        var nextAttempt = attempts.Count == 0
            ? 1
            : attempts.Max(x => x.Attempt) + 1;

        if (kind != StudyPlanKind.InstrumentCheck)
        {
            var completed = attempts.FirstOrDefault(
                x => x.Summary.NonExcludedObservationCount > 0);

            if (completed.Summary is not null)
            {
                var label = StudySessionIds.Describe(kind, sessionNumber);

                return StudySessionAttemptDecision.Refuse(
                    baseId,
                    $"Participant '{participantId}' already has non-excluded " +
                    $"data for {label} (session '{completed.Summary.SessionId}'). " +
                    "Another attempt is refused so two attempts cannot share " +
                    "one SessionId. An attempt is excludable only when every " +
                    "stored row carries an exclusion reason. To redo it, " +
                    "exclude every row of that attempt with the audited command:\n" +
                    $"  UAM.Cli exclude-session {completed.Summary.SessionId} " +
                    "--reason <reason>\n" +
                    "The command writes the exclusion tag to every row and " +
                    "records who excluded it and why.");
            }
        }

        var sessionId = nextAttempt == 1
            ? baseId
            : $"{baseId}-attempt-{nextAttempt}";

        return StudySessionAttemptDecision.Allow(sessionId, nextAttempt);
    }
}

/// <summary>Session-id format shared by the start rule and its consumers.</summary>
public static class StudySessionIds
{
    public static string BaseSessionId(
        string participantId,
        StudyPlanKind kind,
        int sessionNumber)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(participantId);

        return kind switch
        {
            StudyPlanKind.InstrumentCheck =>
                $"{participantId}-instrument-check",
            StudyPlanKind.Calibration =>
                $"{participantId}-calibration-{sessionNumber}",
            StudyPlanKind.Experimental =>
                $"{participantId}-experimental-{sessionNumber}",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    /// <summary>
    /// Returns the attempt number for an existing id, or null when the id
    /// belongs to a different plan/session. Formatting is not normalised: the
    /// participant prefix and plan marker must match exactly.
    /// </summary>
    public static int? MatchAttempt(
        string sessionId,
        string baseSessionId,
        StudyPlanKind kind)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(baseSessionId);

        if (string.Equals(sessionId, baseSessionId, StringComparison.Ordinal))
        {
            return 1;
        }

        var attemptPrefix = baseSessionId + "-attempt-";

        if (sessionId.StartsWith(attemptPrefix, StringComparison.Ordinal) &&
            int.TryParse(
                sessionId.AsSpan(attemptPrefix.Length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var attempt) &&
            attempt >= 1)
        {
            return attempt;
        }

        // Pre-rule experimental ids ended with the seed. They are the first
        // attempt of that session number; a redo still gets a new suffix.
        if (kind == StudyPlanKind.Experimental &&
            sessionId.StartsWith(baseSessionId + "-", StringComparison.Ordinal))
        {
            return 1;
        }

        return null;
    }

    public static string Describe(StudyPlanKind kind, int sessionNumber)
    {
        return kind switch
        {
            StudyPlanKind.InstrumentCheck => "the instrument check",
            StudyPlanKind.Calibration => $"calibration session {sessionNumber}",
            StudyPlanKind.Experimental =>
                $"experimental session {sessionNumber}",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    /// <summary>
    /// The format used when no attempt service is wired (design-time and unit
    /// tests). Production always goes through the store-backed rule.
    /// </summary>
    public static string FallbackSessionId(
        string participantId,
        StudyPlanKind kind,
        int sessionNumber,
        bool isPilot,
        long seed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(participantId);

        var baseId = BaseSessionId(participantId, kind, sessionNumber);

        return kind switch
        {
            StudyPlanKind.InstrumentCheck =>
                $"{baseId}-{seed:x}",
            StudyPlanKind.Calibration => baseId,
            _ when isPilot => $"{baseId}-{seed:x}",
            _ => $"{baseId}-{seed:x}"
        };
    }
}
