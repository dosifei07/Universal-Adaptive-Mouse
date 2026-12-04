using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;

namespace UAM.Core.Models;

/// <summary>
/// Independent authorization state for one provider. These states describe a
/// provider's documented position; they are not participant consent and they
/// are never inferred from another provider.
/// </summary>
public enum ProviderAuthorizationState
{
    /// <summary>
    /// No authorization has been established. This is not a denial and not a
    /// request; it only means the review has not produced a recorded decision.
    /// </summary>
    NotEstablished,

    /// <summary>Permission has been requested or the terms remain ambiguous.</summary>
    PermissionRequested,

    /// <summary>Documented permission exists for the recorded scopes.</summary>
    PermissionGranted,

    /// <summary>Permission was explicitly refused.</summary>
    PermissionDenied,

    /// <summary>A previous grant was withdrawn.</summary>
    PermissionRevoked,

    /// <summary>A previous grant passed its expiry without renewal.</summary>
    PermissionExpired
}

/// <summary>
/// A permission scope is deliberately separate from every other scope. Being
/// allowed to collect research data does not imply storage, extraction,
/// canonical import or redistribution rights.
/// </summary>
public enum ProviderPermissionScope
{
    /// <summary>Collecting raw research data from the provider.</summary>
    ResearchCollection,

    /// <summary>Automated extraction from files or telemetry the provider emits.</summary>
    AutomatedExtraction,

    /// <summary>Keeping research data in local research storage.</summary>
    LocalResearchStorage,

    /// <summary>Importing observations into UAM's canonical training store.</summary>
    CanonicalTrainingImport,

    /// <summary>Sharing, publishing or otherwise redistributing the data.</summary>
    Redistribution
}

/// <summary>
/// A single authorization record for a provider scope. Instances can only be
/// produced by the validated factories below: there is no public constructor
/// and no public initializer, so a granted record can never exist without a
/// visible evidence reference.
/// </summary>
public sealed record ProviderScopeAuthorization
{
    private ProviderScopeAuthorization()
    {
    }

    public ProviderPermissionScope Scope { get; private init; }

    public ProviderAuthorizationState State { get; private init; }

    /// <summary>Terms page, permission letter, ticket or other evidence.</summary>
    public string? EvidenceReference { get; private init; }

    public DateTime? RequestedAtUtc { get; private init; }

    public DateTime? DecidedAtUtc { get; private init; }

    public DateTime? ReviewDueAtUtc { get; private init; }

    public DateTime? ExpiresAtUtc { get; private init; }

    public DateTime? RevokedAtUtc { get; private init; }

    public string? Note { get; private init; }

    /// <summary>
    /// Creates and validates one scope record. A <see
    /// cref="ProviderAuthorizationState.PermissionGranted"/> record requires a
    /// visible evidence reference and, when an expiry is supplied, an
    /// expiry strictly after its decision time. Dates must be explicit UTC or
    /// local values; ambiguous (unspecified-kind) and sentinel dates are
    /// rejected.
    /// </summary>
    public static ProviderScopeAuthorization Create(
        ProviderPermissionScope scope,
        ProviderAuthorizationState state,
        string? evidenceReference = null,
        DateTime? requestedAtUtc = null,
        DateTime? decidedAtUtc = null,
        DateTime? reviewDueAtUtc = null,
        DateTime? expiresAtUtc = null,
        DateTime? revokedAtUtc = null,
        string? note = null)
    {
        if (state == ProviderAuthorizationState.PermissionGranted &&
            ProviderAuthorizationText.ContainsOnlyInvisible(evidenceReference))
        {
            throw new InvalidProviderAuthorizationTransitionException(
                "A PermissionGranted scope requires a visible evidence " +
                "reference. Empty, whitespace-only and invisible-only " +
                "references are not evidence.");
        }

        var requested = ProviderAuthorizationTime.NormalizeOrNull(
            requestedAtUtc,
            nameof(requestedAtUtc));
        var decided = ProviderAuthorizationTime.NormalizeOrNull(
            decidedAtUtc,
            nameof(decidedAtUtc));
        var reviewDue = ProviderAuthorizationTime.NormalizeOrNull(
            reviewDueAtUtc,
            nameof(reviewDueAtUtc));
        var expires = ProviderAuthorizationTime.NormalizeOrNull(
            expiresAtUtc,
            nameof(expiresAtUtc));
        var revoked = ProviderAuthorizationTime.NormalizeOrNull(
            revokedAtUtc,
            nameof(revokedAtUtc));

        if (state == ProviderAuthorizationState.PermissionGranted &&
            expires is { } expiry &&
            decided is { } decision &&
            expiry <= decision)
        {
            throw new InvalidProviderAuthorizationTransitionException(
                "A grant's expiry must be after its decision time.");
        }

        return new ProviderScopeAuthorization
        {
            Scope = scope,
            State = state,
            EvidenceReference = evidenceReference,
            RequestedAtUtc = requested,
            DecidedAtUtc = decided,
            ReviewDueAtUtc = reviewDue,
            ExpiresAtUtc = expires,
            RevokedAtUtc = revoked,
            Note = note
        };
    }

