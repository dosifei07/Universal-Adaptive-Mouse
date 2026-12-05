using System.Text;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Steps 1-3 of the authorization architecture: explicit time, immutable
/// decisions and a projection that must reproduce the existing code-defined
/// records exactly. These tests never touch the production store.
/// </summary>
public sealed class ProviderAuthorizationEvaluatorTests
{
    private static readonly DateTime Now =
        new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    private const string GoldenCanonical =
        "{\"decisionId\":\"00000000-0000-5000-8000-000000000001\"," +
        "\"sequence\":1,\"providerId\":\"canonical-json\"," +
        "\"scope\":\"CanonicalTrainingImport\"," +
        "\"fromState\":\"NotEstablished\"," +
        "\"toState\":\"PermissionRequested\",\"policyVersion\":\"1.0.0\"," +
        "\"decidedAtUtc\":\"2026-12-04T12:00:00.0000000Z\"," +
        "\"effectiveAtUtc\":\"2026-12-04T12:00:00.0000000Z\"," +
        "\"expiresAtUtc\":null,\"reviewDueAtUtc\":null,\"evidence\":null," +
        "\"actor\":{\"kind\":\"SystemSeed\",\"id\":\"baseline-registry\"}," +
        "\"reason\":\"Seed the code-defined authorization baseline.\"," +
        "\"supersedes\":null,\"previousHash\":null}";

    private const string GoldenHash =
        "0388e1ba4c6511d5c76f0c17e033e3816d35238324570226659518c3a7649bd0";

    [Fact]
    public void BaselineSeed_PreservesAimlabsKovaaksAndRiot()
    {
        var evaluator = new ProviderAuthorizationEvaluator(
            ProviderAuthorizationBaseline.CreateRegistrySeed());

        var aimlabs = evaluator.Lookup(ProviderRegistry.Aimlabs, Now);
        var kovaaks = evaluator.Lookup(ProviderRegistry.KovaaKs, Now);
        var riot = evaluator.Lookup(ProviderRegistry.RiotTelemetry, Now);
        var lab = evaluator.Lookup(ProviderRegistry.UamLab, Now);

        Assert.True(aimlabs.IsFound);
        Assert.Equal(
            ProviderAuthorizationState.PermissionRequested,
            aimlabs.Projection!.SummaryState);
        Assert.False(aimlabs.Projection.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport));

        Assert.Equal(
            ProviderAuthorizationLookupStatus.NotEstablished,
            kovaaks.Status);
        Assert.Null(kovaaks.Projection);
        Assert.False(evaluator.IsAuthorized(
            ProviderRegistry.KovaaKs,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));

        Assert.True(riot.IsFound);
        Assert.Equal(
            ProviderAuthorizationState.PermissionDenied,
            riot.Projection!.SummaryState);

