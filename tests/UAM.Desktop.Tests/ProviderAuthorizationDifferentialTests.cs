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

        // 18 reachable nodes per scope at depth 4 (1 + 2 + 3 + 5 + 7),
        // 11 expanded nodes per scope x 6 targets = 330 attempts, minus the
        // 85 allowed edges, leaves 245 rejections. Pin both totals so the
        // coverage is auditable and a changed state table is noticed.
        Assert.Equal(90, accepted);
        Assert.Equal(245, rejected);
        Assert.Equal(
            Enum.GetValues<ProviderAuthorizationState>().Length,
            reachedStates.Count);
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