    /// <summary>
    /// The state at <paramref name="utcNow"/>. A grant whose expiry has passed
    /// is reported as expired even before a reviewer records the change.
    /// </summary>
    public ProviderAuthorizationState EffectiveState(DateTime utcNow)
    {
        var utc = ProviderAuthorizationTime.Normalize(utcNow, nameof(utcNow));

        if (State != ProviderAuthorizationState.PermissionGranted)
        {
            return State;
        }

        if (RevokedAtUtc is not null)
        {
            return ProviderAuthorizationState.PermissionRevoked;
        }

        if (ExpiresAtUtc is { } expiry && expiry <= utc)
        {
            return ProviderAuthorizationState.PermissionExpired;
        }

        return State;
    }

    /// <summary>True only for a live, unexpired, unrevoked grant.</summary>
    public bool IsGranted(DateTime utcNow)
    {
        return EffectiveState(utcNow) ==
               ProviderAuthorizationState.PermissionGranted;
    }

    public static ProviderScopeAuthorization NotEstablished(
        ProviderPermissionScope scope)
    {
        return Create(scope, ProviderAuthorizationState.NotEstablished);
    }

    /// <summary>
    /// One audited scope transition. Callers validate the state transition
    /// first; this factory re-validates the grant invariants.
    /// </summary>
    internal ProviderScopeAuthorization TransitionTo(
        ProviderAuthorizationState target,
        DateTime utcNow,
        string? reason,
        string? evidenceReference = null,
        DateTime? reviewDueAtUtc = null,
        DateTime? expiresAtUtc = null)
    {
        return Create(
            Scope,
            target,
            target == ProviderAuthorizationState.PermissionGranted
                ? evidenceReference
                : EvidenceReference,
            requestedAtUtc: target ==
                ProviderAuthorizationState.PermissionRequested
                    ? utcNow
                    : RequestedAtUtc,
            decidedAtUtc: utcNow,
            reviewDueAtUtc: target ==
                ProviderAuthorizationState.PermissionRequested
                    ? null
                    : reviewDueAtUtc ?? ReviewDueAtUtc,
            expiresAtUtc: target switch
            {
                ProviderAuthorizationState.PermissionGranted => expiresAtUtc,
                ProviderAuthorizationState.PermissionRequested => null,
                _ => ExpiresAtUtc
            },
            revokedAtUtc: target switch
            {
                ProviderAuthorizationState.PermissionRevoked => utcNow,
                ProviderAuthorizationState.PermissionRequested => null,
                _ => RevokedAtUtc
            },
            note: reason);
    }
}

/// <summary>An auditable transition record. Entries are never rewritten.</summary>
public sealed record ProviderAuthorizationAuditEntry
{
    private ProviderAuthorizationAuditEntry()
    {
    }

    public DateTime TimestampUtc { get; private init; }

    public string ProviderId { get; private init; } = string.Empty;

    /// <summary>Null when the entry records a provider-level summary change.</summary>
    public ProviderPermissionScope? Scope { get; private init; }

    public ProviderAuthorizationState FromState { get; private init; }

    public ProviderAuthorizationState ToState { get; private init; }

    public string? EvidenceReference { get; private init; }

    public string? Reason { get; private init; }

