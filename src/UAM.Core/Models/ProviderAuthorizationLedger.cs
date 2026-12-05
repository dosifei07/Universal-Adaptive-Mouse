using System.Collections.ObjectModel;

namespace UAM.Core.Models;

/// <summary>
/// An in-memory, append-only ledger of authorization decisions. Design step 4
/// only: decisions live for the lifetime of the process, are never edited and
/// are never written to disk.
///
/// This ledger is opt-in and is not the default authorization source. No
/// application path constructs it; import, provider health, the Integrations
/// page and the desktop composition still read
/// <c>CodeDefinedProviderAuthorizationStore</c>. A caller that wants to
/// evaluate decisions must pass an instance explicitly.
///
/// The writer is the only mutator. One append at a time is allowed per ledger
/// instance: under a single monitor it reads the tail, derives the sequence,
/// the previous hash and the current <see cref="ProviderAuthorizationDecision.FromState"/>,
/// validates the candidate with <see
/// cref="ProviderAuthorizationDecisionRules.ValidateAppend"/> and only then
/// publishes it. A rejected candidate leaves the ledger unchanged.
/// </summary>
public sealed class InMemoryProviderAuthorizationLedger
{
    /// <summary>
    /// How far a new decision's decision time may fall behind the latest
    /// recorded decision time before the write is refused. A clock that moves
    /// backwards by more than this is an anomaly, not a late decision; the
    /// ledger fails closed instead of appending an out-of-order fact.
    /// </summary>
    public static TimeSpan ClockSkewTolerance => TimeSpan.FromMinutes(5);

    /// <summary>Audit identity recorded for decisions appended by this ledger.</summary>
    public const string DefaultActorId = "in-memory-ledger";

    private readonly object _gate = new();
    private readonly List<ProviderAuthorizationDecision> _decisions;
    private ProviderAuthorizationEvaluator? _snapshot;
    private DateTime? _lastDecidedAtUtc;

    public InMemoryProviderAuthorizationLedger()
        : this([])
    {
    }

    /// <summary>
    /// Creates a ledger from an existing decision history. Every decision is
    /// re-validated in order, and the resulting chain must pass the same
    /// integrity check the evaluator applies to a loaded ledger (unique ids,
    /// increasing sequences, intact hash chain, supported policy major).
    /// </summary>
    public InMemoryProviderAuthorizationLedger(
        IEnumerable<ProviderAuthorizationDecision> seed)
    {
        ArgumentNullException.ThrowIfNull(seed);

        var ordered = seed.ToList();
        ValidateSeed(ordered);

        _decisions = ordered;
        _lastDecidedAtUtc = ordered.Count == 0
            ? null
            : ordered.Max(x => x.DecidedAtUtc);
        _snapshot = new ProviderAuthorizationEvaluator(ordered);
    }

