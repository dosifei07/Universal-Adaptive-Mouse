using System.Security.Cryptography;
using System.Text;

namespace UAM.Core.Models;

/// <summary>The explicit result of an authorization lookup.</summary>
public enum ProviderAuthorizationLookupStatus
{
    /// <summary>A record was found for exactly this provider.</summary>
    Found,

    /// <summary>
    /// No decision has been recorded for this provider. This is not a denial
    /// and it never authorizes anything.
    /// </summary>
    NotEstablished,

    /// <summary>
    /// Authorization exists but cannot be evaluated safely (a broken ledger,
    /// a duplicate decision or an unsupported policy major). Callers must
    /// fail closed.
    /// </summary>
    Unavailable
}

/// <summary>
/// The requested authorization, or an explicit reason why it is not
/// available. This replaces "null means missing": missing and unreadable are
/// different facts and both deny.
/// </summary>
public sealed record ProviderAuthorizationLookup
{
    private ProviderAuthorizationLookup()
    {
    }

    public ProviderAuthorizationLookupStatus Status { get; private init; }

    public string ProviderId { get; private init; } = string.Empty;

    public ProviderAuthorizationProjection? Projection { get; private init; }

    /// <summary>Why the lookup is unavailable; null otherwise.</summary>
    public string? Reason { get; private init; }

    public bool IsFound => Status == ProviderAuthorizationLookupStatus.Found;

    public bool IsUnavailable =>
        Status == ProviderAuthorizationLookupStatus.Unavailable;

    public static ProviderAuthorizationLookup Found(
        ProviderAuthorizationProjection projection)
    {
        ArgumentNullException.ThrowIfNull(projection);

        return new ProviderAuthorizationLookup
        {
            Status = ProviderAuthorizationLookupStatus.Found,
            ProviderId = projection.ProviderId,
            Projection = projection
        };
    }

    public static ProviderAuthorizationLookup NotEstablished(string providerId)
    {
        return new ProviderAuthorizationLookup
        {
            Status = ProviderAuthorizationLookupStatus.NotEstablished,
            ProviderId = providerId
        };
    }

    public static ProviderAuthorizationLookup Unavailable(
        string providerId,
        string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        return new ProviderAuthorizationLookup
        {
            Status = ProviderAuthorizationLookupStatus.Unavailable,
            ProviderId = providerId,
            Reason = reason
        };
    }
}

/// <summary>One scope as projected at a specific instant.</summary>
public sealed record ProviderScopeProjection
{
    public required ProviderPermissionScope Scope { get; init; }

    public required ProviderAuthorizationState State { get; init; }

    public EvidenceReference? Evidence { get; init; }

    public DateTime? ExpiresAtUtc { get; init; }

    public bool IsGranted =>
        State == ProviderAuthorizationState.PermissionGranted;
}

/// <summary>
/// The deterministic projection of the decision ledger for one provider at
/// one instant. It is a value: nothing here writes back to the ledger.
/// </summary>
public sealed record ProviderAuthorizationProjection
{
    public required string ProviderId { get; init; }

    public required ProviderAuthorizationState SummaryState { get; init; }

    public required IReadOnlyDictionary<
        ProviderPermissionScope,
        ProviderScopeProjection> Scopes { get; init; }

    public required DateTime AsOfUtc { get; init; }

    public required IReadOnlyList<string> AppliedDecisionIds { get; init; }

    public ProviderScopeProjection Scope(ProviderPermissionScope scope)
    {
        return Scopes.TryGetValue(scope, out var projection)
            ? projection
            : new ProviderScopeProjection
            {
                Scope = scope,
                State = ProviderAuthorizationState.NotEstablished
            };
    }

    public ProviderAuthorizationState ScopeState(
        ProviderPermissionScope scope) => Scope(scope).State;

