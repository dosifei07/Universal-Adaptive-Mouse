using UAM.Core.Models;

namespace UAM.Desktop.Tests;

/// <summary>
/// Design step 4 differential contract. For every scope, the test walks every
/// reachable transition sequence up to four decisions, trying every target
/// state at every node (allowed and disallowed). The legacy
/// <see cref="ProviderAuthorizationPolicy"/> record and the
/// <see cref="ProviderAuthorizationEvaluator"/> decision projection must
/// accept and reject exactly the same transitions and must agree on
/// <c>IsAuthorized</c> and the effective scope/provider states at the decision
/// instant and past the grant's expiry.
///
/// ImportService is deliberately not switched to the evaluator; this test only
/// proves the two models agree before persistence lands.
/// </summary>
public sealed class ProviderAuthorizationDifferentialTests
{
    private static readonly DateTime Origin =
        new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    private const string ProviderId = "differential-provider";

    private const string Reason = "Differential transition case.";

    /// <summary>Four decisions is deeper than every allowed cycle repeats.</summary>
    private const int MaxDepth = 4;

    [Fact]
    public void EveryScopeAndTransitionSequence_LegacyAndEvaluatorAgree()
    {
        var accepted = 0;
        var rejected = 0;
        var reachedStates = new HashSet<ProviderAuthorizationState>();

        foreach (var scope in Enum.GetValues<ProviderPermissionScope>())
        {
            Walk(
                EmptyRecord(),
                [],
                scope,
                Origin,
                depth: 0,
                ref accepted,
                ref rejected,
                reachedStates);
        }

        // 18 reachable nodes per scope at depth 4 (1 + 2 + 3 + 5 + 7), of
        // which 11 are expanded (1 + 2 + 3 + 5). 5 scopes x 11 nodes x 6
        // targets = 330 attempted edges: 85 accepted scope transitions and
        // 245 refused edges. 90 nodes are compared = 5 roots + 85 accepted
        // transitions. Pin both totals so the coverage is auditable and a
        // changed state table is noticed.
        Assert.Equal(90, accepted);
        Assert.Equal(245, rejected);
        Assert.Equal(
            Enum.GetValues<ProviderAuthorizationState>().Length,
            reachedStates.Count);
    }

    /// <summary>
    /// Provider-level overrides have no transition API in the legacy policy:
    /// its record holds a summary state, not provider-level history. These
    /// cases therefore compare the projected state of an equivalent legacy
    /// record against provider-level decisions at and after the override's
    /// effective time. Only the combinations the legacy model can represent
    /// are compared; see the documentation for the rest.
    /// </summary>
    [Fact]
    public void ProviderLevelOverrides_LegacyAndEvaluatorAgree()
    {
        // A provider-level request on an empty history is neutral.
        var request = new List<ProviderAuthorizationDecision>();
        AppendProviderLevel(
            request,
            ProviderAuthorizationState.PermissionRequested,
            Origin);

        // The legacy record expresses a provider-level state without scope
        // records; its summary is derived from the scope map otherwise.
        AssertProjectionParity(
            ProviderRecord(
                ProviderAuthorizationState.PermissionRequested,
                []),
            request,
            Origin);

        // A denial after that request is terminal.
        var denial = new List<ProviderAuthorizationDecision>(request);
        AppendProviderLevel(
            denial,
            ProviderAuthorizationState.PermissionDenied,
            Origin.AddMinutes(1));

        AssertProjectionParity(
            ProviderRecord(
                ProviderAuthorizationState.PermissionDenied,
                []),
            denial,
            Origin.AddMinutes(1));

        // A provider-level revocation or expiry keeps the historical grant
        // visible for its scope while denying authorization.
        var historicalGrant = ProviderScopeAuthorization.Create(
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            "differential-terms",
            decidedAtUtc: Origin.AddMinutes(1),
            expiresAtUtc: Origin.AddHours(5));

        foreach (var terminal in new[]
                 {
                     ProviderAuthorizationState.PermissionRevoked,
                     ProviderAuthorizationState.PermissionExpired
                 })
        {
            var ledger = GrantedScopeLedger();
            var at = Origin.AddHours(2);
            AppendProviderLevel(ledger, terminal, at);

            AssertProjectionParity(
                ProviderRecord(terminal, [historicalGrant]),
                ledger,
                at);
        }

        // A grant carrying expired evidence is the evaluator's equivalent of
        // a legacy grant whose own expiry has passed.
        var expiredEvidence = new List<ProviderAuthorizationDecision>();
        AppendScope(
            expiredEvidence,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRequested,
            Origin.AddHours(-3));
        AppendScope(
            expiredEvidence,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            Origin.AddHours(-2),
            EvidenceReference.Create(
                ProviderEvidenceKind.WrittenPermission,
                "expired-letter",
                verification: ProviderEvidenceVerification.Expired));

        var expiredGrant = ProviderScopeAuthorization.Create(
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            "expired-letter",
            decidedAtUtc: Origin.AddHours(-2),
            expiresAtUtc: Origin.AddHours(-1));

        AssertProjectionParity(
            ProviderRecord(
                ProviderAuthorizationState.PermissionGranted,
                [expiredGrant]),
            expiredEvidence,
            Origin);
    }