    public static ProviderAuthorizationAuditEntry Create(
        DateTime timestampUtc,
        string providerId,
        ProviderPermissionScope? scope,
        ProviderAuthorizationState fromState,
        ProviderAuthorizationState toState,
        string? evidenceReference = null,
        string? reason = null)
    {
        ProviderAuthorizationPolicy.ValidateProviderId(
            providerId,
            nameof(providerId));

        return new ProviderAuthorizationAuditEntry
        {
            TimestampUtc = ProviderAuthorizationTime.Normalize(
                timestampUtc,
                nameof(timestampUtc)),
            ProviderId = providerId,
            Scope = scope,
            FromState = fromState,
            ToState = toState,
            EvidenceReference = evidenceReference,
            Reason = reason
        };
    }
}

/// <summary>
/// Authorization for one provider. Instances are produced by <see
/// cref="Create"/>: the scope map and audit list are copied into read-only
/// collections, every scope's identity must match its dictionary key, and a
/// granted summary requires at least one granted scope. The scope map is
/// authoritative: a provider summary can only be granted while at least one
/// live scope grant exists, and every import decision checks the specific
/// scope it needs.
/// </summary>
public sealed record ProviderAuthorization
{
    private ProviderAuthorization()
    {
    }

    public string ProviderId { get; private init; } = string.Empty;

    /// <summary>
    /// Summary state for display. Scope decisions remain independent and are
    /// what callers must check before acting.
    /// </summary>
    public ProviderAuthorizationState State { get; private init; }

    public IReadOnlyDictionary<
        ProviderPermissionScope,
        ProviderScopeAuthorization> Scopes { get; private init; } =
        new ReadOnlyDictionary<
            ProviderPermissionScope,
            ProviderScopeAuthorization>(
            new Dictionary<
                ProviderPermissionScope,
                ProviderScopeAuthorization>());

    public string? EvidenceReference { get; private init; }

    public DateTime? ReviewDueAtUtc { get; private init; }

    public DateTime? ExpiresAtUtc { get; private init; }

    public DateTime? RevokedAtUtc { get; private init; }

    public string? Note { get; private init; }

    public IReadOnlyList<ProviderAuthorizationAuditEntry> Audit
    {
        get;
        private init;
    } = Array.AsReadOnly<ProviderAuthorizationAuditEntry>([]);

    /// <summary>
    /// True when the provider summary and the requested scope are both live
    /// grants. A grant for one scope can never satisfy another.
    /// </summary>
    public bool IsAuthorized(ProviderPermissionScope scope, DateTime utcNow)
    {
        return EffectiveState(utcNow) ==
                   ProviderAuthorizationState.PermissionGranted &&
               Scope(scope).IsGranted(utcNow);
    }

    /// <summary>
    /// The provider summary at <paramref name="utcNow"/>, derived from the
    /// scope map so expired or revoked scopes cannot keep a stale
    /// <see cref="PermissionGranted"/> summary. An explicitly recorded
    /// provider-level denial, revocation or expiry always wins over the scope
    /// summary.
    /// </summary>
    public ProviderAuthorizationState EffectiveState(DateTime utcNow)
    {
        var utc = ProviderAuthorizationTime.Normalize(utcNow, nameof(utcNow));

        if (State is ProviderAuthorizationState.PermissionDenied or
            ProviderAuthorizationState.PermissionRevoked or
            ProviderAuthorizationState.PermissionExpired)
        {
            return State;
        }

        var summary = Scopes.Count == 0
            ? State
            : ProviderAuthorizationPolicy.Summarize(Scopes, utc);

        if (summary == ProviderAuthorizationState.PermissionGranted)
        {
            if (RevokedAtUtc is not null)
            {
                return ProviderAuthorizationState.PermissionRevoked;
            }

            if (ExpiresAtUtc is { } expiry && expiry <= utc)
            {
                return ProviderAuthorizationState.PermissionExpired;
            }
        }

        return summary;
    }

    /// <summary>Missing scopes are treated as not established, never granted.</summary>
    public ProviderScopeAuthorization Scope(ProviderPermissionScope scope)
    {
        return Scopes.TryGetValue(scope, out var authorization)
            ? authorization
            : ProviderScopeAuthorization.NotEstablished(scope);
    }

    public ProviderAuthorizationState ScopeState(
        ProviderPermissionScope scope,
        DateTime utcNow)
    {
        return Scope(scope).EffectiveState(utcNow);
    }

    public IReadOnlyList<ProviderPermissionScope> AuthorizedScopes(
        DateTime utcNow)
    {
        return Enum.GetValues<ProviderPermissionScope>()
            .Where(scope => IsAuthorized(scope, utcNow))
            .ToList();
    }

