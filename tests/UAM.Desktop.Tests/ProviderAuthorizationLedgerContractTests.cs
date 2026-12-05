using System.Reflection;
using UAM.Application;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Desktop.Tests;

/// <summary>
/// Design step 4 contract: an in-memory, append-only authorization ledger that
/// is opt-in and never the default authorization source. These tests pin the
/// writer invariants (sequence, previous hash, derived FromState), immutable
/// snapshots, single-writer concurrency, the clock-skew guard, the
/// older-build deny guard and the "not default" boundary.
/// </summary>
public sealed class ProviderAuthorizationLedgerContractTests
{
    private static readonly DateTime Now =
        new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    private const string Provider = "ledger-contract-provider";

    [Fact]
    public void EmptyLedger_FailsClosedForEveryProviderAndScope()
    {
        var evaluator = new InMemoryProviderAuthorizationLedger().Snapshot();

        foreach (var scope in Enum.GetValues<ProviderPermissionScope>())
        {
            Assert.False(evaluator.IsAuthorized(Provider, scope, Now));
            Assert.False(evaluator.IsAuthorized(
                ProviderRegistry.CanonicalJson,
                scope,
                Now));
            Assert.Equal(
                ProviderAuthorizationState.NotEstablished,
                evaluator.EffectiveState(Provider, Now));
        }
    }

    [Fact]
    public void Append_DerivesSequencePreviousHashAndFromState()
    {
        var ledger = new InMemoryProviderAuthorizationLedger();

        var request = ledger.Append(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRequested,
            Now,
            "Record the request.");

        var grant = ledger.Append(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            Now.AddMinutes(1),
            "Record the grant.",
            EvidenceReference.FromLegacyText("ledger-contract-terms"));

        Assert.Equal(1, request.Sequence);
        Assert.Null(request.PreviousHash);
        Assert.Equal(ProviderAuthorizationState.NotEstablished, request.FromState);

        Assert.Equal(2, grant.Sequence);
        Assert.Equal(request.RecordHash, grant.PreviousHash);
        Assert.Equal(ProviderAuthorizationState.PermissionRequested, grant.FromState);
        Assert.Equal(2, ledger.Count);

        var evaluator = ledger.Snapshot();
        Assert.False(evaluator.HasIntegrityProblem);
        Assert.True(evaluator.IsAuthorized(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now.AddMinutes(1)));
    }

    [Fact]
    public void Append_RejectsGrantWithoutEvidenceAndChangesNothing()
    {
        var ledger = new InMemoryProviderAuthorizationLedger();

        ledger.Append(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRequested,
            Now,
            "Record the request.");

        Assert.Throws<InvalidProviderAuthorizationTransitionException>(
            () => ledger.Append(
                Provider,
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionGranted,
                Now.AddMinutes(1),
                "Grant without evidence."));

        Assert.Equal(1, ledger.Count);
        Assert.False(ledger.Snapshot().IsAuthorized(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now.AddMinutes(1)));
    }

    [Fact]
    public void Snapshot_IsImmutableAfterLaterAppends()
    {
        var ledger = new InMemoryProviderAuthorizationLedger();

        ledger.Append(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRequested,
            Now,
            "Record the request.");

        var before = ledger.Snapshot();

        ledger.Append(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            Now.AddMinutes(1),
            "Record the grant.",
            EvidenceReference.FromLegacyText("ledger-contract-terms"));

        var after = ledger.Snapshot();

        Assert.False(before.IsAuthorized(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now.AddMinutes(1)));
        Assert.Equal(
            ProviderAuthorizationState.PermissionRequested,
            before.EffectiveState(Provider, Now.AddMinutes(1)));
        Assert.True(after.IsAuthorized(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now.AddMinutes(1)));
    }

