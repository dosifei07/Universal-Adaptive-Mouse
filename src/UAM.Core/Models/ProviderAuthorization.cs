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
/// Authorization for one provider scope. Dates are optional because an
/// unrecorded date must stay visibly unknown rather than be invented.
/// </summary>
public sealed record ProviderScopeAuthorization
{
    public required ProviderPermissionScope Scope { get; init; }

    public required ProviderAuthorizationState State { get; init; }

    /// <summary>Terms page, permission letter, ticket or other evidence.</summary>
    public string? EvidenceReference { get; init; }

    public DateTime? RequestedAtUtc { get; init; }

    public DateTime? DecidedAtUtc { get; init; }

    public DateTime? ReviewDueAtUtc { get; init; }

    public DateTime? ExpiresAtUtc { get; init; }

    public DateTime? RevokedAtUtc { get; init; }

    public string? Note { get; init; }

    /// <summary>
    /// The state at <paramref name="utcNow"/>. A grant whose expiry has passed
    /// is reported as expired even before a reviewer records the change.
    /// </summary>
    public ProviderAuthorizationState EffectiveState(DateTime utcNow)
    {
        if (State != ProviderAuthorizationState.PermissionGranted)
        {
            return State;
        }

        if (RevokedAtUtc is not null)
        {
            return ProviderAuthorizationState.PermissionRevoked;
        }

        if (ExpiresAtUtc is { } expiry && expiry <= utcNow)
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
        return new ProviderScopeAuthorization
        {
            Scope = scope,
            State = ProviderAuthorizationState.NotEstablished
        };
    }
}

/// <summary>An auditable transition record. Entries are never rewritten.</summary>
public sealed record ProviderAuthorizationAuditEntry
{
    public required DateTime TimestampUtc { get; init; }

    public required string ProviderId { get; init; }

    /// <summary>Null when the entry records a provider-level summary change.</summary>
    public ProviderPermissionScope? Scope { get; init; }

    public required ProviderAuthorizationState FromState { get; init; }

    public required ProviderAuthorizationState ToState { get; init; }

    public string? EvidenceReference { get; init; }

    public string? Reason { get; init; }
}

/// <summary>
/// Authorization for one provider. The scope map is authoritative: a provider
/// summary can only be granted while at least one live scope grant exists, and
/// every import decision checks the specific scope it needs.
/// </summary>
public sealed record ProviderAuthorization
{
    public required string ProviderId { get; init; }

    /// <summary>
    /// Summary state for display. Scope decisions remain independent and are
    /// what callers must check before acting.
    /// </summary>
    public required ProviderAuthorizationState State { get; init; }

    public required IReadOnlyDictionary<
        ProviderPermissionScope,
        ProviderScopeAuthorization> Scopes { get; init; }

    public string? EvidenceReference { get; init; }

    public DateTime? ReviewDueAtUtc { get; init; }

    public DateTime? ExpiresAtUtc { get; init; }

    public DateTime? RevokedAtUtc { get; init; }

    public string? Note { get; init; }

    public IReadOnlyList<ProviderAuthorizationAuditEntry> Audit { get; init; } = [];

