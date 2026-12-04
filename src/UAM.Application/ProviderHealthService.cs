using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// Honest integration health. "Connected" means UAM has actually stored data
/// from that provider; "Ready" means working code exists but no data has
/// arrived yet. Nothing is ever marked connected merely because it is planned.
/// </summary>
public enum ProviderHealth
{
    /// <summary>Working code is present; no data imported yet.</summary>
    Ready,

    /// <summary>Working code is present and data has been imported.</summary>
    Connected,

    /// <summary>Research or planned; no integration is shipped.</summary>
    NotConnected,

    /// <summary>The provider exists but cannot be reached or read.</summary>
    Unavailable,

    /// <summary>Terms do not permit integration; no code exists.</summary>
    Blocked
}

public sealed record ProviderStatusSnapshot
{
    public required ProviderDefinition Provider { get; init; }

    public required ProviderHealth Health { get; init; }

    public required string Detail { get; init; }

    /// <summary>
    /// The provider's own authorization record. Null means no record exists,
    /// which callers must treat as unauthorized rather than inheriting one.
    /// </summary>
    public ProviderAuthorization? Authorization { get; init; }
}

public interface IProviderHealthService
{
    Task<IReadOnlyList<ProviderStatusSnapshot>> GetStatusesAsync(
        CancellationToken cancellationToken = default);
}

public sealed class ProviderHealthService : IProviderHealthService
{
    private readonly TrainingStoreFactory _storeFactory;
    private readonly IProviderAuthorizationStore _authorizations;

    public ProviderHealthService(
        TrainingStoreFactory storeFactory,
        IProviderAuthorizationStore? authorizationStore = null)
    {
        _storeFactory = storeFactory
            ?? throw new ArgumentNullException(nameof(storeFactory));
        _authorizations = authorizationStore ??
            CodeDefinedProviderAuthorizationStore.Instance;
    }

    public async Task<IReadOnlyList<ProviderStatusSnapshot>> GetStatusesAsync(
        CancellationToken cancellationToken = default)
    {
        await using var store = await _storeFactory.CreateAsync(cancellationToken);
        var imports = await store.GetImportRecordsAsync(
            cancellationToken: cancellationToken);

        var importedProviders = imports
            .Select(x => x.Provider)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var now = DateTime.UtcNow;

        return ProviderRegistry.All
            .Select(provider => Describe(
                provider,
                importedProviders.Contains(provider.Id),
                FindAuthorization(provider),
                now))
            .ToList();
    }

    private static ProviderStatusSnapshot Describe(
        ProviderDefinition provider,
        bool hasImportedData,
        ProviderAuthorization? authorization,
        DateTime utcNow)
    {
        if (provider.Terms == TermsPosition.NotPermitted)
        {
            return new ProviderStatusSnapshot
            {
                Provider = provider,
                Health = ProviderHealth.Blocked,
                Detail = provider.TermsNote,
                Authorization = authorization
            };
        }

        if (provider.Terms == TermsPosition.NotEstablished)
        {
            return new ProviderStatusSnapshot
            {
                Provider = provider,
                Health = ProviderHealth.NotConnected,
                Detail =
                    "Authorization not established; no import or collection " +
                    "is permitted. This is not a denial.",
                Authorization = authorization
            };
        }

        if (provider.Maturity != ProviderMaturity.Available)
        {
            return new ProviderStatusSnapshot
            {
                Provider = provider,
                Health = ProviderHealth.NotConnected,
                Detail = provider.Description,
                Authorization = authorization
            };
        }

        var canImport = ProviderAuthorizationPolicy.IsAuthorized(
            provider.Id,
            authorization,
            ProviderPermissionScope.CanonicalTrainingImport,
            utcNow);

        return new ProviderStatusSnapshot
        {
            Provider = provider,
            Health = hasImportedData
                ? ProviderHealth.Connected
                : canImport
                    ? ProviderHealth.Ready
                    : ProviderHealth.NotConnected,
            Detail = hasImportedData
                ? "Data from this provider has been imported."
                : canImport
                    ? provider.Description
                    : "Working code exists but canonical import is not " +
                      "authorized.",
            Authorization = authorization
        };
    }

    /// <summary>
    /// A failed load or a record belonging to another provider means this
    /// provider has no authorization; health never assumes a grant.
    /// </summary>
    private ProviderAuthorization? FindAuthorization(
        ProviderDefinition provider)
    {
        try
        {
            var authorization = _authorizations.Find(provider.Id);

            return authorization is not null &&
                   ProviderAuthorizationPolicy.IsSameProvider(
                       provider.Id,
                       authorization.ProviderId)
                ? authorization
                : null;
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException)
        {
            return null;
        }
    }
}