    public IReadOnlyList<ProviderPermissionScope> ExpiredScopes(
        DateTime utcNow)
    {
        return ScopesInState(
            ProviderAuthorizationState.PermissionExpired,
            utcNow);
    }

    public IReadOnlyList<ProviderPermissionScope> RevokedScopes(
        DateTime utcNow)
    {
        return ScopesInState(
            ProviderAuthorizationState.PermissionRevoked,
            utcNow);
    }

    public IReadOnlyList<ProviderPermissionScope> PendingScopes(DateTime utcNow)
    {
        return Enum.GetValues<ProviderPermissionScope>()
            .Where(scope =>
            {
                var state = ScopeState(scope, utcNow);
                return state is ProviderAuthorizationState.NotEstablished or
                    ProviderAuthorizationState.PermissionRequested;
            })
            .ToList();
    }

    public string? EvidenceFor(ProviderPermissionScope scope)
    {
        return Scope(scope).EvidenceReference ?? EvidenceReference;
    }

    /// <summary>
    /// Validated creation. Scope records are copied, key identities are
    /// checked, and the summary cannot claim a grant that no scope supports.
    /// </summary>
    public static ProviderAuthorization Create(
        string providerId,
        ProviderAuthorizationState state,
        IEnumerable<ProviderScopeAuthorization> scopes,
        string? evidenceReference = null,
        DateTime? reviewDueAtUtc = null,
        DateTime? expiresAtUtc = null,
        DateTime? revokedAtUtc = null,
        string? note = null,
        IEnumerable<ProviderAuthorizationAuditEntry>? audit = null)
    {
        ArgumentNullException.ThrowIfNull(scopes);

        return Create(
            providerId,
            state,
            scopes.ToDictionary(x => x.Scope),
            evidenceReference,
            reviewDueAtUtc,
            expiresAtUtc,
            revokedAtUtc,
            note,
            audit);
    }

    /// <summary>
    /// Validated creation from a dictionary. Each key must name the same scope
    /// as the record stored under it; the dictionary is copied so later
    /// mutation of the caller's collection cannot change this record.
    /// </summary>
    public static ProviderAuthorization Create(
        string providerId,
        ProviderAuthorizationState state,
        IReadOnlyDictionary<
            ProviderPermissionScope,
            ProviderScopeAuthorization> scopes,
        string? evidenceReference = null,
        DateTime? reviewDueAtUtc = null,
        DateTime? expiresAtUtc = null,
        DateTime? revokedAtUtc = null,
        string? note = null,
        IEnumerable<ProviderAuthorizationAuditEntry>? audit = null)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ProviderAuthorizationPolicy.ValidateProviderId(
            providerId,
            nameof(providerId));

        var copy = new Dictionary<
            ProviderPermissionScope,
            ProviderScopeAuthorization>(scopes.Count);

        foreach (var pair in scopes)
        {
            ArgumentNullException.ThrowIfNull(pair.Value);

            if (pair.Key != pair.Value.Scope)
            {
                throw new ArgumentException(
                    $"Scope record '{pair.Value.Scope}' is stored under the " +
                    $"dictionary key '{pair.Key}'; a scope must match its key.",
                    nameof(scopes));
            }

            copy.Add(pair.Key, pair.Value);
        }

        var hasGrantedScope = copy.Values.Any(x =>
            x.State == ProviderAuthorizationState.PermissionGranted);

        if (state == ProviderAuthorizationState.PermissionGranted &&
            !hasGrantedScope)
        {
            throw new ArgumentException(
                "A PermissionGranted provider summary requires at least one " +
                "granted scope.",
                nameof(state));
        }

        if ((state is ProviderAuthorizationState.PermissionRequested or
                ProviderAuthorizationState.NotEstablished or
                ProviderAuthorizationState.PermissionDenied) &&
            hasGrantedScope)
        {
            throw new ArgumentException(
                $"A provider summary of {state} cannot contain a granted scope.",
                nameof(state));
        }

        // Revoked and Expired are the only terminal summaries that may keep a
        // historical granted scope: the grant happened, and the provider-level
        // revocation or expiry supersedes it without rewriting the evidence.
        // EffectiveState always returns the terminal state for such records, so
        // they cannot authorize an import.

        var auditCopy = Array.AsReadOnly((audit ?? []).ToArray());