    [Fact]
    public void Append_RejectsClockMovingBackwardsBeyondTolerance()
    {
        var ledger = new InMemoryProviderAuthorizationLedger();

        ledger.Append(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRequested,
            Now,
            "Record the request.");

        // Inside the five-minute tolerance a late decision is accepted.
        ledger.Append(
            Provider,
            ProviderPermissionScope.ResearchCollection,
            ProviderAuthorizationState.PermissionRequested,
            Now - InMemoryProviderAuthorizationLedger.ClockSkewTolerance,
            "A decision within the allowed skew.");

        Assert.Equal(2, ledger.Count);

        var exception =
            Assert.Throws<InvalidProviderAuthorizationTransitionException>(
                () => ledger.Append(
                    Provider,
                    ProviderPermissionScope.LocalResearchStorage,
                    ProviderAuthorizationState.PermissionRequested,
                    Now -
                        InMemoryProviderAuthorizationLedger.ClockSkewTolerance -
                        TimeSpan.FromSeconds(1),
                    "A clock that moved backwards."));

        Assert.Contains("clock", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("changes nothing", exception.Message);
        Assert.Equal(2, ledger.Count);
    }

    [Fact]
    public void ConcurrentAppends_ProduceOneValidChain()
    {
        var ledger = new InMemoryProviderAuthorizationLedger();
        const int writers = 64;

        Parallel.For(0, writers, index =>
        {
            ledger.Append(
                $"{Provider}-{index}",
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionRequested,
                Now.AddTicks(index),
                "Concurrent request.");
        });

        var decisions = ledger.Decisions();
        var evaluator = ledger.Snapshot();

        Assert.Equal(writers, decisions.Count);
        Assert.Equal(
            Enumerable.Range(1, writers).Select(x => (long)x),
            decisions.Select(x => x.Sequence));

        string? previousHash = null;
        foreach (var decision in decisions)
        {
            Assert.Equal(previousHash, decision.PreviousHash);
            previousHash = decision.RecordHash;
        }

        Assert.False(evaluator.HasIntegrityProblem);

        // Every writer recorded a request, not a grant, so the ledger is
        // consistent but authorizes nothing.
        Assert.All(
            Enumerable.Range(0, writers),
            index =>
            {
                var providerId = $"{Provider}-{index}";
                Assert.Equal(
                    ProviderAuthorizationState.PermissionRequested,
                    evaluator.EffectiveState(
                        providerId,
                        Now.AddTicks(writers)));
                Assert.False(evaluator.IsAuthorized(
                    providerId,
                    ProviderPermissionScope.CanonicalTrainingImport,
                    Now.AddTicks(writers)));
            });
    }

    [Fact]
    public void OlderBuild_RefusesLedgerWithNewerPolicyMajor()
    {
        // A decision written by a policy-2.0 build is well formed, so only the
        // policy-major guard can stop this build from evaluating it.
        var newer = ProviderAuthorizationDecision.Create(
            Guid.NewGuid().ToString("D"),
            1,
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.NotEstablished,
            ProviderAuthorizationState.PermissionRequested,
            "2.0.0",
            Now,
            Now,
            AuthorizationActor.LocalOperator("future-build"),
            "Written by a newer policy major.");

        var lookup = new ProviderAuthorizationEvaluator([newer])
            .Lookup(Provider, Now);

        Assert.Equal(
            ProviderAuthorizationLookupStatus.Unavailable,
            lookup.Status);
        Assert.Contains("newer", lookup.Reason);
        Assert.False(new ProviderAuthorizationEvaluator([newer])
            .IsAuthorized(
                Provider,
                ProviderPermissionScope.CanonicalTrainingImport,
                Now));

        var exception =
            Assert.Throws<InvalidProviderAuthorizationTransitionException>(
                () => new InMemoryProviderAuthorizationLedger([newer]));

        Assert.Contains("integrity", exception.Message);
    }

    [Fact]
    public void AppendProviderLevel_RequestAndDenyAreRecordedWithDerivedFromState()
    {
        var ledger = new InMemoryProviderAuthorizationLedger();

        var request = ledger.Append(
            Provider,
            scope: null,
            target: ProviderAuthorizationState.PermissionRequested,
            decidedAtUtc: Now,
            reason: "Record the provider-level request.");

        Assert.Null(request.Scope);
        Assert.True(request.IsProviderLevel);
        Assert.Equal(ProviderAuthorizationState.NotEstablished, request.FromState);

        var deny = ledger.Append(
            Provider,
            scope: null,
            target: ProviderAuthorizationState.PermissionDenied,
            decidedAtUtc: Now.AddMinutes(1),
            reason: "Record the provider-level denial.");

        Assert.Equal(1, request.Sequence);
        Assert.Equal(2, deny.Sequence);
        Assert.Equal(request.RecordHash, deny.PreviousHash);
        Assert.Equal(
            ProviderAuthorizationState.PermissionRequested,
            deny.FromState);

        var evaluator = ledger.Snapshot();
        Assert.False(evaluator.HasIntegrityProblem);
        Assert.Equal(
            ProviderAuthorizationState.PermissionDenied,
            evaluator.EffectiveState(Provider, Now.AddMinutes(1)));
        Assert.All(
            Enum.GetValues<ProviderPermissionScope>(),
            scope => Assert.False(evaluator.IsAuthorized(
                Provider,
                scope,
                Now.AddMinutes(1))));
    }

    [Fact]
    public void AppendProviderLevel_RevokeKeepsScopeStatesAndDeniesAuthorization()
    {
        var ledger = LedgerWithGrant();

        var revoke = ledger.Append(
            Provider,
            scope: null,
            target: ProviderAuthorizationState.PermissionRevoked,
            decidedAtUtc: Now.AddHours(1),
            reason: "Record the provider-level revocation.");

        Assert.Equal(
            ProviderAuthorizationState.PermissionGranted,
            revoke.FromState);

        var evaluator = ledger.Snapshot();
        Assert.False(evaluator.HasIntegrityProblem);
        Assert.Equal(
            ProviderAuthorizationState.PermissionRevoked,
            evaluator.EffectiveState(Provider, Now.AddHours(1)));
        Assert.Equal(
            ProviderAuthorizationState.PermissionGranted,
            evaluator.Lookup(Provider, Now.AddHours(1))
                .Projection!
                .ScopeState(ProviderPermissionScope.CanonicalTrainingImport));
        Assert.False(evaluator.IsAuthorized(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now.AddHours(1)));
    }

    [Fact]
    public void AppendProviderLevel_ExpireKeepsScopeStatesAndDeniesAuthorization()
    {
        var ledger = LedgerWithGrant();

        var expire = ledger.Append(
            Provider,
            scope: null,
            target: ProviderAuthorizationState.PermissionExpired,
            decidedAtUtc: Now.AddHours(1),
            reason: "Record the provider-level expiry.");

        Assert.Equal(
            ProviderAuthorizationState.PermissionGranted,
            expire.FromState);

        var evaluator = ledger.Snapshot();
        Assert.Equal(
            ProviderAuthorizationState.PermissionExpired,
            evaluator.EffectiveState(Provider, Now.AddHours(1)));
        Assert.Equal(
            ProviderAuthorizationState.PermissionGranted,
            evaluator.Lookup(Provider, Now.AddHours(1))
                .Projection!
                .ScopeState(ProviderPermissionScope.CanonicalTrainingImport));
        Assert.False(evaluator.IsAuthorized(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now.AddHours(1)));
    }

    [Fact]
    public void AppendProviderLevel_RejectsGrant()
    {
        var ledger = new InMemoryProviderAuthorizationLedger();

        var exception =
            Assert.Throws<InvalidProviderAuthorizationTransitionException>(
                () => ledger.Append(
                    Provider,
                    scope: null,
                    target: ProviderAuthorizationState.PermissionGranted,
                    decidedAtUtc: Now,
                    reason: "A provider-level grant is not allowed.",
                    evidence: EvidenceReference.FromLegacyText(
                        "provider-level-terms")));

        Assert.Contains(
            "provider-level",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, ledger.Count);
    }

    private static InMemoryProviderAuthorizationLedger LedgerWithGrant()
    {
        var ledger = new InMemoryProviderAuthorizationLedger();

        ledger.Append(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRequested,
            Now,
            "Record the request.");

        ledger.Append(
            Provider,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            Now.AddMinutes(1),
            "Record the grant.",
            EvidenceReference.FromLegacyText("ledger-contract-terms"),
            expiresAtUtc: Now.AddHours(3));

        return ledger;
    }

    [Fact]
    public void DefaultImportPath_StillUsesCodeDefinedStore()
    {
        // Opt-in, not default: constructing ImportService without an explicit
        // store must not select the in-memory ledger.
        var directory = Path.Combine(
            Path.GetTempPath(),
            "uam-ledger-contract-tests",
            Guid.NewGuid().ToString("N"));
        var service = new ImportService(
            new TrainingStoreFactory(Path.Combine(directory, "uam.db")));

        var field = typeof(ImportService).GetField(
            "_authorizations",
            BindingFlags.NonPublic | BindingFlags.Instance);

        Assert.NotNull(field);
        Assert.IsType<CodeDefinedProviderAuthorizationStore>(
            field.GetValue(service));
        Assert.False(Directory.Exists(directory));
    }
}