    public ProviderAuthorizationState EffectiveState(DateTime utcNow)
    {
        if (State == ProviderAuthorizationState.PermissionGranted)
        {
            if (RevokedAtUtc is not null)
            {
                return ProviderAuthorizationState.PermissionRevoked;
            }

            if (ExpiresAtUtc is { } expiry && expiry <= utcNow)
            {
                return ProviderAuthorizationState.PermissionExpired;
            }
        }

        return State;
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

    /// <summary>
    /// True only when the provider summary and the requested scope are both
    /// live grants. A grant for one scope can never satisfy another.
    /// </summary>
    public bool IsAuthorized(ProviderPermissionScope scope, DateTime utcNow)
    {
        return EffectiveState(utcNow) ==
                   ProviderAuthorizationState.PermissionGranted &&
               Scope(scope).IsGranted(utcNow);
    }

    public IReadOnlyList<ProviderPermissionScope> AuthorizedScopes(
        DateTime utcNow)
    {
        return Enum.GetValues<ProviderPermissionScope>()
            .Where(scope => IsAuthorized(scope, utcNow))
            .ToList();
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
}

/// <summary>
/// The default, explicit authorization records. Unknown provider ids are not
/// present; callers must treat them as unauthorized rather than inheriting a
/// neighbouring record.
/// </summary>
public static class ProviderAuthorizationRegistry
{
    public static IReadOnlyList<ProviderAuthorization> All { get; } =
    [
        new ProviderAuthorization
        {
            ProviderId = ProviderRegistry.UamLab,
            State = ProviderAuthorizationState.PermissionGranted,
            EvidenceReference =
                "First-party capture; UAM records its own pointer input.",
            Note =
                "The UAM Lab provider is first-party. Redistribution has not " +
                "been authorized and remains not established.",
            Scopes = Scopes(
                Granted(ProviderPermissionScope.ResearchCollection),
                NotEstablished(ProviderPermissionScope.AutomatedExtraction),
                Granted(ProviderPermissionScope.LocalResearchStorage),
                Granted(ProviderPermissionScope.CanonicalTrainingImport),
                NotEstablished(ProviderPermissionScope.Redistribution))
        },
        new ProviderAuthorization
        {
            ProviderId = ProviderRegistry.CanonicalJson,
            State = ProviderAuthorizationState.PermissionGranted,
            EvidenceReference = "UAM's own versioned canonical document format.",
            Note =
                "Importing a canonical document is authorized; the document " +
                "does not grant extraction or redistribution rights.",
            Scopes = Scopes(
                NotEstablished(ProviderPermissionScope.ResearchCollection),
                NotEstablished(ProviderPermissionScope.AutomatedExtraction),
                Granted(ProviderPermissionScope.LocalResearchStorage),
                Granted(ProviderPermissionScope.CanonicalTrainingImport),
                NotEstablished(ProviderPermissionScope.Redistribution))
        },
        new ProviderAuthorization
        {
            ProviderId = ProviderRegistry.Aimlabs,
            State = ProviderAuthorizationState.PermissionRequested,
            Note =
                "Research only. Permission has not been granted for any scope, " +
                "and no Aimlabs data may enter canonical training.",
            Scopes = AllScopes(ProviderAuthorizationState.PermissionRequested)
        },
        new ProviderAuthorization
        {
            ProviderId = ProviderRegistry.KovaaKs,
            State = ProviderAuthorizationState.NotEstablished,
            Note =
                "Authorization has not been established. This is not a denial " +
                "and not a permission request; no data may be imported.",
            Scopes = AllScopes(ProviderAuthorizationState.NotEstablished)
        },
        new ProviderAuthorization
        {
            ProviderId = ProviderRegistry.Other,
            State = ProviderAuthorizationState.PermissionRequested,
            Note =
                "Each provider needs its own terms review. No scope is granted " +
                "by this placeholder record.",
            Scopes = AllScopes(ProviderAuthorizationState.PermissionRequested)
        },
        new ProviderAuthorization
        {
            ProviderId = ProviderRegistry.RiotTelemetry,
            State = ProviderAuthorizationState.PermissionDenied,
            EvidenceReference = "Riot's terms do not permit this integration.",
            Note = "Explicitly denied; no integration code exists.",
            Scopes = AllScopes(ProviderAuthorizationState.PermissionDenied)
        }
    ];

    public static ProviderAuthorization? Find(string? providerId)
    {
        return string.IsNullOrWhiteSpace(providerId)
            ? null
            : All.FirstOrDefault(x => string.Equals(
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
        return Find(providerId)?.IsAuthorized(scope, utcNow) ?? false;
    }

    private static ProviderScopeAuthorization Granted(
        ProviderPermissionScope scope)
    {
        return new ProviderScopeAuthorization
        {
            Scope = scope,
            State = ProviderAuthorizationState.PermissionGranted
        };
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
                scope => new ProviderScopeAuthorization
                {
                    Scope = scope,
                    State = state
                });
    }

    private static IReadOnlyDictionary<
        ProviderPermissionScope,
        ProviderScopeAuthorization> Scopes(
        params ProviderScopeAuthorization[] scopes)
    {
        return scopes.ToDictionary(x => x.Scope);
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

    public static bool IsAuthorized(
        ProviderAuthorization? authorization,
        ProviderPermissionScope scope,
        DateTime utcNow)
    {
        return authorization?.IsAuthorized(scope, utcNow) ?? false;
    }

    public static ProviderAuthorizationState EffectiveState(
        ProviderAuthorization? authorization,
        DateTime utcNow)
    {
        return authorization?.EffectiveState(utcNow) ??
               ProviderAuthorizationState.NotEstablished;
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
    /// audit entry. Granting requires an evidence reference and a future
    /// expiry, if an expiry is supplied at all.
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

        var utc = AsUtc(utcNow);
        var current = authorization.Scope(scope);
        var currentState = current.EffectiveState(utc);

        ValidateTransition(currentState, target);

        if (target == ProviderAuthorizationState.PermissionGranted)
        {
            if (string.IsNullOrWhiteSpace(evidenceReference))
            {
                throw new InvalidProviderAuthorizationTransitionException(
                    "Granting a scope requires an evidence reference.");
            }

            if (expiresAtUtc is { } expiry && AsUtc(expiry) <= utc)
            {
                throw new InvalidProviderAuthorizationTransitionException(
                    "A grant's expiry must be in the future.");
            }
        }

        var updated = current with
        {
            State = target,
            EvidenceReference = target ==
                ProviderAuthorizationState.PermissionGranted
                    ? evidenceReference
                    : current.EvidenceReference,
            RequestedAtUtc = target ==
                ProviderAuthorizationState.PermissionRequested
                    ? utc
                    : current.RequestedAtUtc,
            DecidedAtUtc = utc,
            ReviewDueAtUtc = target ==
                ProviderAuthorizationState.PermissionRequested
                    ? null
                    : AsUtcOrNull(reviewDueAtUtc) ?? current.ReviewDueAtUtc,
            ExpiresAtUtc = target switch
            {
                ProviderAuthorizationState.PermissionGranted =>
                    AsUtcOrNull(expiresAtUtc),
                ProviderAuthorizationState.PermissionRequested => null,
                _ => current.ExpiresAtUtc
            },
            RevokedAtUtc = target switch
            {
                ProviderAuthorizationState.PermissionRevoked => utc,
                ProviderAuthorizationState.PermissionRequested => null,
                _ => current.RevokedAtUtc
            },
            Note = reason
        };

        var scopes = new Dictionary<
            ProviderPermissionScope,
            ProviderScopeAuthorization>(authorization.Scopes)
        {
            [scope] = updated
        };

        var audit = authorization.Audit
            .Append(new ProviderAuthorizationAuditEntry
            {
                TimestampUtc = utc,
                ProviderId = authorization.ProviderId,
                Scope = scope,
                FromState = currentState,
                ToState = target,
                EvidenceReference = updated.EvidenceReference,
                Reason = reason
            })
            .ToList();

        return authorization with
        {
            State = Summarize(scopes, utc),
            Scopes = scopes,
            Audit = audit
        };
    }

    /// <summary>
    /// Derives the provider summary from its scope records. The summary never
    /// promotes a scope: it only reflects the strongest live state present.
    /// </summary>
    public static ProviderAuthorizationState Summarize(
        IReadOnlyDictionary<
            ProviderPermissionScope,
            ProviderScopeAuthorization> scopes,
        DateTime utcNow)
    {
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

        if (states.Contains(ProviderAuthorizationState.PermissionRequested))
        {
            return ProviderAuthorizationState.PermissionRequested;
        }

        if (states.Contains(ProviderAuthorizationState.PermissionDenied))
        {
            return ProviderAuthorizationState.PermissionDenied;
        }

        return ProviderAuthorizationState.NotEstablished;
    }

    private static DateTime AsUtc(DateTime value)
    {
        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
    }

    private static DateTime? AsUtcOrNull(DateTime? value)
    {
        return value is null ? null : AsUtc(value.Value);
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