    /// <summary>
    /// True only when the summary and the specific scope are both live grants.
    /// A grant for one scope can never satisfy another.
    /// </summary>
    public bool IsAuthorized(ProviderPermissionScope scope)
    {
        return SummaryState ==
                   ProviderAuthorizationState.PermissionGranted &&
               Scope(scope).IsGranted;
    }

    public IReadOnlyList<ProviderPermissionScope> AuthorizedScopes() =>
        InState(ProviderAuthorizationState.PermissionGranted);

    public IReadOnlyList<ProviderPermissionScope> ExpiredScopes() =>
        InState(ProviderAuthorizationState.PermissionExpired);

    public IReadOnlyList<ProviderPermissionScope> RevokedScopes() =>
        InState(ProviderAuthorizationState.PermissionRevoked);

    public IReadOnlyList<ProviderPermissionScope> PendingScopes() =>
        Enum.GetValues<ProviderPermissionScope>()
            .Where(scope => ScopeState(scope) is
                ProviderAuthorizationState.NotEstablished or
                ProviderAuthorizationState.PermissionRequested)
            .ToList();

    private IReadOnlyList<ProviderPermissionScope> InState(
        ProviderAuthorizationState state) =>
        Enum.GetValues<ProviderPermissionScope>()
            .Where(scope => ScopeState(scope) == state)
            .ToList();
}

/// <summary>
/// Projects an immutable decision ledger at an explicit instant.
///
/// The evaluator owns no clock: every method takes <c>asOf</c>, and the
/// projection filters decisions by both when they were decided and when they
/// became effective. It is not wired into import, health or the UI yet, so it
/// cannot change any current authorization outcome.
/// </summary>
public sealed class ProviderAuthorizationEvaluator
{
    private readonly IReadOnlyList<ProviderAuthorizationDecision> _decisions;
    private readonly string? _integrityProblem;

    public ProviderAuthorizationEvaluator(
        IEnumerable<ProviderAuthorizationDecision> decisions)
    {
        ArgumentNullException.ThrowIfNull(decisions);

        _decisions = decisions
            .OrderBy(x => x.Sequence)
            .ToList();

        _integrityProblem = CheckIntegrity(_decisions);
    }

    public IReadOnlyList<ProviderAuthorizationDecision> Decisions => _decisions;

    public bool HasIntegrityProblem => _integrityProblem is not null;

