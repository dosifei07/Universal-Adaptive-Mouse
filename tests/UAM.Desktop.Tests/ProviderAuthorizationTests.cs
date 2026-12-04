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
            authorization,
            ProviderPermissionScope.CanonicalTrainingImport,
            Now));
        Assert.Equal(
            ProviderAuthorizationState.NotEstablished,
            ProviderAuthorizationPolicy.EffectiveState(authorization, Now));
    }

    [Fact]
    public async Task MissingAuthorization_BlocksCanonicalImport()
    {
        using var fixture = new ImportFixture(_ => null);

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
    public async Task RevokedAuthorization_BlocksFutureImports()
    {
        var revoked = ProviderAuthorizationPolicy.Transition(
            ProviderAuthorizationRegistry.Get(ProviderRegistry.CanonicalJson),
            ProviderPermissionScope.CanonicalTrainingImport,
            ProviderAuthorizationState.PermissionRevoked,
            Now,
            "Synthetic revocation test.");

        using var fixture = new ImportFixture(
            _ => revoked);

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
        var canonical = ProviderAuthorizationRegistry.Get(
            ProviderRegistry.CanonicalJson);
        var scopes = new Dictionary<
            ProviderPermissionScope,
            ProviderScopeAuthorization>(canonical.Scopes)
        {
            [ProviderPermissionScope.CanonicalTrainingImport] =
                canonical.Scope(ProviderPermissionScope.CanonicalTrainingImport)
                    with
                {
                    ExpiresAtUtc = DateTime.UtcNow.AddDays(-1)
                }
        };
        var expired = canonical with { Scopes = scopes };

        Assert.Equal(
            ProviderAuthorizationState.PermissionExpired,
            expired.ScopeState(
                ProviderPermissionScope.CanonicalTrainingImport,
                DateTime.UtcNow));
        Assert.False(expired.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport,
            DateTime.UtcNow));

        using var fixture = new ImportFixture(_ => expired);

        var exception = await Assert.ThrowsAsync<ProviderNotAuthorizedException>(
            () => fixture.Import(Document("expired-authorization")));

        Assert.Equal(
            ProviderAuthorizationState.PermissionExpired,
            exception.State);
        await fixture.AssertStoreEmpty();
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
        }
    }

    [Fact]
    public void IntegrationsView_ShowsIndependentStatesAndScopes()
    {
        var vm = new IntegrationsViewModel();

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
        Assert.Contains("not permitted", aimlabs.ImportPermissionText);

        Assert.Contains("not established", kovaaks.AuthorizationStateText);
        Assert.False(kovaaks.CanImportCanonical);

        Assert.True(lab.CanImportCanonical);
        Assert.Contains("canonical training import", lab.AuthorizedScopesText);
        Assert.False(lab.CanRedistribute);
    }

    [Fact]
    public async Task PilotData_IsStillRefusedBeforeTheAuthorizationCheck()
    {
        using var fixture = new ImportFixture(
            _ => ProviderAuthorizationRegistry.Get(ProviderRegistry.CanonicalJson));

        var document = Document("pilot-session") with { IsPilot = true };

        var exception = await Assert.ThrowsAsync<PilotDataImportException>(
            () => fixture.Import(document));

        Assert.Contains("pilot", exception.Message, StringComparison.OrdinalIgnoreCase);
        await fixture.AssertStoreEmpty();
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

    private sealed class ImportFixture : IDisposable
    {
        private readonly string _directory;
        private readonly string _databasePath;
        private readonly ImportService _importService;

        public ImportFixture(
            Func<string, ProviderAuthorization?> authorizationSource)
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "uam-authorization-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            _databasePath = Path.Combine(_directory, "uam.db");

            _importService = new ImportService(
                new TrainingStoreFactory(_databasePath),
                authorizationSource);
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