    /// <summary>Number of decisions currently in the ledger.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _decisions.Count;
            }
        }
    }

    /// <summary>
    /// An immutable read snapshot. The evaluator copies the decisions it is
    /// given, so a snapshot taken now never reflects a later append.
    /// </summary>
    public ProviderAuthorizationEvaluator Snapshot()
    {
        lock (_gate)
        {
            return _snapshot ??= new ProviderAuthorizationEvaluator(_decisions);
        }
    }

    /// <summary>
    /// A read-only copy of the decisions, in sequence order.
    /// </summary>
    public IReadOnlyList<ProviderAuthorizationDecision> Decisions()
    {
        lock (_gate)
        {
            return new ReadOnlyCollection<ProviderAuthorizationDecision>(
                _decisions.ToList());
        }
    }

    /// <summary>
    /// Appends one decision. A null <paramref name="scope"/> records a
    /// provider-level override (request, denial, revocation or expiry); a
    /// provider-level grant is rejected by the decision factory because a
    /// grant is always scope specific. The sequence, previous hash and
    /// <see cref="ProviderAuthorizationDecision.FromState"/> are derived here,
    /// never supplied by the caller, so a writer cannot claim a state the
    /// ledger does not project.
    /// </summary>
    /// <exception cref="InvalidProviderAuthorizationTransitionException">
    /// The transition is not allowed, the claimed start state or sequence is
    /// no longer valid, evidence is missing for a grant, or the clock moved
    /// backwards beyond <see cref="ClockSkewTolerance"/>.
    /// </exception>
    public ProviderAuthorizationDecision Append(
        string providerId,
        ProviderPermissionScope? scope,
        ProviderAuthorizationState target,
        DateTime decidedAtUtc,
        string reason,
        EvidenceReference? evidence = null,
        DateTime? effectiveAtUtc = null,
        DateTime? expiresAtUtc = null,
        DateTime? reviewDueAtUtc = null,
        AuthorizationActor? actor = null,
        string? decisionId = null)
    {
        lock (_gate)
        {
            var decided = ProviderAuthorizationTime.Normalize(
                decidedAtUtc,
                nameof(decidedAtUtc));
            var effective = effectiveAtUtc is { } supplied
                ? ProviderAuthorizationTime.Normalize(
                    supplied,
                    nameof(effectiveAtUtc))
                : decided;

            if (_lastDecidedAtUtc is { } latest &&
                decided < latest - ClockSkewTolerance)
            {
                throw new InvalidProviderAuthorizationTransitionException(
                    $"The decision time {decided:O} is more than " +
                    $"{ClockSkewTolerance.TotalMinutes:0} minutes behind the " +
                    $"ledger's latest decision time {latest:O}. A clock that " +
                    "moved backwards is an anomaly; the ledger refuses the " +
                    "write and changes nothing.");
            }

            var sequence = _decisions.Count == 0
                ? 1
                : _decisions[^1].Sequence + 1;

            // The one definition of "the state just before this decision".
            // It is read inside the same monitor as the append, so no other
            // writer can change it between the check and the publish.
            var fromState = scope is { } scoped
                ? ProviderAuthorizationFold.ScopeStateAt(
                    _decisions,
                    providerId,
                    scoped,
                    effective,
                    decided,
                    sequence)
                : ProviderAuthorizationFold.ProviderState(
                    _decisions,
                    providerId,
                    effective,
                    sequence);

            var decision = ProviderAuthorizationDecision.Create(
                decisionId ?? Guid.NewGuid().ToString("D"),
                sequence,
                providerId,
                scope,
                fromState,
                target,
                ProviderAuthorizationBaseline.PolicyVersion,
                decided,
                effective,
                actor ?? AuthorizationActor.LocalOperator(DefaultActorId),
                reason,
                evidence,
                expiresAtUtc,
                reviewDueAtUtc,
                previousHash: _decisions.Count == 0
                    ? null
                    : _decisions[^1].RecordHash);

            ProviderAuthorizationDecisionRules.ValidateAppend(
                _decisions,
                decision);

            _decisions.Add(decision);

            if (_lastDecidedAtUtc is not { } current || decided > current)
            {
                _lastDecidedAtUtc = decided;
            }

            _snapshot = null;
            return decision;
        }
    }

    private static void ValidateSeed(
        List<ProviderAuthorizationDecision> ordered)
    {
        var prefix = new List<ProviderAuthorizationDecision>(ordered.Count);

        foreach (var decision in ordered)
        {
            ProviderAuthorizationDecisionRules.ValidateAppend(
                prefix,
                decision);
            prefix.Add(decision);
        }

        if (new ProviderAuthorizationEvaluator(ordered).HasIntegrityProblem)
        {
            throw new InvalidProviderAuthorizationTransitionException(
                "The seed ledger failed its integrity check: a duplicate " +
                "decision id, a non-increasing sequence, a broken hash chain " +
                "or a policy major this build does not support.");
        }
    }
}