    public ProviderAuthorizationLookup Lookup(
        string? providerId,
        DateTime asOfUtc)
    {
        var asOf = ProviderAuthorizationTime.Normalize(
            asOfUtc,
            nameof(asOfUtc));

        if (!ProviderAuthorizationPolicy.IsValidProviderId(providerId))
        {
            return ProviderAuthorizationLookup.NotEstablished(
                providerId ?? string.Empty);
        }

        var relevant = _decisions
            .Where(x => string.Equals(
                x.ProviderId,
                providerId,
                StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (relevant.Count == 0)
        {
            return ProviderAuthorizationLookup.NotEstablished(providerId!);
        }

        if (_integrityProblem is not null)
        {
            return ProviderAuthorizationLookup.Unavailable(
                providerId!,
                _integrityProblem);
        }

        return ProviderAuthorizationLookup.Found(Project(relevant, asOf));
    }

    public ProviderAuthorizationProjection? Project(
        string providerId,
        DateTime asOfUtc)
    {
        return Lookup(providerId, asOfUtc).Projection;
    }

    public IReadOnlyList<ProviderAuthorizationProjection> ProjectAll(
        DateTime asOfUtc)
    {
        var asOf = ProviderAuthorizationTime.Normalize(
            asOfUtc,
            nameof(asOfUtc));

        return _decisions
            .Select(x => x.ProviderId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(providerId => Lookup(providerId, asOf))
            .Where(x => x.Projection is not null)
            .Select(x => x.Projection!)
            .ToList();
    }

    public bool IsAuthorized(
        string? providerId,
        ProviderPermissionScope scope,
        DateTime asOfUtc)
    {
        return Lookup(providerId, asOfUtc)
            .Projection?
            .IsAuthorized(scope) == true;
    }

    public ProviderAuthorizationState EffectiveState(
        string? providerId,
        DateTime asOfUtc)
    {
        return Lookup(providerId, asOfUtc).Projection?.SummaryState ??
            ProviderAuthorizationState.NotEstablished;
    }

    private static ProviderAuthorizationProjection Project(
        IReadOnlyList<ProviderAuthorizationDecision> relevant,
        DateTime asOf)
    {
        var applicable = ProviderAuthorizationFold.Applicable(
            relevant,
            relevant[0].ProviderId,
            asOf,
            asOf,
            beforeSequence: null);

        var scopes = new Dictionary<
            ProviderPermissionScope,
            ProviderScopeProjection>();

        foreach (var scope in Enum.GetValues<ProviderPermissionScope>())
        {
            var state = ProviderAuthorizationState.NotEstablished;
            EvidenceReference? evidence = null;
            DateTime? expires = null;

            foreach (var decision in applicable.Where(
                         x => x.Scope == scope))
            {
                state = decision.ToState;

                switch (decision.ToState)
                {
                    case ProviderAuthorizationState.PermissionGranted:
                        evidence = decision.Evidence;
                        expires = decision.ExpiresAtUtc;
                        break;
                    case ProviderAuthorizationState.PermissionRequested:
                        evidence = null;
                        expires = null;
                        break;
                }
            }

            scopes[scope] = new ProviderScopeProjection
            {
                Scope = scope,
                State = ProviderAuthorizationFold.ApplyEvidenceAndExpiry(
                    state,
                    evidence,
                    expires,
                    asOf),
                Evidence = evidence,
                ExpiresAtUtc = expires
            };
        }

        return new ProviderAuthorizationProjection
        {
            ProviderId = relevant[0].ProviderId,
            SummaryState = ProviderAuthorizationFold.Summarize(
                applicable,
                asOf),
            Scopes = scopes,
            AsOfUtc = asOf,
            AppliedDecisionIds = applicable
                .Select(x => x.DecisionId)
                .ToList()
        };
    }

    /// <summary>
    /// A ledger is usable only when every decision has a unique id, sequences
    /// strictly increase, the hash chain is intact and no decision comes from
    /// a policy major this build does not understand. Any failure makes every
    /// lookup unavailable; nothing falls back to the code baseline.
    /// </summary>
    private static string? CheckIntegrity(
        IReadOnlyList<ProviderAuthorizationDecision> ordered)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);

        string? previousHash = null;
        long previousSequence = 0;

        foreach (var decision in ordered)
        {
            if (!ids.Add(decision.DecisionId))
            {
                return $"Duplicate authorization decision id " +
                       $"'{decision.DecisionId}'.";
            }

            if (decision.Sequence <= previousSequence)
            {
                return $"Authorization decision sequence " +
                       $"{decision.Sequence} is not strictly increasing.";
            }

            if (!string.Equals(
                    decision.PreviousHash,
                    previousHash,
                    StringComparison.Ordinal))
            {
                return $"Authorization hash chain breaks at sequence " +
                       $"{decision.Sequence}.";
            }

            var expected = ProviderAuthorizationDecisionCanonicalizer
                .ComputeRecordHash(decision);

            if (!string.Equals(
                    expected,
                    decision.RecordHash,
                    StringComparison.Ordinal))
            {
                return $"Authorization decision {decision.DecisionId} does " +
                       "not match its recorded hash.";
            }

            if (decision.PolicyMajor >
                ProviderAuthorizationDecision.SupportedPolicyMajor)
            {
                return $"Authorization policy {decision.PolicyVersion} is " +
                       "newer than this build supports.";
            }

            previousHash = decision.RecordHash;
            previousSequence = decision.Sequence;
        }

        return null;
    }
}

/// <summary>
/// Adapts the code-defined authorization records into initial decisions.
///
/// There is no seeding exemption: a grant is recorded as a request followed by
/// a grant, exactly like any other history. The adapter is the only place that
/// reads the legacy records, and its output is validated by
/// <see cref="ProviderAuthorizationDecisionRules"/> like every other append.
/// </summary>
public static class ProviderAuthorizationBaseline
{
    public const string PolicyVersion = "1.0.0";