        Assert.True(lab.Projection!.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport));
        Assert.False(lab.Projection.IsAuthorized(
            ProviderPermissionScope.Redistribution));
        Assert.Equal(
            ProviderAuthorizationState.NotEstablished,
            lab.Projection.ScopeState(
                ProviderPermissionScope.AutomatedExtraction));
    }

    [Fact]
    public void Projection_IsByteEquivalentToRegistry()
    {
        var seed = ProviderAuthorizationBaseline.CreateRegistrySeed();
        var evaluator = new ProviderAuthorizationEvaluator(seed);
        var asOf = ProviderAuthorizationBaseline.SeedTimeUtc.AddDays(1);

        foreach (var legacy in ProviderAuthorizationRegistry.All)
        {
            var lookup = evaluator.Lookup(legacy.ProviderId, asOf);

            // A provider with no recorded decision is NotEstablished, not a
            // fabricated empty record; every scope still projects that state.
            if (!lookup.IsFound)
            {
                Assert.Equal(
                    ProviderAuthorizationLookupStatus.NotEstablished,
                    lookup.Status);
                Assert.Equal(
                    ProviderAuthorizationState.NotEstablished,
                    legacy.EffectiveState(asOf));

                foreach (var scope in
                         Enum.GetValues<ProviderPermissionScope>())
                {
                    Assert.Equal(
                        ProviderAuthorizationState.NotEstablished,
                        legacy.Scope(scope).EffectiveState(asOf));
                }

                continue;
            }

            Assert.Equal(
                Dump(legacy, asOf),
                Dump(lookup.Projection!, asOf));
        }
    }

    [Fact]
    public void Canonical_Hash_MatchesGoldenVector()
    {
        var decision = ProviderAuthorizationDecision.Create(
            "00000000-0000-5000-8000-000000000001",
            1,
            ProviderRegistry.CanonicalJson,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.NotEstablished,
            ProviderAuthorizationState.PermissionRequested,
            ProviderAuthorizationBaseline.PolicyVersion,
            Now,
            Now,
            AuthorizationActor.SystemSeed("baseline-registry"),
            ProviderAuthorizationBaseline.RequestReason);

        Assert.Equal(517, GoldenCanonical.Length);
        Assert.Equal(
            GoldenCanonical,
            ProviderAuthorizationDecisionCanonicalizer.Serialize(decision));
        Assert.Equal(GoldenHash, decision.RecordHash);
    }

    [Fact]
    public void Append_RejectsFromStateTheLedgerDoesNotProject()
    {
        var seed = ProviderAuthorizationBaseline.CreateRegistrySeed().ToList();

        var wrong = ProviderAuthorizationDecision.Create(
            Guid.NewGuid().ToString("D"),
            seed.Count + 1,
            ProviderRegistry.Aimlabs,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.NotEstablished,
            ProviderAuthorizationState.PermissionRequested,
            ProviderAuthorizationBaseline.PolicyVersion,
            Now,
            Now,
            AuthorizationActor.LocalOperator("test"),
            "The ledger projects a pending request, not a fresh provider.",
            previousHash: seed[^1].RecordHash);

        Assert.Throws<InvalidProviderAuthorizationTransitionException>(
            () => ProviderAuthorizationDecisionRules.ValidateAppend(
                seed,
                wrong));
    }

    [Fact]
    public void Append_RejectsSequenceThatDoesNotMoveForward()
    {
        var seed = ProviderAuthorizationBaseline.CreateRegistrySeed().ToList();

        var duplicateSequence = ProviderAuthorizationDecision.Create(
            Guid.NewGuid().ToString("D"),
            seed.Count,
            ProviderRegistry.Aimlabs,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRequested,
            ProviderAuthorizationState.PermissionDenied,
            ProviderAuthorizationBaseline.PolicyVersion,
            Now,
            Now,
            AuthorizationActor.LocalOperator("test"),
            "Reuses the last sequence.",
            previousHash: seed[^1].RecordHash);

        Assert.Throws<InvalidProviderAuthorizationTransitionException>(
            () => ProviderAuthorizationDecisionRules.ValidateAppend(
                seed,
                duplicateSequence));
    }

    [Fact]
    public void Migration_MayNeverGrant()
    {
        var exception =
            Assert.Throws<InvalidProviderAuthorizationTransitionException>(
                () => ProviderAuthorizationDecision.Create(
                    Guid.NewGuid().ToString("D"),
                    1,
                    ProviderRegistry.Aimlabs,
                    ProviderPermissionScope.CanonicalTrainingImport,
                    ProviderAuthorizationState.PermissionRequested,
                    ProviderAuthorizationState.PermissionGranted,
                    ProviderAuthorizationBaseline.PolicyVersion,
                    Now,
                    Now,
                    AuthorizationActor.Migration("legacy-import"),
                    "Migration tries to grant.",
                    EvidenceReference.FromLegacyText("legacy-terms")));

        Assert.Contains("never grant", exception.Message);
    }

    [Fact]
    public void Grant_RequiresEvidenceAndRejectsRejectedEvidence()
    {
        Assert.Throws<InvalidProviderAuthorizationTransitionException>(
            () => ProviderAuthorizationDecision.Create(
                Guid.NewGuid().ToString("D"),
                1,
                ProviderRegistry.Aimlabs,
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionRequested,
                ProviderAuthorizationState.PermissionGranted,
                ProviderAuthorizationBaseline.PolicyVersion,
                Now,
                Now,
                AuthorizationActor.LocalOperator("test"),
                "Grant without evidence."));

        Assert.Throws<InvalidProviderAuthorizationTransitionException>(
            () => ProviderAuthorizationDecision.Create(
                Guid.NewGuid().ToString("D"),
                1,
                ProviderRegistry.Aimlabs,
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionRequested,
                ProviderAuthorizationState.PermissionGranted,
                ProviderAuthorizationBaseline.PolicyVersion,
                Now,
                Now,
                AuthorizationActor.LocalOperator("test"),
                "Grant with rejected evidence.",
                EvidenceReference.Create(
                    ProviderEvidenceKind.WrittenPermission,
                    "rejected-letter",
                    verification: ProviderEvidenceVerification.Rejected)));
    }

    [Fact]
    public void GrantCarryingExpiredEvidence_ProjectsExpired()
    {
        var ledger = new List<ProviderAuthorizationDecision>();

        Append(
            ledger,
            ProviderRegistry.CanonicalJson,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRequested,
            Now);

        Append(
            ledger,
            ProviderRegistry.CanonicalJson,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            Now,
            EvidenceReference.Create(
                ProviderEvidenceKind.WrittenPermission,
                "expired-letter",
                verification: ProviderEvidenceVerification.Expired));

        var projection = new ProviderAuthorizationEvaluator(ledger)
            .Lookup(ProviderRegistry.CanonicalJson, Now)
            .Projection!;

        Assert.Equal(
            ProviderAuthorizationState.PermissionExpired,
            projection.ScopeState(
                ProviderPermissionScope.CanonicalTrainingImport));
        Assert.Equal(
            ProviderAuthorizationState.PermissionExpired,
            projection.SummaryState);
        Assert.False(projection.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport));
    }

    [Fact]
    public void GrantExpiry_IsDerivedFromAsOf()
    {
        var expiry = Now.AddHours(1);
        var ledger = new List<ProviderAuthorizationDecision>();

        Append(
            ledger,
            ProviderRegistry.Aimlabs,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRequested,
            Now);

        Append(
            ledger,
            ProviderRegistry.Aimlabs,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            Now,
            EvidenceReference.FromLegacyText("synthetic-terms"),
            expiry);

        var evaluator = new ProviderAuthorizationEvaluator(ledger);

        var before = evaluator.Lookup(
            ProviderRegistry.Aimlabs,
            expiry.AddTicks(-1));
        var atExpiry = evaluator.Lookup(ProviderRegistry.Aimlabs, expiry);

        Assert.True(before.Projection!.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport));
        Assert.False(atExpiry.Projection!.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport));
        Assert.Equal(
            ProviderAuthorizationState.PermissionExpired,
            atExpiry.Projection.ScopeState(
                ProviderPermissionScope.CanonicalTrainingImport));
    }

    [Fact]
    public void ProviderLevelRequest_IsNeutralAndProviderDenialWins()
    {
        var ledger = ProviderAuthorizationBaseline.CreateRegistrySeed()
            .ToList();

        Append(
            ledger,
            ProviderRegistry.KovaaKs,
            scope: null,
            ProviderAuthorizationState.PermissionRequested,
            Now);

        var requested = new ProviderAuthorizationEvaluator(ledger)
            .Lookup(ProviderRegistry.KovaaKs, Now).Projection!;

        Assert.Equal(
            ProviderAuthorizationState.PermissionRequested,
            requested.SummaryState);
        Assert.False(requested.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport));
        Assert.Equal(
            ProviderAuthorizationState.NotEstablished,
            requested.ScopeState(
                ProviderPermissionScope.CanonicalTrainingImport));

        Append(
            ledger,
            ProviderRegistry.UamLab,
            scope: null,
            ProviderAuthorizationState.PermissionRevoked,
            Now.AddSeconds(1));

        var revoked = new ProviderAuthorizationEvaluator(ledger)
            .Lookup(ProviderRegistry.UamLab, Now.AddSeconds(1)).Projection!;

        Assert.Equal(
            ProviderAuthorizationState.PermissionRevoked,
            revoked.SummaryState);
        Assert.False(revoked.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport));
        Assert.Equal(
            ProviderAuthorizationState.PermissionGranted,
            revoked.ScopeState(
                ProviderPermissionScope.CanonicalTrainingImport));
    }

    [Fact]
    public void Lookup_DistinguishesNotEstablishedFromUnavailable()
    {
        var seed = ProviderAuthorizationBaseline.CreateRegistrySeed();
        var evaluator = new ProviderAuthorizationEvaluator(seed);

        Assert.Equal(
            ProviderAuthorizationLookupStatus.NotEstablished,
            evaluator.Lookup("no-such-provider", Now).Status);
        Assert.Equal(
            ProviderAuthorizationLookupStatus.NotEstablished,
            evaluator.Lookup("   ", Now).Status);

        var broken = ProviderAuthorizationDecision.Create(
            Guid.NewGuid().ToString("D"),
            1,
            ProviderRegistry.CanonicalJson,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.NotEstablished,
            ProviderAuthorizationState.PermissionRequested,
            ProviderAuthorizationBaseline.PolicyVersion,
            Now,
            Now,
            AuthorizationActor.LocalOperator("test"),
            "Broken chain for the test.",
            previousHash: new string('a', 64));

        var brokenLookup = new ProviderAuthorizationEvaluator([broken])
            .Lookup(ProviderRegistry.CanonicalJson, Now);

        Assert.Equal(
            ProviderAuthorizationLookupStatus.Unavailable,
            brokenLookup.Status);
        Assert.Contains("hash chain", brokenLookup.Reason);
        Assert.False(new ProviderAuthorizationEvaluator([broken])
            .IsAuthorized(
                ProviderRegistry.CanonicalJson,
                ProviderPermissionScope.CanonicalTrainingImport,
                Now));
    }

    [Fact]
    public void Lookup_DuplicateDecisionId_IsUnavailable()
    {
        var id = Guid.NewGuid().ToString("D");

        var request = ProviderAuthorizationDecision.Create(
            id,
            1,
            ProviderRegistry.CanonicalJson,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.NotEstablished,
            ProviderAuthorizationState.PermissionRequested,
            ProviderAuthorizationBaseline.PolicyVersion,
            Now,
            Now,
            AuthorizationActor.LocalOperator("test"),
            "First decision.");

        var grant = ProviderAuthorizationDecision.Create(
            id,
            2,
            ProviderRegistry.CanonicalJson,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRequested,
            ProviderAuthorizationState.PermissionGranted,
            ProviderAuthorizationBaseline.PolicyVersion,
            Now,
            Now,
            AuthorizationActor.LocalOperator("test"),
            "Second decision reuses the id.",
            EvidenceReference.FromLegacyText("synthetic-terms"),
            previousHash: request.RecordHash);

        var lookup = new ProviderAuthorizationEvaluator([request, grant])
            .Lookup(ProviderRegistry.CanonicalJson, Now);

        Assert.Equal(
            ProviderAuthorizationLookupStatus.Unavailable,
            lookup.Status);
        Assert.Contains("Duplicate", lookup.Reason);
    }

    [Fact]
    public async Task Import_UsesInjectedClockForExpiry()
    {
        var expiry = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var record = ProviderAuthorization.Create(
            ProviderRegistry.CanonicalJson,
            ProviderAuthorizationState.PermissionGranted,
            [
                ProviderScopeAuthorization.Create(
                    ProviderPermissionScope.CanonicalTrainingImport,
                    ProviderAuthorizationState.PermissionGranted,
                    "synthetic-terms",
                    decidedAtUtc: Now,
                    expiresAtUtc: expiry)
            ],
            evidenceReference: "synthetic-terms");

        var directory = Path.Combine(
            Path.GetTempPath(),
            "uam-authorization-evaluator-tests",
            Guid.NewGuid().ToString("N"));
        var databasePath = Path.Combine(directory, "uam.db");

        // The wall clock is before the expiry; only the injected clock can
        // produce the expired state.
        var service = new ImportService(
            new TrainingStoreFactory(databasePath),
            new FixedStore(record),
            new FixedTimeProvider(expiry.AddDays(1)));

        var document = Document("injected-clock");
        var json = TrainingDocumentJson.Serialize(document);

        var exception = await Assert.ThrowsAsync<ProviderNotAuthorizedException>(
            () => service.ImportContentAsync(json));

        Assert.Equal(
            ProviderAuthorizationState.PermissionExpired,
            exception.State);
        Assert.False(File.Exists(databasePath));
    }

    [Fact]
    public void ViewModel_UsesInjectedClockForExpiry()
    {
        var expiry = Now.AddHours(1);
        var record = ProviderAuthorization.Create(
            ProviderRegistry.CanonicalJson,
            ProviderAuthorizationState.PermissionGranted,
            [
                ProviderScopeAuthorization.Create(
                    ProviderPermissionScope.CanonicalTrainingImport,
                    ProviderAuthorizationState.PermissionGranted,
                    "synthetic-terms",
                    decidedAtUtc: Now,
                    expiresAtUtc: expiry)
            ],
            evidenceReference: "synthetic-terms");

        var provider = ProviderRegistry.Get(ProviderRegistry.CanonicalJson);

        var before = new ProviderStatusViewModel(
            provider,
            ProviderHealth.Ready,
            string.Empty,
            record,
            new FixedTimeProvider(expiry.AddMinutes(-1)));

        var after = new ProviderStatusViewModel(
            provider,
            ProviderHealth.Ready,
            string.Empty,
            record,
            new FixedTimeProvider(expiry));

        Assert.True(before.CanImportCanonical);
        Assert.False(after.CanImportCanonical);
        Assert.Equal(
            ProviderAuthorizationState.PermissionExpired,
            after.AuthorizationState);
    }

    private static void Append(
        List<ProviderAuthorizationDecision> ledger,
        string providerId,
        ProviderPermissionScope? scope,
        ProviderAuthorizationState toState,
        DateTime at,
        EvidenceReference? evidence = null,
        DateTime? expiresAtUtc = null,
        AuthorizationActor? actor = null)
    {
        var fromState = scope is { } value
            ? ProviderAuthorizationFold.ScopeState(
                ledger,
                providerId,
                value,
                at)
            : ProviderAuthorizationFold.ProviderState(
                ledger,
                providerId,
                at);

        var decision = ProviderAuthorizationDecision.Create(
            Guid.NewGuid().ToString("D"),
            ledger.Count + 1,
            providerId,
            scope,
            fromState,
            toState,
            ProviderAuthorizationBaseline.PolicyVersion,
            at,
            at,
            actor ?? AuthorizationActor.LocalOperator("test"),
            "Synthetic test decision.",
            evidence,
            expiresAtUtc,
            previousHash: ledger.Count == 0
                ? null
                : ledger[^1].RecordHash);

        ProviderAuthorizationDecisionRules.ValidateAppend(ledger, decision);
        ledger.Add(decision);
    }

    private static string Dump(ProviderAuthorization authorization, DateTime asOf)
    {
        var builder = new StringBuilder();
        builder.Append(authorization.ProviderId)
            .Append('|')
            .Append(authorization.EffectiveState(asOf))
            .Append('\n');

        foreach (var scope in Enum.GetValues<ProviderPermissionScope>())
        {
            var record = authorization.Scope(scope);
            builder.Append(scope)
                .Append('=')
                .Append(record.EffectiveState(asOf))
                .Append('|')
                .Append(record.EvidenceReference ?? "-")
                .Append('\n');
        }

        return AppendLists(builder, authorization, asOf).ToString();
    }

    private static string Dump(
        ProviderAuthorizationProjection projection,
        DateTime asOf)
    {
        var builder = new StringBuilder();
        builder.Append(projection.ProviderId)
            .Append('|')
            .Append(projection.SummaryState)
            .Append('\n');

        foreach (var scope in Enum.GetValues<ProviderPermissionScope>())
        {
            var record = projection.Scope(scope);
            builder.Append(scope)
                .Append('=')
                .Append(record.State)
                .Append('|')
                .Append(record.Evidence?.Locator ?? "-")
                .Append('\n');
        }

        builder.Append("authorized=")
            .Append(string.Join(',', projection.AuthorizedScopes()))
            .Append('\n');
        builder.Append("pending=")
            .Append(string.Join(',', projection.PendingScopes()))
            .Append('\n');
        builder.Append("expired=")
            .Append(string.Join(',', projection.ExpiredScopes()))
            .Append('\n');
        builder.Append("revoked=")
            .Append(string.Join(',', projection.RevokedScopes()))
            .Append('\n');

        return builder.ToString();
    }

    private static StringBuilder AppendLists(
        StringBuilder builder,
        ProviderAuthorization authorization,
        DateTime asOf)
    {
        builder.Append("authorized=")
            .Append(string.Join(',', authorization.AuthorizedScopes(asOf)))
            .Append('\n');
        builder.Append("pending=")
            .Append(string.Join(',', authorization.PendingScopes(asOf)))
            .Append('\n');
        builder.Append("expired=")
            .Append(string.Join(',', authorization.ExpiredScopes(asOf)))
            .Append('\n');
        builder.Append("revoked=")
            .Append(string.Join(',', authorization.RevokedScopes(asOf)))
            .Append('\n');

        return builder;
    }

    private static TrainingDocument Document(string sessionId)
    {
        return new TrainingDocument
        {
            Provider = ProviderRegistry.CanonicalJson,
            CaptureMethod = "json-import",
            SourceSessionId = sessionId,
            Observations =
            [
                new TrainingObservation
                {
                    SessionId = sessionId,
                    GameId = "valorant",
                    ScenarioId = "gridshot",
                    TimestampUtc = Now.AddMinutes(-10),
                    DirectionDegrees = 0,
                    SpeedPixelsPerSecond = 650,
                    SignedErrorRatio = 0.12,
                    AcquisitionTimeMs = 320,
                    Hit = true,
                    MovementKind = MovementKind.Flick
                }
            ]
        };
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedTimeProvider(DateTime utcNow)
        {
            _now = new DateTimeOffset(utcNow);
        }

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class FixedStore : IProviderAuthorizationStore
    {
        private readonly ProviderAuthorization _record;

        public FixedStore(ProviderAuthorization record)
        {
            _record = record;
        }

        public IReadOnlyList<ProviderAuthorization> All => [_record];

        public ProviderAuthorization? Find(string? providerId)
        {
            return string.Equals(
                _record.ProviderId,
                providerId,
                StringComparison.OrdinalIgnoreCase)
                ? _record
                : null;
        }
    }
}
