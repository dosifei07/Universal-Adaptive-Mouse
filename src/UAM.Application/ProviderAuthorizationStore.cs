using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// The single read path for provider authorization. Import, provider health
/// and the Integrations page all resolve records through this store so they
/// can never disagree about what is authorized.
///
/// This task deliberately does not persist authorization changes. The
/// implementation below exposes the code-defined baseline records and is
/// read-only: it exposes no grant, approval or revocation operation. See
/// docs/provider-authorization.md for the lifecycle classification.
/// </summary>
public interface IProviderAuthorizationStore
{
    /// <summary>
    /// All known authorization records as a read-only list. The code-defined
    /// implementation returns the registry's own read-only list; an
    /// implementation backed by persistence must return a read-only snapshot
    /// rather than expose mutable storage.
    /// </summary>
    IReadOnlyList<ProviderAuthorization> All { get; }

    /// <summary>
    /// The record for exactly this provider id (OrdinalIgnoreCase), or null
    /// when the provider has no record. Callers must treat null as
    /// unauthorized and must not fall back to another record.
    /// </summary>
    ProviderAuthorization? Find(string? providerId);
}

/// <summary>
/// The code-defined authorization baseline. Records come from
/// <see cref="ProviderAuthorizationRegistry"/>; there is no operational
/// approval or revocation path and no fallback to static grants after a
/// failure, because a failure to load is a failure to authorize.
/// </summary>
public sealed class CodeDefinedProviderAuthorizationStore :
    IProviderAuthorizationStore
{
    public static CodeDefinedProviderAuthorizationStore Instance { get; } =
        new();

    public IReadOnlyList<ProviderAuthorization> All =>
        ProviderAuthorizationRegistry.All;

    public ProviderAuthorization? Find(string? providerId)
    {
        return ProviderAuthorizationRegistry.Find(providerId);
    }
}