    public const string SeedActorId = "baseline-registry";

    /// <summary>
    /// The instant every baseline decision is effective. Fixed so a projection
    /// is reproducible; it records when the baseline was adopted, not the real
    /// date of a provider's permission.
    /// </summary>
    public static DateTime SeedTimeUtc { get; } =
        new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static string RequestReason =>
        "Seed the code-defined authorization baseline.";

    public static IReadOnlyList<ProviderAuthorizationDecision>
        CreateRegistrySeed()
    {
        return CreateSeed(
            ProviderAuthorizationRegistry.All,
            SeedTimeUtc);
    }

    /// <summary>
    /// Converts legacy records into a decision ledger. Every granted scope
    /// becomes a request and then a grant, so no grant exists without a
    /// recorded request. Provider-level denial, revocation and expiry are
    /// added only when the scope decisions alone do not already project that
    /// summary.
    /// </summary>
    public static IReadOnlyList<ProviderAuthorizationDecision> CreateSeed(
        IEnumerable<ProviderAuthorization> records,
        DateTime seedTimeUtc)
    {
        ArgumentNullException.ThrowIfNull(records);

        var seedTime = ProviderAuthorizationTime.Normalize(
            seedTimeUtc,
            nameof(seedTimeUtc));

        var decisions = new List<ProviderAuthorizationDecision>();

        foreach (var record in records)
        {
            ArgumentNullException.ThrowIfNull(record);

            ProviderAuthorizationPolicy.ValidateProviderId(
                record.ProviderId,
                nameof(records));

            foreach (var scope in Enum.GetValues<ProviderPermissionScope>())
            {
                var scopeRecord = record.Scope(scope);

                switch (scopeRecord.State)
                {
                    case ProviderAuthorizationState.NotEstablished:
                        break;

                    case ProviderAuthorizationState.PermissionRequested:
                        Append(
                            decisions,
                            record.ProviderId,
                            scope,
                            ProviderAuthorizationState.PermissionRequested,
                            null,
                            null,
                            seedTime,
                            request: true);
                        break;

                    case ProviderAuthorizationState.PermissionDenied:
                        Append(
                            decisions,
                            record.ProviderId,
                            scope,
                            ProviderAuthorizationState.PermissionDenied,
                            null,
                            null,
                            seedTime,
                            request: false);
                        break;

                    case ProviderAuthorizationState.PermissionGranted:
                        Append(
                            decisions,
                            record.ProviderId,
                            scope,
                            ProviderAuthorizationState.PermissionRequested,
                            null,
                            null,
                            seedTime,
                            request: true);
                        Append(
                            decisions,
                            record.ProviderId,
                            scope,
                            ProviderAuthorizationState.PermissionGranted,
                            Evidence(scopeRecord.EvidenceReference),
                            scopeRecord.ExpiresAtUtc,
                            seedTime,
                            request: false);
                        break;

                    case ProviderAuthorizationState.PermissionRevoked:
                        Append(
                            decisions,
                            record.ProviderId,
                            scope,
                            ProviderAuthorizationState.PermissionRequested,
                            null,
                            null,
                            seedTime,
                            request: true);
                        Append(
                            decisions,
                            record.ProviderId,
                            scope,
                            ProviderAuthorizationState.PermissionGranted,
                            Evidence(scopeRecord.EvidenceReference),
                            scopeRecord.ExpiresAtUtc,
                            seedTime,
                            request: false);
                        Append(
                            decisions,
                            record.ProviderId,
                            scope,
                            ProviderAuthorizationState.PermissionRevoked,
                            null,
                            null,
                            seedTime,
                            request: false);
                        break;

                    case ProviderAuthorizationState.PermissionExpired:
                        Append(
                            decisions,
                            record.ProviderId,
                            scope,
                            ProviderAuthorizationState.PermissionRequested,
                            null,
                            null,
                            seedTime,
                            request: true);
                        Append(
                            decisions,
                            record.ProviderId,
                            scope,
                            ProviderAuthorizationState.PermissionGranted,
                            Evidence(scopeRecord.EvidenceReference),
                            scopeRecord.ExpiresAtUtc ?? seedTime,
                            seedTime,
                            request: false);
                        break;
                }
            }

            if ((record.State is
                    ProviderAuthorizationState.PermissionDenied or
                    ProviderAuthorizationState.PermissionRevoked or
                    ProviderAuthorizationState.PermissionExpired) &&
                decisions.Count > 0)
            {
                var current = ProviderAuthorizationFold.ProviderState(
                    decisions,
                    record.ProviderId,
                    seedTime);

                if (current != record.State)
                {
                    AppendProviderOverride(
                        decisions,
                        record.ProviderId,
                        record.State,
                        seedTime);
                }
            }
        }

        return decisions;
    }