    private static void AssertProjectionParity(
        ProviderAuthorization legacy,
        IReadOnlyList<ProviderAuthorizationDecision> decisions,
        DateTime asOf)
    {
        var lookup = new ProviderAuthorizationEvaluator(decisions)
            .Lookup(ProviderId, asOf);

        Assert.True(lookup.IsFound, lookup.Reason);

        var projection = lookup.Projection!;
        Assert.Equal(legacy.EffectiveState(asOf), projection.SummaryState);

        foreach (var scope in Enum.GetValues<ProviderPermissionScope>())
        {
            Assert.Equal(
                legacy.ScopeState(scope, asOf),
                projection.ScopeState(scope));
            Assert.Equal(
                legacy.IsAuthorized(scope, asOf),
                projection.IsAuthorized(scope));
        }

        // Compare again a day later so a historical grant's derived expiry is
        // still exercised alongside a terminal provider override.
        var later = asOf.AddDays(1);
        var laterProjection = new ProviderAuthorizationEvaluator(decisions)
            .Lookup(ProviderId, later)
            .Projection!;

        Assert.Equal(
            legacy.EffectiveState(later),
            laterProjection.SummaryState);

        foreach (var scope in Enum.GetValues<ProviderPermissionScope>())
        {
            Assert.Equal(
                legacy.ScopeState(scope, later),
                laterProjection.ScopeState(scope));
            Assert.Equal(
                legacy.IsAuthorized(scope, later),
                laterProjection.IsAuthorized(scope));
        }
    }

    private static void AppendProviderLevel(
        List<ProviderAuthorizationDecision> ledger,
        ProviderAuthorizationState target,
        DateTime at)
    {
        var sequence = (ledger.Count == 0 ? 0 : ledger[^1].Sequence) + 1;
        var fromState = ProviderAuthorizationFold.ProviderState(
            ledger,
            ProviderId,
            at);
        var decision = ProviderAuthorizationDecision.Create(
            Guid.NewGuid().ToString("D"),
            sequence,
            ProviderId,
            scope: null,
            fromState,
            target,
            ProviderAuthorizationBaseline.PolicyVersion,
            at,
            at,
            AuthorizationActor.LocalOperator("differential-test"),
            Reason,
            previousHash: ledger.Count == 0
                ? null
                : ledger[^1].RecordHash);

        ProviderAuthorizationDecisionRules.ValidateAppend(ledger, decision);
        ledger.Add(decision);
    }