        return new ProviderAuthorization
        {
            ProviderId = providerId,
            State = state,
            Scopes = new ReadOnlyDictionary<
                ProviderPermissionScope,
                ProviderScopeAuthorization>(copy),
            EvidenceReference = evidenceReference,
            ReviewDueAtUtc = ProviderAuthorizationTime.NormalizeOrNull(
                reviewDueAtUtc,
                nameof(reviewDueAtUtc)),
            ExpiresAtUtc = ProviderAuthorizationTime.NormalizeOrNull(
                expiresAtUtc,
                nameof(expiresAtUtc)),
            RevokedAtUtc = ProviderAuthorizationTime.NormalizeOrNull(
                revokedAtUtc,
                nameof(revokedAtUtc)),
            Note = note,
            Audit = auditCopy
        };
    }

    private IReadOnlyList<ProviderPermissionScope> ScopesInState(
        ProviderAuthorizationState state,
        DateTime utcNow)
    {
        return Enum.GetValues<ProviderPermissionScope>()
            .Where(scope => ScopeState(scope, utcNow) == state)
            .ToList();
    }
}

/// <summary>
/// The default, explicit authorization records. Unknown provider ids are not
/// present; callers must treat them as unauthorized rather than inheriting a
/// neighbouring record.
/// </summary>
public static class ProviderAuthorizationRegistry
{
    public static IReadOnlyList<ProviderAuthorization> All { get; } =
        Array.AsReadOnly<ProviderAuthorization>(
        [
            ProviderAuthorization.Create(
                ProviderRegistry.UamLab,
                ProviderAuthorizationState.PermissionGranted,
                [
                    Grant(
                        ProviderPermissionScope.ResearchCollection,
                        "First-party capture; UAM records its own pointer input."),
                    NotEstablished(
                        ProviderPermissionScope.AutomatedExtraction),
                    Grant(
                        ProviderPermissionScope.LocalResearchStorage,
                        "First-party capture; UAM records its own pointer input."),
                    Grant(
                        ProviderPermissionScope.CanonicalTrainingImport,
                        "First-party capture; UAM records its own pointer input."),
                    NotEstablished(ProviderPermissionScope.Redistribution)
                ],
                evidenceReference:
                    "First-party capture; UAM records its own pointer input.",
                note:
                    "The UAM Lab provider is first-party. Redistribution has " +
                    "not been authorized and remains not established."),
            ProviderAuthorization.Create(
                ProviderRegistry.CanonicalJson,
                ProviderAuthorizationState.PermissionGranted,
                [
                    NotEstablished(ProviderPermissionScope.ResearchCollection),
                    NotEstablished(
                        ProviderPermissionScope.AutomatedExtraction),
                    Grant(
                        ProviderPermissionScope.LocalResearchStorage,
                        "UAM's own versioned canonical document format."),
                    Grant(
                        ProviderPermissionScope.CanonicalTrainingImport,
                        "UAM's own versioned canonical document format."),
                    NotEstablished(ProviderPermissionScope.Redistribution)
                ],
                evidenceReference:
                    "UAM's own versioned canonical document format.",
                note:
                    "Importing a canonical document is authorized; the " +
                    "document does not grant extraction or redistribution " +
                    "rights."),
            ProviderAuthorization.Create(
                ProviderRegistry.Aimlabs,
                ProviderAuthorizationState.PermissionRequested,
                AllScopes(ProviderAuthorizationState.PermissionRequested),
                note:
                    "Research only. Permission has not been granted for any " +
                    "scope, and no Aimlabs data may enter canonical training."),
            ProviderAuthorization.Create(
                ProviderRegistry.KovaaKs,
                ProviderAuthorizationState.NotEstablished,
                AllScopes(ProviderAuthorizationState.NotEstablished),
                note:
                    "Authorization has not been established. This is not a " +
                    "denial and not a permission request; no data may be " +
                    "imported."),
            ProviderAuthorization.Create(
                ProviderRegistry.Other,
                ProviderAuthorizationState.PermissionRequested,
                AllScopes(ProviderAuthorizationState.PermissionRequested),
                note:
                    "Each provider needs its own terms review. No scope is " +
                    "granted by this placeholder record."),
            ProviderAuthorization.Create(
                ProviderRegistry.RiotTelemetry,
                ProviderAuthorizationState.PermissionDenied,
                AllScopes(ProviderAuthorizationState.PermissionDenied),
                evidenceReference:
                    "Riot's terms do not permit this integration.",
                note: "Explicitly denied; no integration code exists.")
        ]);