    private static void AppendProviderOverride(
        List<ProviderAuthorizationDecision> decisions,
        string providerId,
        ProviderAuthorizationState target,
        DateTime seedTime)
    {
        var sequence = decisions.Count + 1;
        var from = ProviderAuthorizationFold.ProviderState(
            decisions,
            providerId,
            seedTime);

        var decision = ProviderAuthorizationDecision.Create(
            DeterministicId($"{providerId}:provider:{target}"),
            sequence,
            providerId,
            scope: null,
            from,
            target,
            PolicyVersion,
            seedTime,
            seedTime,
            AuthorizationActor.SystemSeed(SeedActorId),
            RequestReason,
            previousHash: decisions.Count == 0
                ? null
                : decisions[^1].RecordHash);

        ProviderAuthorizationDecisionRules.ValidateAppend(decisions, decision);
        decisions.Add(decision);
    }

    private static void Append(
        List<ProviderAuthorizationDecision> decisions,
        string providerId,
        ProviderPermissionScope scope,
        ProviderAuthorizationState target,
        EvidenceReference? evidence,
        DateTime? expiresAtUtc,
        DateTime seedTime,
        bool request)
    {
        var sequence = decisions.Count + 1;
        var from = ProviderAuthorizationFold.ScopeState(
            decisions,
            providerId,
            scope,
            seedTime);

        // An expired legacy scope is seeded as a grant that already expired;
        // the expiry must still be after the grant's effective time.
        var effective = seedTime;
        var expiry = expiresAtUtc;
        if (target == ProviderAuthorizationState.PermissionGranted &&
            expiry is { } value &&
            value <= effective)
        {
            expiry = effective.AddTicks(1);
        }

        var decision = ProviderAuthorizationDecision.Create(
            DeterministicId($"{providerId}:{scope}:{target}"),
            sequence,
            providerId,
            scope,
            from,
            target,
            PolicyVersion,
            seedTime,
            effective,
            AuthorizationActor.SystemSeed(SeedActorId),
            request
                ? RequestReason
                : $"Seed the code-defined {target} baseline.",
            evidence,
            expiry,
            previousHash: decisions.Count == 0
                ? null
                : decisions[^1].RecordHash);

        ProviderAuthorizationDecisionRules.ValidateAppend(decisions, decision);
        decisions.Add(decision);
    }

    private static EvidenceReference? Evidence(string? locator)
    {
        return string.IsNullOrWhiteSpace(locator)
            ? null
            : EvidenceReference.FromLegacyText(locator);
    }

    private static string DeterministicId(string key)
    {
        var hash = SHA256.HashData(
            Encoding.UTF8.GetBytes("uam-provider-authorization:" + key));

        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

        return new Guid(bytes).ToString("D");
    }
}