    private static List<ProviderAuthorizationDecision> GrantedScopeLedger()
    {
        var ledger = new List<ProviderAuthorizationDecision>();

        AppendScope(
            ledger,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRequested,
            Origin);
        AppendScope(
            ledger,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            Origin.AddMinutes(1),
            EvidenceReference.FromLegacyText("differential-terms"),
            expiresAtUtc: Origin.AddHours(5));

        return ledger;
    }

    private static void AppendScope(
        List<ProviderAuthorizationDecision> ledger,
        ProviderPermissionScope scope,
        ProviderAuthorizationState target,
        DateTime at,
        EvidenceReference? evidence = null,
        DateTime? expiresAtUtc = null)
    {
        var sequence = (ledger.Count == 0 ? 0 : ledger[^1].Sequence) + 1;
        var fromState = ProviderAuthorizationFold.ScopeStateAt(
            ledger,
            ProviderId,
            scope,
            at,
            at,
            sequence);
        var decision = ProviderAuthorizationDecision.Create(
            Guid.NewGuid().ToString("D"),
            sequence,
            ProviderId,
            scope,
            fromState,
            target,
            ProviderAuthorizationBaseline.PolicyVersion,
            at,
            at,
            AuthorizationActor.LocalOperator("differential-test"),
            Reason,
            evidence,
            expiresAtUtc,
            previousHash: ledger.Count == 0
                ? null
                : ledger[^1].RecordHash);

        ProviderAuthorizationDecisionRules.ValidateAppend(ledger, decision);
        ledger.Add(decision);
    }

    private static ProviderAuthorization ProviderRecord(
        ProviderAuthorizationState state,
        IEnumerable<ProviderScopeAuthorization> scopes)
    {
        return ProviderAuthorization.Create(ProviderId, state, scopes);
    }

    private static void Walk(
        ProviderAuthorization legacy,
        List<ProviderAuthorizationDecision> ledger,
        ProviderPermissionScope scope,
        DateTime at,
        int depth,
        ref int accepted,
        ref int rejected,
        HashSet<ProviderAuthorizationState> reachedStates)
    {
        AssertParity(legacy, ledger, scope, at);
        accepted++;
        reachedStates.Add(legacy.ScopeState(scope, at));

        if (depth == MaxDepth)
        {
            return;
        }

        var nextAt = at.AddHours(1);

        foreach (var target in Enum.GetValues<ProviderAuthorizationState>())
        {
            var evidenceLocator =
                target == ProviderAuthorizationState.PermissionGranted
                    ? "differential-terms"
                    : null;
            var evidence = evidenceLocator is null
                ? null
                : EvidenceReference.FromLegacyText(evidenceLocator);
            var expiresAtUtc =
                target == ProviderAuthorizationState.PermissionGranted
                    ? nextAt.AddMinutes(90)
                    : (DateTime?)null;

            var legacyAccepted = TryLegacy(
                legacy,
                scope,
                target,
                nextAt,
                evidenceLocator,
                expiresAtUtc,
                out var nextLegacy);
            var evaluatorAccepted = TryLedger(
                ledger,
                scope,
                target,
                nextAt,
                evidence,
                expiresAtUtc,
                out var nextLedger);

            Assert.True(
                legacyAccepted == evaluatorAccepted,
                $"{scope}: legacy {(legacyAccepted ? "accepted" : "rejected ")} " +
                $"but the evaluator " +
                $"{(evaluatorAccepted ? "accepted" : "rejected")} " +
                $"{legacy.ScopeState(scope, at)} -> {target}.");

            if (!legacyAccepted)
            {
                rejected++;
                continue;
            }

            Walk(
                nextLegacy,
                nextLedger,
                scope,
                nextAt,
                depth + 1,
                ref accepted,
                ref rejected,
                reachedStates);
        }
    }