    public static ProviderAuthorization? Find(string? providerId)
    {
        if (!ProviderAuthorizationPolicy.IsValidProviderId(providerId))
        {
            return null;
        }

        return All.FirstOrDefault(x => string.Equals(
            x.ProviderId,
            providerId,
            StringComparison.OrdinalIgnoreCase));
    }

    public static ProviderAuthorization Get(string providerId)
    {
        return Find(providerId)
            ?? throw new KeyNotFoundException(
                $"Unknown provider authorization '{providerId}'. Known " +
                "providers: " +
                string.Join(", ", All.Select(x => x.ProviderId)) + ".");
    }

    /// <summary>
    /// Unknown or missing records fail closed.
    /// </summary>
    public static bool IsAuthorized(
        string? providerId,
        ProviderPermissionScope scope,
        DateTime utcNow)
    {
        if (!ProviderAuthorizationPolicy.IsValidProviderId(providerId))
        {
            return false;
        }

        return ProviderAuthorizationPolicy.IsAuthorized(
            providerId!,
            Find(providerId),
            scope,
            utcNow);
    }

    private static ProviderScopeAuthorization Grant(
        ProviderPermissionScope scope,
        string evidenceReference)
    {
        return ProviderScopeAuthorization.Create(
            scope,
            ProviderAuthorizationState.PermissionGranted,
            evidenceReference);
    }

    private static ProviderScopeAuthorization NotEstablished(
        ProviderPermissionScope scope)
    {
        return ProviderScopeAuthorization.NotEstablished(scope);
    }

    private static IReadOnlyDictionary<
        ProviderPermissionScope,
        ProviderScopeAuthorization> AllScopes(
        ProviderAuthorizationState state)
    {
        return Enum.GetValues<ProviderPermissionScope>()
            .ToDictionary(
                scope => scope,
                scope => ProviderScopeAuthorization.Create(scope, state));
    }
}

/// <summary>
/// Validation and audited transitions. There is deliberately no bulk "grant
/// all" operation and no operation that can grant without evidence.
/// </summary>
public static class ProviderAuthorizationPolicy
{
    private static readonly IReadOnlyDictionary<
        ProviderAuthorizationState,
        ProviderAuthorizationState[]> AllowedTransitions =
        new Dictionary<ProviderAuthorizationState, ProviderAuthorizationState[]>
        {
            [ProviderAuthorizationState.NotEstablished] =
            [
                ProviderAuthorizationState.PermissionRequested,
                ProviderAuthorizationState.PermissionDenied
            ],
            [ProviderAuthorizationState.PermissionRequested] =
            [
                ProviderAuthorizationState.PermissionGranted,
                ProviderAuthorizationState.PermissionDenied
            ],
            [ProviderAuthorizationState.PermissionGranted] =
            [
                ProviderAuthorizationState.PermissionRevoked,
                ProviderAuthorizationState.PermissionExpired
            ],
            [ProviderAuthorizationState.PermissionDenied] =
            [
                ProviderAuthorizationState.PermissionRequested
            ],
            [ProviderAuthorizationState.PermissionRevoked] =
            [
                ProviderAuthorizationState.PermissionRequested
            ],
            [ProviderAuthorizationState.PermissionExpired] =
            [
                ProviderAuthorizationState.PermissionRequested
            ]
        };

    /// <summary>
    /// The only public authorization entry point. True only when the record
    /// belongs to the provider being acted on and the specific scope is a live
    /// grant with visible evidence. Identity comparison is OrdinalIgnoreCase;
    /// surrounding, embedded or invisible whitespace is an invalid identity,
    /// not a match.
    /// </summary>
    public static bool IsAuthorized(
        string providerId,
        ProviderAuthorization? authorization,
        ProviderPermissionScope scope,
        DateTime utcNow)
    {
        if (authorization is null ||
            !IsSameProvider(providerId, authorization.ProviderId))
        {
            return false;
        }

        // Defensive domain check: even a record produced outside the validated
        // factories cannot authorize a granted scope that carries no visible
        // evidence.
        var record = authorization.Scope(scope);

        if (record.State == ProviderAuthorizationState.PermissionGranted &&
            ProviderAuthorizationText.ContainsOnlyInvisible(
                record.EvidenceReference))
        {
            return false;
        }

        return authorization.IsAuthorized(scope, utcNow);
    }

