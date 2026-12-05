using UAM.Application;
using UAM.Core.Models;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Presentation of one registry entry plus its honest health. Names, terms and
/// capability flags all come from <see cref="ProviderRegistry"/>; this wrapper
/// adds display text only.
/// </summary>
public sealed class ProviderStatusViewModel
{
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Creates the presentation from an already-resolved authorization record.
    /// A null record stays null: this type never reloads a baseline grant on
    /// behalf of a caller that supplied no record. Use <see cref="FromDefinition"/>,
    /// which performs the intentional baseline lookup, when that is wanted.
    /// </summary>
    public ProviderStatusViewModel(
        ProviderDefinition provider,
        ProviderHealth health,
        string detail,
        ProviderAuthorization? authorization = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(provider);

        Provider = provider;
        Health = health;
        Detail = detail;
        Authorization = authorization;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public ProviderDefinition Provider { get; }

    public ProviderHealth Health { get; }

    public string Detail { get; }

    public ProviderAuthorization? Authorization { get; }

    public string Id => Provider.Id;

    public string Name => Provider.Name;

    public string Description => Provider.Description;

    public string TermsNote => Provider.TermsNote;

    public bool IsAvailable => Provider.Maturity == ProviderMaturity.Available;

    public bool CanIntegrate => Provider.CanIntegrate;

    /// <summary>
    /// True only when a usable record for this provider was supplied. Absent
    /// and foreign records both report false, so no permission is displayed.
    /// </summary>
    public bool IsAuthorizationAvailable => EffectiveAuthorization is not null;

    public ProviderAuthorizationState AuthorizationState =>
        ProviderAuthorizationPolicy.EffectiveState(
            Id,
            EffectiveAuthorization,
            _timeProvider.GetUtcNow().UtcDateTime);

    public string AuthorizationStateText => !IsAuthorizationAvailable
        ? "Authorization: unavailable"
        : AuthorizationState switch
        {
            ProviderAuthorizationState.NotEstablished =>
                "Authorization: not established",
            ProviderAuthorizationState.PermissionRequested =>
                "Authorization: permission requested",
            ProviderAuthorizationState.PermissionGranted =>
                "Authorization: permission granted",
            ProviderAuthorizationState.PermissionDenied =>
                "Authorization: permission denied",
            ProviderAuthorizationState.PermissionRevoked =>
                "Authorization: revoked",
            ProviderAuthorizationState.PermissionExpired =>
                "Authorization: expired",
            _ => $"Authorization: {AuthorizationState}"
        };

    public string AuthorizedScopesText =>
        FormatScopes(EffectiveAuthorization?.AuthorizedScopes(
            _timeProvider.GetUtcNow().UtcDateTime));

    public string PendingScopesText =>
        FormatScopes(EffectiveAuthorization?.PendingScopes(
            _timeProvider.GetUtcNow().UtcDateTime));

    /// <summary>
    /// Scopes whose grant has passed its expiry. Shown separately so a mixed
    /// active/expired record never hides the scopes that are no longer live.
    /// </summary>
    public string ExpiredScopesText =>
        FormatScopes(EffectiveAuthorization?.ExpiredScopes(
            _timeProvider.GetUtcNow().UtcDateTime));

    /// <summary>Scopes whose grant was withdrawn.</summary>
    public string RevokedScopesText =>
        FormatScopes(EffectiveAuthorization?.RevokedScopes(
            _timeProvider.GetUtcNow().UtcDateTime));

    public string AuthorizationEvidenceText =>
        FormatEvidence(EffectiveAuthorization);

    public string ReviewDueText
    {
        get
        {
            if (EffectiveAuthorization is null)
            {
                return "Review due: not recorded";
            }

            var dates = Enum.GetValues<ProviderPermissionScope>()
                .Select(scope => EffectiveAuthorization.Scope(scope).ReviewDueAtUtc)
                .Append(EffectiveAuthorization.ReviewDueAtUtc)
                .Where(x => x is not null)
                .Select(x => x!.Value)
                .ToList();

            return dates.Count == 0
                ? "Review due: not recorded"
                : $"Review due: {dates.Min():yyyy-MM-dd}";
        }
    }

    public bool CanCollectResearch => IsAuthorized(
        ProviderPermissionScope.ResearchCollection);

    public bool CanExtractAutomatically => IsAuthorized(
        ProviderPermissionScope.AutomatedExtraction);

    public bool CanStoreResearchLocally => IsAuthorized(
        ProviderPermissionScope.LocalResearchStorage);

    public bool CanImportCanonical => IsAuthorized(
        ProviderPermissionScope.CanonicalTrainingImport);

    public bool CanRedistribute => IsAuthorized(
        ProviderPermissionScope.Redistribution);

    public string ImportPermissionText => CanImportCanonical
        ? "Canonical training import: permitted"
        : "Canonical training import: not permitted";

    public string ResearchCollectionPermissionText => CanCollectResearch
        ? "Research collection: permitted"
        : "Research collection: not permitted";

    public bool IsConnected => Health == ProviderHealth.Connected;

    public bool IsBlocked => Health == ProviderHealth.Blocked;

    public bool IsResearch => Provider.Maturity == ProviderMaturity.Research;

    public string MaturityText => Provider.Maturity switch
    {
        ProviderMaturity.Available => "Available",
        ProviderMaturity.Research => "Research only — not connected",
        ProviderMaturity.Planned => "Planned",
        _ => Provider.Maturity.ToString()
    };

    public string TermsText => Provider.Terms switch
    {
        TermsPosition.Permitted => "Terms: permitted",
        TermsPosition.PermissionRequested => "Terms: permission requested",
        TermsPosition.NotEstablished => "Terms: not established",
        TermsPosition.NotPermitted => "Terms: not permitted — no integration",
        _ => Provider.Terms.ToString()
    };

    public string HealthText => Health switch
    {
        ProviderHealth.Connected => "Connected",
        ProviderHealth.Ready => "Ready",
        ProviderHealth.NotConnected => "Not connected",
        ProviderHealth.Unavailable => "Unavailable",
        ProviderHealth.Blocked => "Blocked by terms",
        _ => Health.ToString()
    };

    public string Summary => $"{Name} · {HealthText} · {TermsText}";

    public static ProviderStatusViewModel FromDefinition(
        ProviderDefinition provider,
        IProviderAuthorizationStore? authorizationStore = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(provider);

        var store = authorizationStore ??
            CodeDefinedProviderAuthorizationStore.Instance;
        ProviderAuthorization? authorization;

        try
        {
            authorization = store.Find(provider.Id);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException)
        {
            // The page reports an unavailable authorization instead of loading
            // a baseline grant after a store failure.
            authorization = null;
        }

        var clock = timeProvider ?? TimeProvider.System;
        var canImport = ProviderAuthorizationPolicy.IsAuthorized(
            provider.Id,
            authorization,
            ProviderPermissionScope.CanonicalTrainingImport,
            clock.GetUtcNow().UtcDateTime);

        var health = provider.Terms == TermsPosition.NotPermitted
            ? ProviderHealth.Blocked
            : provider.Terms == TermsPosition.NotEstablished
                ? ProviderHealth.NotConnected
                : provider.Maturity == ProviderMaturity.Available
                    ? canImport
                        ? ProviderHealth.Ready
                        : ProviderHealth.NotConnected
                    : ProviderHealth.NotConnected;

        return new ProviderStatusViewModel(
            provider,
            health,
            provider.Description,
            authorization,
            clock);
    }

    public static ProviderStatusViewModel FromSnapshot(ProviderStatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new ProviderStatusViewModel(
            snapshot.Provider,
            snapshot.Health,
            snapshot.Detail,
            snapshot.Authorization);
    }

    /// <summary>
    /// The record only when it belongs to this provider. A record for another
    /// provider is treated as no record at all; it never authorizes this one
    /// and never falls back to a static grant.
    /// </summary>
    private ProviderAuthorization? EffectiveAuthorization =>
        Authorization is not null &&
        ProviderAuthorizationPolicy.IsSameProvider(Id, Authorization.ProviderId)
            ? Authorization
            : null;

    private bool IsAuthorized(ProviderPermissionScope scope)
    {
        return ProviderAuthorizationPolicy.IsAuthorized(
            Id,
            EffectiveAuthorization,
            scope,
            _timeProvider.GetUtcNow().UtcDateTime);
    }

    private static string FormatScopes(
        IReadOnlyList<ProviderPermissionScope>? scopes)
    {
        if (scopes is null || scopes.Count == 0)
        {
            return "none";
        }

        return string.Join(", ", scopes.Select(ScopeLabel));
    }

    private static string FormatEvidence(ProviderAuthorization? authorization)
    {
        if (authorization is null)
        {
            return "Evidence: not recorded";
        }

        var evidence = Enum.GetValues<ProviderPermissionScope>()
            .Select(authorization.EvidenceFor)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return evidence.Count == 0
            ? "Evidence: not recorded"
            : "Evidence: " + string.Join("; ", evidence);
    }

    private static string ScopeLabel(ProviderPermissionScope scope)
    {
        return scope switch
        {
            ProviderPermissionScope.ResearchCollection => "research collection",
            ProviderPermissionScope.AutomatedExtraction =>
                "automated extraction",
            ProviderPermissionScope.LocalResearchStorage =>
                "local research storage",
            ProviderPermissionScope.CanonicalTrainingImport =>
                "canonical training import",
            ProviderPermissionScope.Redistribution => "redistribution",
            _ => scope.ToString()
        };
    }
}