    private static void AssertParity(
        ProviderAuthorization legacy,
        List<ProviderAuthorizationDecision> ledger,
        ProviderPermissionScope scope,
        DateTime asOf)
    {
        var lookup = new ProviderAuthorizationEvaluator(ledger)
            .Lookup(ProviderId, asOf);

        if (ledger.Count == 0)
        {
            // An empty ledger is explicit "not established", never a denial.
            Assert.Equal(
                ProviderAuthorizationLookupStatus.NotEstablished,
                lookup.Status);
            Assert.Null(lookup.Projection);
        }
        else
        {
            Assert.True(lookup.IsFound, lookup.Reason);

            var projection = lookup.Projection!;
            Assert.Equal(legacy.EffectiveState(asOf), projection.SummaryState);

            foreach (var each in Enum.GetValues<ProviderPermissionScope>())
            {
                Assert.Equal(
                    legacy.ScopeState(each, asOf),
                    projection.ScopeState(each));
            }

            Assert.Equal(
                legacy.IsAuthorized(scope, asOf),
                projection.IsAuthorized(scope));
        }

        Assert.False(lookup.IsUnavailable);

        // Compare again a day later so a grant's derived expiry is exercised
        // even when no explicit Expired decision is recorded.
        var later = asOf.AddDays(1);
        var laterLookup = new ProviderAuthorizationEvaluator(ledger)
            .Lookup(ProviderId, later);
        var laterState = laterLookup.Projection?.SummaryState ??
            ProviderAuthorizationState.NotEstablished;

        Assert.Equal(legacy.EffectiveState(later), laterState);

        foreach (var each in Enum.GetValues<ProviderPermissionScope>())
        {
            Assert.Equal(
                legacy.ScopeState(each, later),
                laterLookup.Projection?.ScopeState(each) ??
                    ProviderAuthorizationState.NotEstablished);
        }
    }

    private static bool TryLegacy(
        ProviderAuthorization legacy,
        ProviderPermissionScope scope,
        ProviderAuthorizationState target,
        DateTime at,
        string? evidenceLocator,
        DateTime? expiresAtUtc,
        out ProviderAuthorization next)
    {
        try
        {
            next = ProviderAuthorizationPolicy.Transition(
                legacy,
                scope,
                target,
                at,
                Reason,
                evidenceLocator,
                expiresAtUtc: expiresAtUtc);
            return true;
        }
        catch (InvalidProviderAuthorizationTransitionException)
        {
            next = legacy;
            return false;
        }
    }

    private static bool TryLedger(
        List<ProviderAuthorizationDecision> ledger,
        ProviderPermissionScope scope,
        ProviderAuthorizationState target,
        DateTime at,
        EvidenceReference? evidence,
        DateTime? expiresAtUtc,
        out List<ProviderAuthorizationDecision> next)
    {
        var copy = new List<ProviderAuthorizationDecision>(ledger);

        try
        {
            var fromState = ProviderAuthorizationFold.ScopeState(
                copy,
                ProviderId,
                scope,
                at);

            var decision = ProviderAuthorizationDecision.Create(
                Guid.NewGuid().ToString("D"),
                (copy.Count == 0 ? 0 : copy[^1].Sequence) + 1,
                ProviderId,
                scope,
                fromState,
                target,
                ProviderAuthorizationBaseline.PolicyVersion,
                at,
                at,
                AuthorizationActor.LocalOperator("differential-test"),
                Reason,
                evidence,
                expiresAtUtc,
                previousHash: copy.Count == 0
                    ? null
                    : copy[^1].RecordHash);

            ProviderAuthorizationDecisionRules.ValidateAppend(copy, decision);
            copy.Add(decision);
            next = copy;
            return true;
        }
        catch (InvalidProviderAuthorizationTransitionException)
        {
            next = ledger;
            return false;
        }
    }

    private static ProviderAuthorization EmptyRecord()
    {
        return ProviderAuthorization.Create(
            ProviderId,
            ProviderAuthorizationState.NotEstablished,
            Enum.GetValues<ProviderPermissionScope>()
                .Select(ProviderScopeAuthorization.NotEstablished));
    }
}