    /// <summary>
    /// Effective provider state, but only for the provider the record belongs
    /// to. A foreign record is reported as not established.
    /// </summary>
    public static ProviderAuthorizationState EffectiveState(
        string providerId,
        ProviderAuthorization? authorization,
        DateTime utcNow)
    {
        return authorization is not null &&
               IsSameProvider(providerId, authorization.ProviderId)
            ? authorization.EffectiveState(utcNow)
            : ProviderAuthorizationState.NotEstablished;
    }

    /// <summary>
    /// Case-insensitive provider identity that rejects null, empty,
    /// whitespace-only, whitespace-padded and invisible-character ids.
    /// </summary>
    public static bool IsSameProvider(
        string? expectedProviderId,
        string? authorizationProviderId)
    {
        return IsValidProviderId(expectedProviderId) &&
               IsValidProviderId(authorizationProviderId) &&
               string.Equals(
                   expectedProviderId,
                   authorizationProviderId,
                   StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True only for a non-empty identifier made entirely of visible,
    /// non-format, non-control characters. Identifiers are never trimmed or
    /// normalised: rejecting an invisible character is safer than silently
    /// changing an identity in a way that could collide with another one.
    /// </summary>
    public static bool IsValidProviderId(string? providerId)
    {
        return !string.IsNullOrWhiteSpace(providerId) &&
               providerId.EnumerateRunes().All(
                   ProviderAuthorizationText.IsValidIdentifierRune);
    }

    internal static void ValidateProviderId(
        string? providerId,
        string parameterName)
    {
        if (!IsValidProviderId(providerId))
        {
            throw new ArgumentException(
                "A provider id must be a non-empty identifier containing only " +
                "visible characters (no whitespace, control or format " +
                "characters).",
                parameterName);
        }
    }

    public static void ValidateTransition(
        ProviderAuthorizationState from,
        ProviderAuthorizationState to)
    {
        if (from == to)
        {
            throw new InvalidProviderAuthorizationTransitionException(
                $"Authorization is already {from}.");
        }

        if (!AllowedTransitions.TryGetValue(from, out var allowed) ||
            !allowed.Contains(to))
        {
            throw new InvalidProviderAuthorizationTransitionException(
                $"Cannot move authorization from {from} to {to}.");
        }
    }

    /// <summary>
    /// Applies one scope transition and returns a new immutable record with an
    /// audit entry. Granting requires a visible evidence reference and a
    /// future expiry, if an expiry is supplied at all.
    /// </summary>
    public static ProviderAuthorization Transition(
        ProviderAuthorization authorization,
        ProviderPermissionScope scope,
        ProviderAuthorizationState target,
        DateTime utcNow,
        string reason,
        string? evidenceReference = null,
        DateTime? reviewDueAtUtc = null,
        DateTime? expiresAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var utc = ProviderAuthorizationTime.Normalize(utcNow, nameof(utcNow));
        var current = authorization.Scope(scope);
        var currentState = current.EffectiveState(utc);

        ValidateTransition(currentState, target);

        if (target == ProviderAuthorizationState.PermissionGranted)
        {
            if (ProviderAuthorizationText.ContainsOnlyInvisible(
                    evidenceReference))
            {
                throw new InvalidProviderAuthorizationTransitionException(
                    "Granting a scope requires a visible evidence reference; " +
                    "empty, whitespace-only and invisible-only references " +
                    "are not evidence.");
            }

            if (expiresAtUtc is { } expiry &&
                ProviderAuthorizationTime.Normalize(
                    expiry,
                    nameof(expiresAtUtc)) <= utc)
            {
                throw new InvalidProviderAuthorizationTransitionException(
                    "A grant's expiry must be in the future.");
            }
        }

        var updated = current.TransitionTo(
            target,
            utc,
            reason,
            evidenceReference,
            reviewDueAtUtc,
            expiresAtUtc);

        var scopes = new Dictionary<
            ProviderPermissionScope,
            ProviderScopeAuthorization>(authorization.Scopes)
        {
            [scope] = updated
        };

        var audit = authorization.Audit
            .Append(ProviderAuthorizationAuditEntry.Create(
                utc,
                authorization.ProviderId,
                scope,
                currentState,
                target,
                updated.EvidenceReference,
                reason))
            .ToList();

        return ProviderAuthorization.Create(
            authorization.ProviderId,
            Summarize(scopes, utc),
            scopes,
            authorization.EvidenceReference,
            authorization.ReviewDueAtUtc,
            authorization.ExpiresAtUtc,
            authorization.RevokedAtUtc,
            authorization.Note,
            audit);
    }

    /// <summary>
    /// Derives the provider summary from its scope records. The summary never
    /// promotes a scope: it only reflects the strongest live state present.
    /// Precedence is Granted, Revoked, Expired, Denied, Requested and finally
    /// NotEstablished: an active grant dominates, a withdrawn or expired
    /// decision outranks a pending request, and a recorded refusal outranks a
    /// request that has not produced a decision.
    /// </summary>
    public static ProviderAuthorizationState Summarize(
        IReadOnlyDictionary<
            ProviderPermissionScope,
            ProviderScopeAuthorization> scopes,
        DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(scopes);

        var states = Enum.GetValues<ProviderPermissionScope>()
            .Select(scope => scopes.TryGetValue(scope, out var record)
                ? record.EffectiveState(utcNow)
                : ProviderAuthorizationState.NotEstablished)
            .ToList();

        if (states.Contains(ProviderAuthorizationState.PermissionGranted))
        {
            return ProviderAuthorizationState.PermissionGranted;
        }

        if (states.Contains(ProviderAuthorizationState.PermissionRevoked))
        {
            return ProviderAuthorizationState.PermissionRevoked;
        }

        if (states.Contains(ProviderAuthorizationState.PermissionExpired))
        {
            return ProviderAuthorizationState.PermissionExpired;
        }

        if (states.Contains(ProviderAuthorizationState.PermissionDenied))
        {
            return ProviderAuthorizationState.PermissionDenied;
        }

        if (states.Contains(ProviderAuthorizationState.PermissionRequested))
        {
            return ProviderAuthorizationState.PermissionRequested;
        }

        return ProviderAuthorizationState.NotEstablished;
    }
}

/// <summary>
/// Text handling shared by the authorization model. Visible content is
/// required for evidence, and identities reject invisible code points instead
/// of being normalised.
/// </summary>
internal static class ProviderAuthorizationText
{
    /// <summary>
    /// True for null, empty, whitespace-only and invisible-only values.
    /// Invisible means control, format (for example U+200B ZERO WIDTH SPACE or
    /// U+FEFF BOM), surrogate or unassigned code points.
    /// </summary>
    internal static bool ContainsOnlyInvisible(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        foreach (var rune in value.EnumerateRunes())
        {
            if (IsVisible(rune))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsValidIdentifierRune(Rune rune)
    {
        if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
        {
            return false;
        }

        return Rune.GetUnicodeCategory(rune) switch
        {
            UnicodeCategory.Format => false,
            UnicodeCategory.Surrogate => false,
            UnicodeCategory.OtherNotAssigned => false,
            _ => true
        };
    }

    private static bool IsVisible(Rune rune)
    {
        return IsValidIdentifierRune(rune);
    }
}

/// <summary>
/// Date handling shared by the authorization model. Dates are optional in the
/// model because an unknown date must remain unknown; when a date is supplied
/// it must be unambiguous and real.
/// </summary>
internal static class ProviderAuthorizationTime
{
    internal static DateTime Normalize(DateTime value, string parameterName)
    {
        if (value == default)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "The default date (0001-01-01) is not a recorded " +
                "authorization date.");
        }

        if (value == DateTime.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "DateTime.MaxValue is a sentinel, not a recorded " +
                "authorization date.");
        }

        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => throw new ArgumentException(
                "Authorization dates must be explicit UTC or local values; " +
                "an Unspecified-kind DateTime is ambiguous.",
                parameterName)
        };
    }

    internal static DateTime? NormalizeOrNull(
        DateTime? value,
        string parameterName)
    {
        return value is null
            ? null
            : Normalize(value.Value, parameterName);
    }
}

/// <summary>Thrown when a requested authorization transition is not legal.</summary>
public sealed class InvalidProviderAuthorizationTransitionException :
    InvalidOperationException
{
    public InvalidProviderAuthorizationTransitionException(string message)
        : base(message)
    {
    }
}
