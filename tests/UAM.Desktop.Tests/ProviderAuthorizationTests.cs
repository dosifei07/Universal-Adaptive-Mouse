using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Authorization is per provider and per scope. These tests deliberately try
/// to cross provider and scope boundaries: no test may make an unauthorized
/// provider importable merely by granting a neighbouring record.
/// </summary>
public sealed class ProviderAuthorizationTests
{
    private static readonly DateTime Now =
        new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Aimlabs_RemainsResearchAndPermissionRequested()
    {
        var provider = ProviderRegistry.Get(ProviderRegistry.Aimlabs);
        var authorization = ProviderAuthorizationRegistry.Get(
            ProviderRegistry.Aimlabs);

        Assert.Equal(ProviderMaturity.Research, provider.Maturity);
        Assert.Equal(TermsPosition.PermissionRequested, provider.Terms);
        Assert.False(provider.CanIntegrate);
        Assert.Equal(
            ProviderAuthorizationState.PermissionRequested,
            authorization.EffectiveState(Now));
        Assert.Empty(authorization.AuthorizedScopes(Now));
        Assert.False(ProviderAuthorizationRegistry.IsAuthorized(
            ProviderRegistry.Aimlabs,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
    }

    [Fact]
    public void Kovaaks_RemainsNotEstablishedAndIsNotADenial()
    {
        var provider = ProviderRegistry.Get(ProviderRegistry.KovaaKs);
        var authorization = ProviderAuthorizationRegistry.Get(
            ProviderRegistry.KovaaKs);

        Assert.Equal(ProviderMaturity.Planned, provider.Maturity);
        Assert.Equal(TermsPosition.NotEstablished, provider.Terms);
        Assert.False(provider.CanIntegrate);
        Assert.Equal(
            ProviderAuthorizationState.NotEstablished,
            authorization.EffectiveState(Now));
        Assert.Empty(authorization.AuthorizedScopes(Now));
        Assert.DoesNotContain(
            "denied",
            authorization.Note ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(ProviderAuthorizationRegistry.IsAuthorized(
            ProviderRegistry.KovaaKs,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
    }

    [Fact]
    public void AuthorizingAimlabs_DoesNotAuthorizeKovaaks()
    {
        var aimlabs = GrantAllScopes(
            ProviderAuthorizationRegistry.Get(ProviderRegistry.Aimlabs));
        var kovaaks = ProviderAuthorizationRegistry.Get(
            ProviderRegistry.KovaaKs);

        Assert.True(aimlabs.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
        Assert.False(kovaaks.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
        Assert.Equal(
            ProviderAuthorizationState.NotEstablished,
            kovaaks.EffectiveState(Now));
    }

    [Fact]
    public void AuthorizingOneScope_DoesNotAuthorizeUnrelatedScopes()
    {
        var aimlabs = ProviderAuthorizationPolicy.Transition(
            ProviderAuthorizationRegistry.Get(ProviderRegistry.Aimlabs),
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            Now,
            "Synthetic test evidence for one scope only.",
            evidenceReference: "synthetic-test-evidence");

        Assert.True(aimlabs.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
        Assert.False(aimlabs.IsAuthorized(
            ProviderPermissionScope.ResearchCollection,
            Now));
        Assert.False(aimlabs.IsAuthorized(
            ProviderPermissionScope.AutomatedExtraction,
            Now));
        Assert.False(aimlabs.IsAuthorized(
            ProviderPermissionScope.LocalResearchStorage,
            Now));
        Assert.False(aimlabs.IsAuthorized(
            ProviderPermissionScope.Redistribution,
            Now));
    }

    [Fact]
    public void UnknownProviders_DefaultToUnauthorized()
    {
        var authorization = ProviderAuthorizationRegistry.Find(
            "a-provider-that-does-not-exist");

        Assert.Null(authorization);
        Assert.False(ProviderAuthorizationRegistry.IsAuthorized(
            "a-provider-that-does-not-exist",
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
        Assert.False(ProviderAuthorizationPolicy.IsAuthorized(
            "a-provider-that-does-not-exist",
            authorization,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
        Assert.Equal(
            ProviderAuthorizationState.NotEstablished,
            ProviderAuthorizationPolicy.EffectiveState(
                "a-provider-that-does-not-exist",
                authorization,
                Now));
    }

    [Fact]
    public async Task MissingAuthorization_BlocksCanonicalImport()
    {
        using var fixture = new ImportFixture(new StubAuthorizationStore());

        var exception = await Assert.ThrowsAsync<ProviderNotAuthorizedException>(
            () => fixture.Import(Document("missing-authorization")));

        Assert.Equal(
            ProviderPermissionScope.CanonicalTrainingImport,
            exception.Scope);
        Assert.Equal(
            ProviderAuthorizationState.NotEstablished,
            exception.State);
        await fixture.AssertStoreEmpty();
    }

    [Fact]
    public async Task AuthorizationForAnotherProvider_BlocksImportBeforeWrites()
    {
        // H1: a valid, live grant for Aimlabs must never authorize a
        // canonical-json document, even though the injected record is itself
        // internally consistent.
        var aimlabsGrant = GrantAllScopes(
            ProviderAuthorizationRegistry.Get(ProviderRegistry.Aimlabs));

        Assert.True(aimlabsGrant.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport,
            DateTime.UtcNow));

        using var fixture = new ImportFixture(
            new MisroutedAuthorizationStore(aimlabsGrant));

        var exception = await Assert.ThrowsAsync<ProviderNotAuthorizedException>(
            () => fixture.Import(Document("mismatched-provider-identity")));

        Assert.Equal(
            ProviderPermissionScope.CanonicalTrainingImport,
            exception.Scope);
        Assert.Equal(
            ProviderAuthorizationState.NotEstablished,
            exception.State);
        Assert.False(ProviderAuthorizationPolicy.IsAuthorized(
            ProviderRegistry.CanonicalJson,
            aimlabsGrant,
            ProviderPermissionScope.CanonicalTrainingImport,
            DateTime.UtcNow));
        await fixture.AssertStoreEmpty();
    }

    [Fact]
    public async Task AuthorizationStoreFailure_FailsClosed()
    {
        using var fixture = new ImportFixture(new ThrowingAuthorizationStore());

        var exception = await Assert.ThrowsAsync<ProviderNotAuthorizedException>(
            () => fixture.Import(Document("store-failure")));

        Assert.Equal(
            ProviderAuthorizationState.NotEstablished,
            exception.State);
        await fixture.AssertStoreEmpty();
    }

    [Fact]
    public async Task RevokedAuthorization_BlocksFutureImports()
    {
        var revoked = ProviderAuthorizationPolicy.Transition(
            ProviderAuthorizationRegistry.Get(ProviderRegistry.CanonicalJson),
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRevoked,
            Now,
            "Synthetic revocation test.");

        using var fixture = new ImportFixture(
            new StubAuthorizationStore(revoked));

        var exception = await Assert.ThrowsAsync<ProviderNotAuthorizedException>(
            () => fixture.Import(Document("revoked-authorization")));

        Assert.Equal(
            ProviderAuthorizationState.PermissionRevoked,
            exception.State);
        Assert.Contains(
            revoked.Audit,
            entry => entry.ToState ==
                ProviderAuthorizationState.PermissionRevoked);
        await fixture.AssertStoreEmpty();
    }

    [Fact]
    public async Task ExpiredAuthorization_IsRejected()
    {
        var expired = WithGrantedScopes(
            ProviderRegistry.CanonicalJson,
            GrantedScope(
                ProviderPermissionScope.CanonicalTrainingImport,
                decidedAtUtc: DateTime.UtcNow.AddDays(-3),
                expiresAtUtc: DateTime.UtcNow.AddDays(-1)));

        Assert.Equal(
            ProviderAuthorizationState.PermissionExpired,
            expired.ScopeState(
                ProviderPermissionScope.CanonicalTrainingImport,
                DateTime.UtcNow));
        Assert.False(expired.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport,
            DateTime.UtcNow));

        using var fixture = new ImportFixture(
            new StubAuthorizationStore(expired));

        var exception = await Assert.ThrowsAsync<ProviderNotAuthorizedException>(
            () => fixture.Import(Document("expired-authorization")));

        Assert.Equal(
            ProviderAuthorizationState.PermissionExpired,
            exception.State);
        await fixture.AssertStoreEmpty();
    }

    [Fact]
    public async Task ProviderIdCasing_IsComparedOrdinalIgnoreCase()
    {
        var canonical = ProviderAuthorizationRegistry.Get(
            ProviderRegistry.CanonicalJson);
        var upperCaseRecord = ProviderAuthorization.Create(
            "CANONICAL-JSON",
            canonical.State,
            canonical.Scopes);

        Assert.True(ProviderAuthorizationPolicy.IsSameProvider(
            ProviderRegistry.CanonicalJson,
            upperCaseRecord.ProviderId));
        Assert.True(ProviderAuthorizationPolicy.IsAuthorized(
            ProviderRegistry.CanonicalJson,
            upperCaseRecord,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));

        using var fixture = new ImportFixture(
            new StubAuthorizationStore(upperCaseRecord));

        var result = await fixture.Import(Document("casing"));

        Assert.Equal(ImportOutcome.Imported, result.Outcome);
    }

    [Fact]
    public void ProviderIdWhitespace_IsAnInvalidIdentity()
    {
        var canonical = ProviderAuthorizationRegistry.Get(
            ProviderRegistry.CanonicalJson);

        Assert.Throws<ArgumentException>(() => ProviderAuthorization.Create(
            " canonical-json ",
            canonical.State,
            canonical.Scopes));
        Assert.Throws<ArgumentException>(() => ProviderAuthorization.Create(
            "canonical json",
            canonical.State,
            canonical.Scopes));
        Assert.Throws<ArgumentException>(() => ProviderAuthorization.Create(
            "   ",
            canonical.State,
            canonical.Scopes));
        Assert.Throws<ArgumentException>(() => ProviderAuthorization.Create(
            string.Empty,
            canonical.State,
            canonical.Scopes));

        Assert.Null(ProviderAuthorizationRegistry.Find(" canonical-json "));
        Assert.Null(ProviderAuthorizationRegistry.Find("canonical json"));
        Assert.Null(ProviderAuthorizationRegistry.Find("   "));
        Assert.False(ProviderAuthorizationPolicy.IsSameProvider(
            ProviderRegistry.CanonicalJson,
            " canonical-json "));
        Assert.False(ProviderAuthorizationPolicy.IsSameProvider(
            ProviderRegistry.CanonicalJson,
            string.Empty));
        Assert.False(ProviderAuthorizationPolicy.IsSameProvider(
            null,
            ProviderRegistry.CanonicalJson));
    }

    [Fact]
    public void EvidenceFreeGrant_IsImpossible()
    {
        Assert.Throws<InvalidProviderAuthorizationTransitionException>(() =>
            ProviderScopeAuthorization.Create(
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionGranted));
        Assert.Throws<InvalidProviderAuthorizationTransitionException>(() =>
            ProviderScopeAuthorization.Create(
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionGranted,
                string.Empty));

        // No public constructor or public initializer can build a bypass.
        Assert.Empty(typeof(ProviderScopeAuthorization).GetConstructors());
        Assert.All(
            typeof(ProviderScopeAuthorization).GetProperties(),
            property => Assert.False(property.SetMethod?.IsPublic ?? false));
    }

    [Fact]
    public void GrantedSummaryWithoutAGrantedScope_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => ProviderAuthorization.Create(
            ProviderRegistry.CanonicalJson,
            ProviderAuthorizationState.PermissionGranted,
            [
                ProviderScopeAuthorization.NotEstablished(
                    ProviderPermissionScope.CanonicalTrainingImport)
            ]));
    }

    [Fact]
    public void InvisibleEvidence_IsRejectedByGrantPaths()
    {
        var aimlabs = ProviderAuthorizationRegistry.Get(ProviderRegistry.Aimlabs);
        var invisibleValues = new[]
        {
            "\u200B",
            "\uFEFF",
            "\u200D",
            " \u200B "
        };

        foreach (var evidence in invisibleValues)
        {
            Assert.Throws<InvalidProviderAuthorizationTransitionException>(() =>
                ProviderScopeAuthorization.Create(
                    ProviderPermissionScope.CanonicalTrainingImport,
                    ProviderAuthorizationState.PermissionGranted,
                    evidence,
                    decidedAtUtc: Now));

            Assert.Throws<InvalidProviderAuthorizationTransitionException>(() =>
                ProviderAuthorizationPolicy.Transition(
                    aimlabs,
                    ProviderPermissionScope.CanonicalTrainingImport,
                    ProviderAuthorizationState.PermissionGranted,
                    Now,
                    "Invisible evidence is not evidence.",
                    evidenceReference: evidence));
        }

        var valid = ProviderScopeAuthorization.Create(
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            "https://example.test/provider-terms#import",
            decidedAtUtc: Now);

        Assert.Equal(
            "https://example.test/provider-terms#import",
            valid.EvidenceReference);
    }

    [Fact]
    public void InvisibleProviderIdentifiers_AreRejected()
    {
        var canonical = ProviderAuthorizationRegistry.Get(
            ProviderRegistry.CanonicalJson);

        Assert.False(ProviderAuthorizationPolicy.IsValidProviderId(
            "canonical-json\u200B"));
        Assert.False(ProviderAuthorizationPolicy.IsValidProviderId(
            "\uFEFFcanonical-json"));
        Assert.False(ProviderAuthorizationPolicy.IsValidProviderId("\u200B"));
        Assert.False(ProviderAuthorizationPolicy.IsValidProviderId(
            "canonical-json\u200D"));
        Assert.True(ProviderAuthorizationPolicy.IsValidProviderId(
            ProviderRegistry.CanonicalJson));

        Assert.Throws<ArgumentException>(() => ProviderAuthorization.Create(
            "canonical-json\u200B",
            canonical.State,
            canonical.Scopes));
        Assert.Throws<ArgumentException>(() => ProviderAuthorization.Create(
            "\uFEFFcanonical-json",
            canonical.State,
            canonical.Scopes));

        Assert.Null(ProviderAuthorizationRegistry.Find("canonical-json\u200B"));
    }

    [Fact]
    public void WhitespaceOnlyEvidence_IsRejectedByGrantPaths()
    {
        var aimlabs = ProviderAuthorizationRegistry.Get(ProviderRegistry.Aimlabs);

        Assert.Throws<InvalidProviderAuthorizationTransitionException>(() =>
            ProviderAuthorizationPolicy.Transition(
                aimlabs,
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionGranted,
                Now,
                "Whitespace evidence is not evidence.",
                evidenceReference: "   "));

        Assert.Throws<InvalidProviderAuthorizationTransitionException>(() =>
            ProviderAuthorizationPolicy.Transition(
                aimlabs,
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionGranted,
                Now,
                "Missing evidence."));
    }

    [Fact]
    public void ScopeKeyIdentityMismatch_IsRejected()
    {
        var scopes = new Dictionary<
            ProviderPermissionScope,
            ProviderScopeAuthorization>
        {
            [ProviderPermissionScope.CanonicalTrainingImport] =
                ProviderScopeAuthorization.Create(
                    ProviderPermissionScope.Redistribution,
                    ProviderAuthorizationState.PermissionGranted,
                    "synthetic-test-evidence",
                    decidedAtUtc: Now)
        };

        Assert.Throws<ArgumentException>(() => ProviderAuthorization.Create(
            ProviderRegistry.CanonicalJson,
            ProviderAuthorizationState.PermissionGranted,
            scopes));
    }

    [Fact]
    public void ScopeAndAuditCollections_AreDeeplyImmutable()
    {
        var canonical = ProviderAuthorizationRegistry.Get(
            ProviderRegistry.CanonicalJson);
        var scopes = new Dictionary<
            ProviderPermissionScope,
            ProviderScopeAuthorization>(canonical.Scopes);
        var audit = new List<ProviderAuthorizationAuditEntry>();

        var record = ProviderAuthorization.Create(
            ProviderRegistry.CanonicalJson,
            canonical.State,
            scopes,
            audit: audit);

        scopes[ProviderPermissionScope.Redistribution] =
            ProviderScopeAuthorization.Create(
                ProviderPermissionScope.Redistribution,
                ProviderAuthorizationState.PermissionGranted,
                "forged-after-creation",
                decidedAtUtc: Now);

        audit.Add(ProviderAuthorizationAuditEntry.Create(
            Now,
            ProviderRegistry.CanonicalJson,
            ProviderPermissionScope.Redistribution,
            ProviderAuthorizationState.NotEstablished,
            ProviderAuthorizationState.PermissionGranted,
            "forged-after-creation",
            "forged"));

        Assert.Equal(
            ProviderAuthorizationState.NotEstablished,
            record.ScopeState(ProviderPermissionScope.Redistribution, Now));
        Assert.Empty(record.Audit);

        var scopeDictionary = Assert.IsAssignableFrom<
            IDictionary<
                ProviderPermissionScope,
                ProviderScopeAuthorization>>(record.Scopes);

        Assert.True(scopeDictionary.IsReadOnly);
        Assert.Throws<NotSupportedException>(() =>
            scopeDictionary[ProviderPermissionScope.Redistribution] =
                ProviderScopeAuthorization.Create(
                    ProviderPermissionScope.Redistribution,
                    ProviderAuthorizationState.NotEstablished));

        Assert.True(
            ((IList<ProviderAuthorizationAuditEntry>)record.Audit).IsReadOnly);
    }

    [Fact]
    public void AmbiguousOrInvalidDates_AreRejected()
    {
        var unspecified = new DateTime(
            2026,
            12,
            4,
            12,
            0,
            0,
            DateTimeKind.Unspecified);

        Assert.Throws<ArgumentException>(() => ProviderScopeAuthorization.Create(
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            "synthetic-test-evidence",
            decidedAtUtc: unspecified));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ProviderScopeAuthorization.Create(
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionGranted,
                "synthetic-test-evidence",
                decidedAtUtc: default(DateTime)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ProviderScopeAuthorization.Create(
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionGranted,
                "synthetic-test-evidence",
                decidedAtUtc: DateTime.MaxValue));

        var local = new DateTime(
            2026,
            12,
            4,
            12,
            0,
            0,
            DateTimeKind.Local);
        var normalized = ProviderScopeAuthorization.Create(
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            "synthetic-test-evidence",
            decidedAtUtc: local);

        Assert.Equal(DateTimeKind.Utc, normalized.DecidedAtUtc!.Value.Kind);
        Assert.Equal(local.ToUniversalTime(), normalized.DecidedAtUtc.Value);

        var aimlabs = ProviderAuthorizationRegistry.Get(ProviderRegistry.Aimlabs);

        Assert.Throws<ArgumentException>(() =>
            ProviderAuthorizationPolicy.Transition(
                aimlabs,
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionGranted,
                unspecified,
                "Ambiguous time is not accepted.",
                evidenceReference: "synthetic-test-evidence"));
    }

    [Fact]
    public void DeniedProviderSummary_WithGrantedScope_IsRejected()
    {
        var scopes = new Dictionary<
            ProviderPermissionScope,
            ProviderScopeAuthorization>
        {
            [ProviderPermissionScope.CanonicalTrainingImport] =
                GrantedScope(ProviderPermissionScope.CanonicalTrainingImport)
        };

        Assert.Throws<ArgumentException>(() => ProviderAuthorization.Create(
            ProviderRegistry.CanonicalJson,
            ProviderAuthorizationState.PermissionDenied,
            scopes));
    }

    [Fact]
    public void RevokedProviderSummary_MayKeepHistoricalGrantButNeverAuthorizes()
    {
        var scopes = new Dictionary<
            ProviderPermissionScope,
            ProviderScopeAuthorization>
        {
            [ProviderPermissionScope.CanonicalTrainingImport] =
                GrantedScope(ProviderPermissionScope.CanonicalTrainingImport)
        };

        var revoked = ProviderAuthorization.Create(
            ProviderRegistry.CanonicalJson,
            ProviderAuthorizationState.PermissionRevoked,
            scopes);

        Assert.Equal(
            ProviderAuthorizationState.PermissionRevoked,
            revoked.EffectiveState(Now));
        Assert.False(revoked.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
        Assert.False(ProviderAuthorizationPolicy.IsAuthorized(
            ProviderRegistry.CanonicalJson,
            revoked,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
    }

    [Fact]
    public void ProviderLevelRevocationAndExpiry_ArePreserved()
    {
        var canonical = ProviderAuthorizationRegistry.Get(
            ProviderRegistry.CanonicalJson);

        var revoked = ProviderAuthorization.Create(
            ProviderRegistry.CanonicalJson,
            ProviderAuthorizationState.PermissionGranted,
            canonical.Scopes,
            revokedAtUtc: Now);
        var expired = ProviderAuthorization.Create(
            ProviderRegistry.CanonicalJson,
            ProviderAuthorizationState.PermissionGranted,
            canonical.Scopes,
            expiresAtUtc: Now.AddDays(-1));

        Assert.Equal(
            ProviderAuthorizationState.PermissionRevoked,
            revoked.EffectiveState(Now));
        Assert.Equal(
            ProviderAuthorizationState.PermissionExpired,
            expired.EffectiveState(Now));
        Assert.False(revoked.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
        Assert.False(expired.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
    }

    [Fact]
    public void ExpiredOnlyGrant_DoesNotDisplayPermissionGranted()
    {
        var provider = ProviderRegistry.Get(ProviderRegistry.CanonicalJson);
        var expired = WithGrantedScopes(
            ProviderRegistry.CanonicalJson,
            GrantedScope(
                ProviderPermissionScope.CanonicalTrainingImport,
                decidedAtUtc: Now.AddDays(-3),
                expiresAtUtc: Now.AddDays(-1)));

        var vm = Status(provider, expired);

        Assert.Equal(
            ProviderAuthorizationState.PermissionExpired,
            vm.AuthorizationState);
        Assert.DoesNotContain(
            "granted",
            vm.AuthorizationStateText,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "expired",
            vm.AuthorizationStateText,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.CanImportCanonical);
        Assert.Equal("none", vm.AuthorizedScopesText);
        Assert.Contains("canonical training import", vm.ExpiredScopesText);
    }

    [Fact]
    public void RevokedOnlyGrant_DoesNotDisplayPermissionGranted()
    {
        var provider = ProviderRegistry.Get(ProviderRegistry.CanonicalJson);
        var granted = WithGrantedScopes(
            ProviderRegistry.CanonicalJson,
            GrantedScope(ProviderPermissionScope.CanonicalTrainingImport));
        var revoked = ProviderAuthorizationPolicy.Transition(
            granted,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRevoked,
            Now,
            "Synthetic revocation test.");

        var vm = Status(provider, revoked);

        Assert.Equal(
            ProviderAuthorizationState.PermissionRevoked,
            vm.AuthorizationState);
        Assert.DoesNotContain(
            "granted",
            vm.AuthorizationStateText,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.CanImportCanonical);
        Assert.Equal("none", vm.AuthorizedScopesText);
        Assert.Contains("canonical training import", vm.RevokedScopesText);
    }

    [Fact]
    public void UiForAnotherProvidersGrant_ReportsUnavailable()
    {
        var provider = ProviderRegistry.Get(ProviderRegistry.CanonicalJson);
        var aimlabsGrant = GrantAllScopes(
            ProviderAuthorizationRegistry.Get(ProviderRegistry.Aimlabs));

        var vm = Status(provider, aimlabsGrant);

        Assert.Equal(
            ProviderAuthorizationState.NotEstablished,
            vm.AuthorizationState);
        Assert.False(vm.IsAuthorizationAvailable);
        Assert.Contains("unavailable", vm.AuthorizationStateText);
        Assert.DoesNotContain(
            "granted",
            vm.AuthorizationStateText,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.CanImportCanonical);
        Assert.Contains("not permitted", vm.ImportPermissionText);
        Assert.Equal("none", vm.AuthorizedScopesText);
    }

    [Fact]
    public void NullAuthorizationSnapshot_ShowsUnavailableAndNoPermission()
    {
        var provider = ProviderRegistry.Get(ProviderRegistry.CanonicalJson);

        var vm = ProviderStatusViewModel.FromSnapshot(
            new ProviderStatusSnapshot
            {
                Provider = provider,
                Health = ProviderHealth.NotConnected,
                Detail =
                    "Working code exists but canonical import is not authorized.",
                Authorization = null
            });

        Assert.False(vm.IsAuthorizationAvailable);
        Assert.Null(vm.Authorization);
        Assert.Equal("Authorization: unavailable", vm.AuthorizationStateText);
        Assert.DoesNotContain(
            "granted",
            vm.AuthorizationStateText,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.CanImportCanonical);
        Assert.Contains("not permitted", vm.ImportPermissionText);
        Assert.Equal("none", vm.AuthorizedScopesText);
        Assert.Equal("none", vm.ExpiredScopesText);
        Assert.Equal("none", vm.RevokedScopesText);
    }

    [Fact]
    public async Task HealthStoreFailure_IsUnavailableAndUiShowsNoGrant()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "uam-authorization-health-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var health = new ProviderHealthService(
                new TrainingStoreFactory(Path.Combine(directory, "uam.db")),
                new ThrowingAuthorizationStore());

            var statuses = await health.GetStatusesAsync();
            var canonical = statuses.Single(x =>
                x.Provider.Id == ProviderRegistry.CanonicalJson);

            Assert.Equal(ProviderHealth.Unavailable, canonical.Health);
            Assert.Null(canonical.Authorization);
            Assert.Contains(
                "could not be loaded",
                canonical.Detail,
                StringComparison.OrdinalIgnoreCase);

            var vm = ProviderStatusViewModel.FromSnapshot(canonical);

            Assert.False(vm.IsAuthorizationAvailable);
            Assert.Contains("unavailable", vm.AuthorizationStateText);
            Assert.False(vm.CanImportCanonical);
            Assert.Contains("not permitted", vm.ImportPermissionText);
            Assert.Equal("none", vm.AuthorizedScopesText);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task HealthIdentityMismatch_IsUnavailableAndUiShowsNoGrant()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "uam-authorization-health-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var aimlabsGrant = GrantAllScopes(
                ProviderAuthorizationRegistry.Get(ProviderRegistry.Aimlabs));
            var health = new ProviderHealthService(
                new TrainingStoreFactory(Path.Combine(directory, "uam.db")),
                new MisroutedAuthorizationStore(aimlabsGrant));

            var statuses = await health.GetStatusesAsync();
            var canonical = statuses.Single(x =>
                x.Provider.Id == ProviderRegistry.CanonicalJson);

            Assert.Equal(ProviderHealth.Unavailable, canonical.Health);
            Assert.Null(canonical.Authorization);
            Assert.Contains(
                "does not belong",
                canonical.Detail,
                StringComparison.OrdinalIgnoreCase);

            var vm = ProviderStatusViewModel.FromSnapshot(canonical);

            Assert.False(vm.IsAuthorizationAvailable);
            Assert.Contains("unavailable", vm.AuthorizationStateText);
            Assert.False(vm.CanImportCanonical);
            Assert.Contains("not permitted", vm.ImportPermissionText);
            Assert.Equal("none", vm.AuthorizedScopesText);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void ForeignProviderRecord_IsRejectedByEveryPublicPolicyEntryPoint()
    {
        var aimlabsGrant = GrantAllScopes(
            ProviderAuthorizationRegistry.Get(ProviderRegistry.Aimlabs));

        Assert.False(ProviderAuthorizationPolicy.IsAuthorized(
            ProviderRegistry.CanonicalJson,
            aimlabsGrant,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
        Assert.Equal(
            ProviderAuthorizationState.NotEstablished,
            ProviderAuthorizationPolicy.EffectiveState(
                ProviderRegistry.CanonicalJson,
                aimlabsGrant,
                Now));

        // Every public policy entry point that accepts a record must also
        // require the provider identity it belongs to.
        var recordMethods = typeof(ProviderAuthorizationPolicy)
            .GetMethods(System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.Static)
            .Where(method => method.Name is "IsAuthorized" or "EffectiveState")
            .ToList();

        Assert.NotEmpty(recordMethods);
        Assert.All(recordMethods, method =>
        {
            Assert.Contains(
                method.GetParameters(),
                parameter => parameter.Name == "providerId");
            Assert.Contains(
                method.GetParameters(),
                parameter => parameter.ParameterType ==
                    typeof(ProviderAuthorization));
        });
    }

    [Fact]
    public void MixedActiveAndExpiredScopes_ShowBothAccurately()
    {
        var provider = ProviderRegistry.Get(ProviderRegistry.CanonicalJson);
        var mixed = WithGrantedScopes(
            ProviderRegistry.CanonicalJson,
            GrantedScope(ProviderPermissionScope.LocalResearchStorage),
            GrantedScope(
                ProviderPermissionScope.CanonicalTrainingImport,
                decidedAtUtc: Now.AddDays(-3),
                expiresAtUtc: Now.AddDays(-1)));

        var vm = Status(provider, mixed);

        Assert.Equal(
            ProviderAuthorizationState.PermissionGranted,
            vm.AuthorizationState);
        Assert.Contains("local research storage", vm.AuthorizedScopesText);
        Assert.DoesNotContain(
            "canonical training import",
            vm.AuthorizedScopesText);
        Assert.Contains("canonical training import", vm.ExpiredScopesText);
        Assert.Equal("none", vm.RevokedScopesText);
        Assert.False(vm.CanImportCanonical);
        Assert.True(vm.CanStoreResearchLocally);
    }

    [Theory]
    [InlineData(
        ProviderAuthorizationState.NotEstablished,
        ProviderAuthorizationState.PermissionGranted)]
    [InlineData(
        ProviderAuthorizationState.PermissionDenied,
        ProviderAuthorizationState.PermissionGranted)]
    [InlineData(
        ProviderAuthorizationState.PermissionGranted,
        ProviderAuthorizationState.PermissionRequested)]
    [InlineData(
        ProviderAuthorizationState.PermissionRevoked,
        ProviderAuthorizationState.PermissionGranted)]
    [InlineData(
        ProviderAuthorizationState.PermissionExpired,
        ProviderAuthorizationState.PermissionGranted)]
    public void InvalidStateTransitions_AreRejected(
        ProviderAuthorizationState from,
        ProviderAuthorizationState to)
    {
        Assert.Throws<InvalidProviderAuthorizationTransitionException>(
            () => ProviderAuthorizationPolicy.ValidateTransition(from, to));
    }

    [Fact]
    public void GrantingAScope_RequiresEvidenceAndIsAudited()
    {
        var aimlabs = ProviderAuthorizationRegistry.Get(ProviderRegistry.Aimlabs);

        Assert.Throws<InvalidProviderAuthorizationTransitionException>(
            () => ProviderAuthorizationPolicy.Transition(
                aimlabs,
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionGranted,
                Now,
                "No evidence supplied."));

        var granted = ProviderAuthorizationPolicy.Transition(
            aimlabs,
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionGranted,
            Now,
            "Synthetic evidence for test.",
            evidenceReference: "synthetic-test-evidence",
            reviewDueAtUtc: Now.AddMonths(6));

        var audit = Assert.Single(granted.Audit);
        Assert.Equal(ProviderRegistry.Aimlabs, audit.ProviderId);
        Assert.Equal(
            ProviderPermissionScope.CanonicalTrainingImport,
            audit.Scope);
        Assert.Equal(
            ProviderAuthorizationState.PermissionRequested,
            audit.FromState);
        Assert.Equal(
            ProviderAuthorizationState.PermissionGranted,
            audit.ToState);
        Assert.Equal("synthetic-test-evidence", audit.EvidenceReference);
        Assert.Equal(
            "synthetic-test-evidence",
            granted.EvidenceFor(
                ProviderPermissionScope.CanonicalTrainingImport));
        Assert.True(
            ((IList<ProviderAuthorizationAuditEntry>)granted.Audit).IsReadOnly);
    }

    [Fact]
    public void EveryProvider_HasItsOwnExplicitAuthorizationRecord()
    {
        var ids = ProviderAuthorizationRegistry.All
            .Select(x => x.ProviderId)
            .ToList();

        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (var provider in ProviderRegistry.All)
        {
            var authorization = ProviderAuthorizationRegistry.Find(provider.Id);
            Assert.NotNull(authorization);
            Assert.Equal(
                provider.Id,
                authorization!.ProviderId,
                ignoreCase: true);
            Assert.True(ProviderAuthorizationPolicy.IsSameProvider(
                provider.Id,
                authorization.ProviderId));
        }
    }

    [Fact]
    public void IntegrationsView_ShowsIndependentStatesAndScopes()
    {
        var vm = new IntegrationsViewModel(
            labService: null,
            healthService: null,
            attemptService: new StubStudySessionAttemptService());

        var aimlabs = vm.Registry.Single(x =>
            x.Id == ProviderRegistry.Aimlabs);
        var kovaaks = vm.Registry.Single(x =>
            x.Id == ProviderRegistry.KovaaKs);
        var lab = vm.Registry.Single(x =>
            x.Id == ProviderRegistry.UamLab);

        Assert.Contains("permission requested", aimlabs.AuthorizationStateText);
        Assert.False(aimlabs.CanImportCanonical);
        Assert.Equal("none", aimlabs.AuthorizedScopesText);
        Assert.NotEqual("none", aimlabs.PendingScopesText);
        Assert.Equal("none", aimlabs.ExpiredScopesText);
        Assert.Contains("not permitted", aimlabs.ImportPermissionText);

        Assert.Contains("not established", kovaaks.AuthorizationStateText);
        Assert.False(kovaaks.CanImportCanonical);
        Assert.Equal("none", kovaaks.AuthorizedScopesText);

        Assert.True(lab.CanImportCanonical);
        Assert.Contains("canonical training import", lab.AuthorizedScopesText);
        Assert.False(lab.CanRedistribute);
    }

    [Fact]
    public async Task PilotData_IsStillRefusedBeforeTheAuthorizationCheck()
    {
        using var fixture = new ImportFixture(
            new StubAuthorizationStore(
                ProviderAuthorizationRegistry.Get(
                    ProviderRegistry.CanonicalJson)));

        var document = Document("pilot-session") with { IsPilot = true };

        var exception = await Assert.ThrowsAsync<PilotDataImportException>(
            () => fixture.Import(document));

        Assert.Contains("pilot", exception.Message, StringComparison.OrdinalIgnoreCase);
        await fixture.AssertStoreEmpty();
    }

    private static ProviderScopeAuthorization GrantedScope(
        ProviderPermissionScope scope,
        string evidence = "synthetic-test-evidence",
        DateTime? decidedAtUtc = null,
        DateTime? expiresAtUtc = null)
    {
        return ProviderScopeAuthorization.Create(
            scope,
            ProviderAuthorizationState.PermissionGranted,
            evidence,
            decidedAtUtc: decidedAtUtc ?? Now,
            expiresAtUtc: expiresAtUtc);
    }

    private static ProviderAuthorization WithGrantedScopes(
        string providerId,
        params ProviderScopeAuthorization[] scopes)
    {
        var dictionary = scopes.ToDictionary(x => x.Scope);

        return ProviderAuthorization.Create(
            providerId,
            ProviderAuthorizationPolicy.Summarize(dictionary, Now),
            dictionary);
    }

    private static ProviderStatusViewModel Status(
        ProviderDefinition provider,
        ProviderAuthorization authorization)
    {
        return new ProviderStatusViewModel(
            provider,
            ProviderHealth.Ready,
            provider.Description,
            authorization);
    }

    private static ProviderAuthorization GrantAllScopes(
        ProviderAuthorization authorization)
    {
        var current = authorization;

        foreach (var scope in Enum.GetValues<ProviderPermissionScope>())
        {
            current = ProviderAuthorizationPolicy.Transition(
                current,
                scope,
                ProviderAuthorizationState.PermissionGranted,
                Now,
                "Synthetic test evidence.",
                evidenceReference: "synthetic-test-evidence");
        }

        return current;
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

    private sealed class StubAuthorizationStore : IProviderAuthorizationStore
    {
        private readonly IReadOnlyList<ProviderAuthorization> _items;

        public StubAuthorizationStore(params ProviderAuthorization[] items)
        {
            _items = items;
        }

        public IReadOnlyList<ProviderAuthorization> All => _items;

        public ProviderAuthorization? Find(string? providerId)
        {
            if (!ProviderAuthorizationPolicy.IsValidProviderId(providerId))
            {
                return null;
            }

            return _items.FirstOrDefault(x => string.Equals(
                x.ProviderId,
                providerId,
                StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Returns one provider's record whatever id is requested, which is how a
    /// broken or hostile store could cross the provider boundary.
    /// </summary>
    private sealed class MisroutedAuthorizationStore :
        IProviderAuthorizationStore
    {
        private readonly ProviderAuthorization _record;

        public MisroutedAuthorizationStore(ProviderAuthorization record)
        {
            _record = record;
        }

        public IReadOnlyList<ProviderAuthorization> All => [_record];

        public ProviderAuthorization? Find(string? providerId) => _record;
    }

    private sealed class ThrowingAuthorizationStore : IProviderAuthorizationStore
    {
        public IReadOnlyList<ProviderAuthorization> All =>
            throw new InvalidOperationException("Authorization store offline.");

        public ProviderAuthorization? Find(string? providerId) =>
            throw new InvalidOperationException("Authorization store offline.");
    }

    private sealed class ImportFixture : IDisposable
    {
        private readonly string _directory;
        private readonly string _databasePath;
        private readonly ImportService _importService;

        public ImportFixture(IProviderAuthorizationStore authorizationStore)
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "uam-authorization-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            _databasePath = Path.Combine(_directory, "uam.db");

            _importService = new ImportService(
                new TrainingStoreFactory(_databasePath),
                authorizationStore);
        }

        public Task<ImportResult> Import(TrainingDocument document)
        {
            var json = TrainingDocumentJson.Serialize(document);
            return _importService.ImportContentAsync(json);
        }

        public async Task AssertStoreEmpty()
        {
            await using var store = new TrainingStore(_databasePath);
            await store.InitializeAsync();

            Assert.Empty(await store.GetSessionsAsync());
            Assert.Empty(await store.GetImportRecordsAsync());
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
