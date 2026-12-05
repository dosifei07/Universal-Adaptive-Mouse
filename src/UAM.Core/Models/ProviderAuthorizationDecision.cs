using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace UAM.Core.Models;

/// <summary>
/// The kind of document or record that supports an authorization decision.
/// <see cref="LegacyText"/> exists only to grandfather the pre-decision
/// free-text evidence references; it is never required to disappear.
/// </summary>
public enum ProviderEvidenceKind
{
    TermsPage,
    WrittenPermission,
    Ticket,
    Email,
    Contract,
    InternalReview,

    /// <summary>
    /// A free-text reference inherited from the code-defined baseline. Under
    /// policy 1.x it still supports the grant it was recorded with.
    /// </summary>
    LegacyText
}

/// <summary>
/// Whether a human has checked an evidence reference. Verification is always
/// an explicit local action; nothing here fetches a document or a URL.
/// </summary>
public enum ProviderEvidenceVerification
{
    Unknown,
    Verified,
    Rejected,

    /// <summary>
    /// The evidence itself is no longer valid (for example an expired
    /// permission letter). A live grant resting on it projects as expired.
    /// </summary>
    Expired
}

/// <summary>
/// Structured evidence behind one authorization decision. A grant can only be
/// created with a visible locator whose verification is
/// <see cref="ProviderEvidenceVerification.Unknown"/> or
/// <see cref="ProviderEvidenceVerification.Verified"/>.
/// </summary>
public sealed record EvidenceReference
{
    private EvidenceReference()
    {
    }

    public ProviderEvidenceKind Kind { get; private init; }

    /// <summary>Stable URI, document id or ticket key. Never whitespace.</summary>
    public string Locator { get; private init; } = string.Empty;

    public string? Issuer { get; private init; }

    public DateTime? IssuedAtUtc { get; private init; }

    public DateTime? CapturedAtUtc { get; private init; }

    /// <summary>
    /// SHA-256 of the copy UAM holds, as 64 lowercase hexadecimal characters.
    /// Optional because UAM may not be allowed to keep a copy at all.
    /// </summary>
    public string? ContentSha256 { get; private init; }

    public ProviderEvidenceVerification Verification { get; private init; }

    public DateTime? VerifiedAtUtc { get; private init; }

    public string? VerifiedBy { get; private init; }

    public string? Note { get; private init; }

    /// <summary>
    /// True only for evidence that may support a new grant. Rejected and
    /// expired evidence are explicit negatives, not unknowns.
    /// </summary>
    public bool CanSupportGrant =>
        Verification is ProviderEvidenceVerification.Unknown or
            ProviderEvidenceVerification.Verified;

    public static EvidenceReference Create(
        ProviderEvidenceKind kind,
        string locator,
        string? issuer = null,
        DateTime? issuedAtUtc = null,
        DateTime? capturedAtUtc = null,
        string? contentSha256 = null,
        ProviderEvidenceVerification verification =
            ProviderEvidenceVerification.Unknown,
        DateTime? verifiedAtUtc = null,
        string? verifiedBy = null,
        string? note = null)
    {
        if (ProviderAuthorizationText.ContainsOnlyInvisible(locator))
        {
            throw new ArgumentException(
                "Evidence requires a visible locator. Empty, whitespace-only " +
                "and invisible-only values are not evidence.",
                nameof(locator));
        }

        if (contentSha256 is not null && !IsSha256Hex(contentSha256))
        {
            throw new ArgumentException(
                "ContentSha256 must be exactly 64 lowercase hexadecimal " +
                "characters.",
                nameof(contentSha256));
        }

        if (verification == ProviderEvidenceVerification.Verified &&
            verifiedAtUtc is null)
        {
            throw new ArgumentException(
                "Verified evidence requires the time it was verified.",
                nameof(verifiedAtUtc));
        }

        if (verifiedBy is not null &&
            ProviderAuthorizationText.ContainsOnlyInvisible(verifiedBy))
        {
            throw new ArgumentException(
                "VerifiedBy must be a visible identifier when supplied.",
                nameof(verifiedBy));
        }

        return new EvidenceReference
        {
            Kind = kind,
            Locator = locator,
            Issuer = issuer,
            IssuedAtUtc = ProviderAuthorizationTime.NormalizeOrNull(
                issuedAtUtc,
                nameof(issuedAtUtc)),
            CapturedAtUtc = ProviderAuthorizationTime.NormalizeOrNull(
                capturedAtUtc,
                nameof(capturedAtUtc)),
            ContentSha256 = contentSha256,
            Verification = verification,
            VerifiedAtUtc = ProviderAuthorizationTime.NormalizeOrNull(
                verifiedAtUtc,
                nameof(verifiedAtUtc)),
            VerifiedBy = verifiedBy,
            Note = note
        };
    }

    /// <summary>
    /// Grandfathers one existing free-text reference: kind
    /// <see cref="ProviderEvidenceKind.LegacyText"/> and verification
    /// <see cref="ProviderEvidenceVerification.Unknown"/>. This mapping keeps
    /// the UAM Lab and canonical-JSON grants importable after the merge.
    /// </summary>
    public static EvidenceReference FromLegacyText(string locator)
    {
        return Create(
            ProviderEvidenceKind.LegacyText,
            locator,
            verification: ProviderEvidenceVerification.Unknown);
    }

    internal static bool IsSha256Hex(string value)
    {
        if (value.Length != 64)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!char.IsAsciiDigit(character) &&
                character is not (>= 'a' and <= 'f'))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Who recorded an authorization decision.</summary>
public enum ProviderAuthorizationActorKind
{
    /// <summary>The built-in baseline was seeded from code.</summary>
    SystemSeed,

    /// <summary>A one-off migration of existing records.</summary>
    Migration,

    /// <summary>A local operator acting through an explicit command.</summary>
    LocalOperator
}

/// <summary>
/// The actor behind a decision. There is no network or remote-operator kind:
/// every decision is local and attributable.
/// </summary>
public sealed record AuthorizationActor
{
    private AuthorizationActor()
    {
    }

    public ProviderAuthorizationActorKind Kind { get; private init; }

    public string? Id { get; private init; }

    public static AuthorizationActor Create(
        ProviderAuthorizationActorKind kind,
        string? id = null)
    {
        if (id is not null &&
            ProviderAuthorizationText.ContainsOnlyInvisible(id))
        {
            throw new ArgumentException(
                "An actor id must be visible when supplied.",
                nameof(id));
        }

        return new AuthorizationActor { Kind = kind, Id = id };
    }

    public static AuthorizationActor SystemSeed(string id) =>
        Create(ProviderAuthorizationActorKind.SystemSeed, id);

    public static AuthorizationActor Migration(string id) =>
        Create(ProviderAuthorizationActorKind.Migration, id);

    public static AuthorizationActor LocalOperator(string id) =>
        Create(ProviderAuthorizationActorKind.LocalOperator, id);
}

/// <summary>
/// One immutable authorization fact. Decisions are never edited: a correction
/// is a new decision with a later sequence and an optional
/// <see cref="Supersedes"/> reference.
///
/// A <see cref="ProviderPermissionScope"/>-less decision is a provider-level
/// override. Only request, denial, revocation and expiry may be provider
/// level; a grant is always scope specific.
/// </summary>
public sealed record ProviderAuthorizationDecision
{
    /// <summary>
    /// The only policy major this build knows how to evaluate. A decision from
    /// a newer major is reported as unavailable instead of guessed at.
    /// </summary>
    public const int SupportedPolicyMajor = 1;

    private ProviderAuthorizationDecision()
    {
    }

    public string DecisionId { get; private init; } = string.Empty;

    public long Sequence { get; private init; }

    public string ProviderId { get; private init; } = string.Empty;

    /// <summary>Null for a provider-level override, never for a grant.</summary>
    public ProviderPermissionScope? Scope { get; private init; }

    public ProviderAuthorizationState FromState { get; private init; }

    public ProviderAuthorizationState ToState { get; private init; }

    public string PolicyVersion { get; private init; } = string.Empty;

    public DateTime DecidedAtUtc { get; private init; }

    public DateTime EffectiveAtUtc { get; private init; }

    public DateTime? ExpiresAtUtc { get; private init; }

    /// <summary>A reminder only; it never authorizes or denies anything.</summary>
    public DateTime? ReviewDueAtUtc { get; private init; }

    public EvidenceReference? Evidence { get; private init; }

    public AuthorizationActor Actor { get; private init; } =
        AuthorizationActor.Create(ProviderAuthorizationActorKind.SystemSeed);

    public string Reason { get; private init; } = string.Empty;

    public string? Supersedes { get; private init; }

    public string? PreviousHash { get; private init; }

    /// <summary>
    /// SHA-256 over <see cref="ProviderAuthorizationDecisionCanonicalizer"/>
    /// output, including <see cref="PreviousHash"/>.
    /// </summary>
    public string RecordHash { get; private init; } = string.Empty;

    public bool IsProviderLevel => Scope is null;

    public int PolicyMajor
    {
        get
        {
            var firstDot = PolicyVersion.IndexOf('.');
            return int.Parse(
                firstDot < 0 ? PolicyVersion : PolicyVersion[..firstDot],
                CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Validates and creates one decision. The factory enforces the shape of a
    /// decision (identity, dates, evidence, actor rules); the ledger-derived
    /// <see cref="FromState"/> equality is checked by
    /// <see cref="ProviderAuthorizationDecisionRules.ValidateAppend"/>.
    /// </summary>
    public static ProviderAuthorizationDecision Create(
        string decisionId,
        long sequence,
        string providerId,
        ProviderPermissionScope? scope,
        ProviderAuthorizationState fromState,
        ProviderAuthorizationState toState,
        string policyVersion,
        DateTime decidedAtUtc,
        DateTime effectiveAtUtc,
        AuthorizationActor actor,
        string reason,
        EvidenceReference? evidence = null,
        DateTime? expiresAtUtc = null,
        DateTime? reviewDueAtUtc = null,
        string? supersedes = null,
        string? previousHash = null)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (ProviderAuthorizationText.ContainsOnlyInvisible(decisionId))
        {
            throw new ArgumentException(
                "A decision id must be a visible identifier.",
                nameof(decisionId));
        }

        if (sequence < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sequence),
                "Decision sequences start at 1.");
        }

        ProviderAuthorizationPolicy.ValidateProviderId(
            providerId,
            nameof(providerId));

        if (!IsSemanticVersion(policyVersion))
        {
            throw new ArgumentException(
                "PolicyVersion must be a numeric semantic version such as " +
                "'1.0.0'.",
                nameof(policyVersion));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var decided = ProviderAuthorizationTime.Normalize(
            decidedAtUtc,
            nameof(decidedAtUtc));
        var effective = ProviderAuthorizationTime.Normalize(
            effectiveAtUtc,
            nameof(effectiveAtUtc));
        var expires = ProviderAuthorizationTime.NormalizeOrNull(
            expiresAtUtc,
            nameof(expiresAtUtc));
        var reviewDue = ProviderAuthorizationTime.NormalizeOrNull(
            reviewDueAtUtc,
            nameof(reviewDueAtUtc));

        if (previousHash is not null && !EvidenceReference.IsSha256Hex(previousHash))
        {
            throw new ArgumentException(
                "PreviousHash must be null or 64 lowercase hexadecimal " +
                "characters.",
                nameof(previousHash));
        }

        if (supersedes is not null &&
            ProviderAuthorizationText.ContainsOnlyInvisible(supersedes))
        {
            throw new ArgumentException(
                "Supersedes must be a visible decision id when supplied.",
                nameof(supersedes));
        }

        if (scope is null &&
            toState == ProviderAuthorizationState.PermissionGranted)
        {
            throw new InvalidProviderAuthorizationTransitionException(
                "A provider-level decision cannot grant permission; grants " +
                "are always scope specific.");
        }

        if (scope is null &&
            toState is not (
                ProviderAuthorizationState.PermissionRequested or
                ProviderAuthorizationState.PermissionDenied or
                ProviderAuthorizationState.PermissionRevoked or
                ProviderAuthorizationState.PermissionExpired))
        {
            throw new InvalidProviderAuthorizationTransitionException(
                $"A provider-level decision cannot move the summary to " +
                $"{toState}.");
        }

        if (actor.Kind == ProviderAuthorizationActorKind.Migration &&
            toState == ProviderAuthorizationState.PermissionGranted)
        {
            throw new InvalidProviderAuthorizationTransitionException(
                "A migration decision may request, deny, revoke or expire, " +
                "but it may never grant permission. Grants require an " +
                "explicit reviewed decision.");
        }

        ProviderAuthorizationPolicy.ValidateTransition(fromState, toState);

        if (toState == ProviderAuthorizationState.PermissionGranted)
        {
            if (evidence is null)
            {
                throw new InvalidProviderAuthorizationTransitionException(
                    "Granting a scope requires structured evidence.");
            }

            if (ProviderAuthorizationText.ContainsOnlyInvisible(
                    evidence.Locator))
            {
                throw new InvalidProviderAuthorizationTransitionException(
                    "Granting a scope requires a visible evidence locator.");
            }

            // Verification=Expired is allowed on a historical grant: the
            // grant really happened, and the projection reports it as expired
            // without rewriting the decision. Rejected evidence never
            // supports a grant at all.
            if (evidence.Verification ==
                ProviderEvidenceVerification.Rejected)
            {
                throw new InvalidProviderAuthorizationTransitionException(
                    "Rejected evidence cannot support a grant.");
            }

            if (expires is { } expiry && expiry <= effective)
            {
                throw new InvalidProviderAuthorizationTransitionException(
                    "A grant's expiry must be after its effective time.");
            }
        }
        else if (expires is not null)
        {
            throw new InvalidProviderAuthorizationTransitionException(
                "Only a grant may carry an expiry.");
        }

        var decision = new ProviderAuthorizationDecision
        {
            DecisionId = decisionId,
            Sequence = sequence,
            ProviderId = providerId,
            Scope = scope,
            FromState = fromState,
            ToState = toState,
            PolicyVersion = policyVersion,
            DecidedAtUtc = decided,
            EffectiveAtUtc = effective,
            ExpiresAtUtc = expires,
            ReviewDueAtUtc = reviewDue,
            Evidence = evidence,
            Actor = actor,
            Reason = reason,
            Supersedes = supersedes,
            PreviousHash = previousHash
        };

        return decision with
        {
            RecordHash = ProviderAuthorizationDecisionCanonicalizer
                .ComputeRecordHash(decision)
        };
    }

    internal static bool IsSemanticVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var parts = value.Split('.');
        return parts.Length == 3 &&
               parts.All(part =>
                   part.Length > 0 &&
                   part.All(char.IsAsciiDigit) &&
                   (part.Length == 1 || part[0] != '0'));
    }
}

/// <summary>
/// Canonical serialization for the hash chain. The format is deliberately
/// hand-written: JSON property order, escaping, date format and null encoding
/// must never depend on a serializer's defaults.
///
/// Rules:
/// - one JSON object, no whitespace between tokens;
/// - fields in the order listed in <see cref="Serialize"/>;
/// - strings use JSON escapes for quote, backslash and control characters
///   only; every other code point is written literally;
/// - dates are UTC ISO-8601 with seven fractional digits and a literal 'Z';
/// - enums are their invariant names; null is the literal null;
/// - UTF-8 without a byte-order mark;
/// - RecordHash is SHA-256 over that text and is not itself serialized.
/// </summary>
public static class ProviderAuthorizationDecisionCanonicalizer
{
    private const string DateFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    public static string Serialize(ProviderAuthorizationDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        var builder = new StringBuilder(512);

        builder.Append("{\"decisionId\":").Append(Quote(decision.DecisionId));
        builder.Append(",\"sequence\":").Append(
            decision.Sequence.ToString(CultureInfo.InvariantCulture));
        builder.Append(",\"providerId\":").Append(Quote(decision.ProviderId));
        builder.Append(",\"scope\":")
            .Append(decision.Scope is { } scope
                ? Quote(scope.ToString())
                : "null");
        builder.Append(",\"fromState\":")
            .Append(Quote(decision.FromState.ToString()));
        builder.Append(",\"toState\":")
            .Append(Quote(decision.ToState.ToString()));
        builder.Append(",\"policyVersion\":")
            .Append(Quote(decision.PolicyVersion));
        builder.Append(",\"decidedAtUtc\":")
            .Append(Quote(FormatDate(decision.DecidedAtUtc)));
        builder.Append(",\"effectiveAtUtc\":")
            .Append(Quote(FormatDate(decision.EffectiveAtUtc)));
        builder.Append(",\"expiresAtUtc\":")
            .Append(QuoteNullableDate(decision.ExpiresAtUtc));
        builder.Append(",\"reviewDueAtUtc\":")
            .Append(QuoteNullableDate(decision.ReviewDueAtUtc));
        builder.Append(",\"evidence\":");
        AppendEvidence(builder, decision.Evidence);
        builder.Append(",\"actor\":{\"kind\":")
            .Append(Quote(decision.Actor.Kind.ToString()))
            .Append(",\"id\":")
            .Append(QuoteNullable(decision.Actor.Id))
            .Append('}');
        builder.Append(",\"reason\":").Append(Quote(decision.Reason));
        builder.Append(",\"supersedes\":")
            .Append(QuoteNullable(decision.Supersedes));
        builder.Append(",\"previousHash\":")
            .Append(QuoteNullable(decision.PreviousHash));
        builder.Append('}');

        return builder.ToString();
    }

    public static string ComputeRecordHash(
        ProviderAuthorizationDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        var bytes = Encoding.UTF8.GetBytes(Serialize(decision));
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal static string FormatDate(DateTime value)
    {
        return value
            .ToUniversalTime()
            .ToString(DateFormat, CultureInfo.InvariantCulture);
    }

    private static void AppendEvidence(
        StringBuilder builder,
        EvidenceReference? evidence)
    {
        if (evidence is null)
        {
            builder.Append("null");
            return;
        }

        builder.Append("{\"kind\":").Append(Quote(evidence.Kind.ToString()));
        builder.Append(",\"locator\":").Append(Quote(evidence.Locator));
        builder.Append(",\"issuer\":").Append(QuoteNullable(evidence.Issuer));
        builder.Append(",\"issuedAtUtc\":")
            .Append(QuoteNullableDate(evidence.IssuedAtUtc));
        builder.Append(",\"capturedAtUtc\":")
            .Append(QuoteNullableDate(evidence.CapturedAtUtc));
        builder.Append(",\"contentSha256\":")
            .Append(QuoteNullable(evidence.ContentSha256));
        builder.Append(",\"verification\":")
            .Append(Quote(evidence.Verification.ToString()));
        builder.Append(",\"verifiedAtUtc\":")
            .Append(QuoteNullableDate(evidence.VerifiedAtUtc));
        builder.Append(",\"verifiedBy\":")
            .Append(QuoteNullable(evidence.VerifiedBy));
        builder.Append(",\"note\":").Append(QuoteNullable(evidence.Note));
        builder.Append('}');
    }

    private static string QuoteNullableDate(DateTime? value) =>
        value is { } date ? Quote(FormatDate(date)) : "null";

    private static string QuoteNullable(string? value) =>
        value is null ? "null" : Quote(value);

    /// <summary>
    /// Minimal deterministic JSON string escaping: quote, backslash, the
    /// short control escapes and \u00xx for other control characters. Non-ASCII
    /// code points are preserved literally, so the same decision produces the
    /// same bytes on every platform.
    /// </summary>
    private static string Quote(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');

        foreach (var rune in value.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (rune.Value < 0x20)
                    {
                        builder.Append("\\u").Append(
                            rune.Value.ToString(
                                "x4",
                                CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(rune.ToString());
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}

/// <summary>
/// The single definition of "the state just before this decision". Both the
/// baseline seed and append validation call this code, so a decision can never
/// be validated against a state some other component invented.
/// </summary>
public static class ProviderAuthorizationFold
{
    /// <summary>
    /// The scope state at <paramref name="asOf"/>, honouring the projection's
    /// knowledge rule: a decision counts only when it is both effective and
    /// already decided.
    /// </summary>
    public static ProviderAuthorizationState ScopeState(
        IEnumerable<ProviderAuthorizationDecision> decisions,
        string providerId,
        ProviderPermissionScope scope,
        DateTime asOf,
        long? beforeSequence = null)
    {
        var utc = ProviderAuthorizationTime.Normalize(asOf, nameof(asOf));
        return ProjectScope(
            decisions,
            providerId,
            scope,
            utc,
            utc,
            beforeSequence);
    }

    /// <summary>
    /// The state used to validate a new decision: the same fold, cut off at the
    /// candidate's sequence, effective time and decision time.
    /// </summary>
    public static ProviderAuthorizationState ScopeStateAt(
        IEnumerable<ProviderAuthorizationDecision> decisions,
        string providerId,
        ProviderPermissionScope scope,
        DateTime effectiveAtUtc,
        DateTime decidedAtUtc,
        long? beforeSequence)
    {
        var effective = ProviderAuthorizationTime.Normalize(
            effectiveAtUtc,
            nameof(effectiveAtUtc));
        var decided = ProviderAuthorizationTime.Normalize(
            decidedAtUtc,
            nameof(decidedAtUtc));

        return ProjectScope(
            decisions,
            providerId,
            scope,
            effective,
            decided,
            beforeSequence);
    }

    /// <summary>
    /// The provider summary at a point in time, applying the same precedence
    /// and provider-level override rules as the evaluator.
    /// </summary>
    public static ProviderAuthorizationState ProviderState(
        IEnumerable<ProviderAuthorizationDecision> decisions,
        string providerId,
        DateTime asOf,
        long? beforeSequence = null)
    {
        var utc = ProviderAuthorizationTime.Normalize(asOf, nameof(asOf));
        var applicable = Applicable(
            decisions,
            providerId,
            utc,
            utc,
            beforeSequence);

        return Summarize(applicable, utc);
    }

    internal static ProviderAuthorizationState ProjectScope(
        IEnumerable<ProviderAuthorizationDecision> decisions,
        string providerId,
        ProviderPermissionScope scope,
        DateTime cutoffEffective,
        DateTime cutoffDecided,
        long? beforeSequence)
    {
        var state = ProviderAuthorizationState.NotEstablished;
        EvidenceReference? evidence = null;
        DateTime? expires = null;

        foreach (var decision in Applicable(
                     decisions,
                     providerId,
                     cutoffEffective,
                     cutoffDecided,
                     beforeSequence)
                 .Where(x => x.Scope == scope))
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

        return ApplyEvidenceAndExpiry(
            state,
            evidence,
            expires,
            cutoffEffective);
    }

    internal static ProviderAuthorizationState Summarize(
        IReadOnlyList<ProviderAuthorizationDecision> applicable,
        DateTime asOf)
    {
        var providerDecisions = applicable
            .Where(x => x.IsProviderLevel)
            .OrderBy(x => x.EffectiveAtUtc)
            .ThenBy(x => x.Sequence)
            .ToList();

        var terminal = providerDecisions
            .LastOrDefault(x => x.ToState is
                ProviderAuthorizationState.PermissionDenied or
                ProviderAuthorizationState.PermissionRevoked or
                ProviderAuthorizationState.PermissionExpired);

        if (terminal is not null)
        {
            return terminal.ToState;
        }

        var scopeStates = Enum.GetValues<ProviderPermissionScope>()
            .Select(scope =>
            {
                var state = ProviderAuthorizationState.NotEstablished;
                EvidenceReference? evidence = null;
                DateTime? expires = null;

                foreach (var decision in applicable.Where(
                             x => x.Scope == scope))
                {
                    state = decision.ToState;

                    if (decision.ToState ==
                        ProviderAuthorizationState.PermissionGranted)
                    {
                        evidence = decision.Evidence;
                        expires = decision.ExpiresAtUtc;
                    }
                }

                return ApplyEvidenceAndExpiry(
                    state,
                    evidence,
                    expires,
                    asOf);
            })
            .ToList();

        if (scopeStates.Contains(ProviderAuthorizationState.PermissionGranted))
        {
            return ProviderAuthorizationState.PermissionGranted;
        }

        if (scopeStates.Contains(ProviderAuthorizationState.PermissionRevoked))
        {
            return ProviderAuthorizationState.PermissionRevoked;
        }

        if (scopeStates.Contains(ProviderAuthorizationState.PermissionExpired))
        {
            return ProviderAuthorizationState.PermissionExpired;
        }

        if (scopeStates.Contains(ProviderAuthorizationState.PermissionDenied))
        {
            return ProviderAuthorizationState.PermissionDenied;
        }

        if (scopeStates.Contains(
                ProviderAuthorizationState.PermissionRequested))
        {
            return ProviderAuthorizationState.PermissionRequested;
        }

        // A provider-level request is neutral: it only describes a provider
        // that has no scope decision at all.
        if (applicable.All(x => x.IsProviderLevel) &&
            providerDecisions.Any(x => x.ToState ==
                ProviderAuthorizationState.PermissionRequested))
        {
            return ProviderAuthorizationState.PermissionRequested;
        }

        return ProviderAuthorizationState.NotEstablished;
    }

    /// <summary>
    /// A live grant whose evidence is rejected is denied; evidence that has
    /// expired makes the grant expired. No evidence date is invented: the
    /// negative verification applies from the grant's own effective time.
    /// </summary>
    internal static ProviderAuthorizationState ApplyEvidenceAndExpiry(
        ProviderAuthorizationState state,
        EvidenceReference? evidence,
        DateTime? expiresAtUtc,
        DateTime asOf)
    {
        if (state != ProviderAuthorizationState.PermissionGranted)
        {
            return state;
        }

        if (evidence is null)
        {
            return ProviderAuthorizationState.PermissionDenied;
        }

        return evidence.Verification switch
        {
            ProviderEvidenceVerification.Rejected =>
                ProviderAuthorizationState.PermissionDenied,
            ProviderEvidenceVerification.Expired =>
                ProviderAuthorizationState.PermissionExpired,
            _ => expiresAtUtc is { } expiry && expiry <= asOf
                ? ProviderAuthorizationState.PermissionExpired
                : ProviderAuthorizationState.PermissionGranted
        };
    }

    internal static IReadOnlyList<ProviderAuthorizationDecision> Applicable(
        IEnumerable<ProviderAuthorizationDecision> decisions,
        string providerId,
        DateTime cutoffEffective,
        DateTime cutoffDecided,
        long? beforeSequence)
    {
        ArgumentNullException.ThrowIfNull(decisions);

        return decisions
            .Where(x =>
                (beforeSequence is null || x.Sequence < beforeSequence) &&
                string.Equals(
                    x.ProviderId,
                    providerId,
                    StringComparison.OrdinalIgnoreCase) &&
                x.EffectiveAtUtc <= cutoffEffective &&
                x.DecidedAtUtc <= cutoffDecided)
            .OrderBy(x => x.EffectiveAtUtc)
            .ThenBy(x => x.Sequence)
            .ToList();
    }
}

/// <summary>
/// Append validation for a decision that is about to enter a ledger. It checks
/// the one ledger-derived fact a caller cannot be trusted with: the state the
/// decision claims it started from.
/// </summary>
public static class ProviderAuthorizationDecisionRules
{
    /// <summary>
    /// Validates <paramref name="candidate"/> against every decision already in
    /// the ledger. The sequence must move strictly forward, and
    /// <see cref="ProviderAuthorizationDecision.FromState"/> must equal the
    /// projection at the candidate's effective time over earlier sequences.
    /// </summary>
    public static void ValidateAppend(
        IReadOnlyList<ProviderAuthorizationDecision> existing,
        ProviderAuthorizationDecision candidate)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(candidate);

        var maxSequence = existing.Count == 0
            ? 0
            : existing.Max(x => x.Sequence);

        if (candidate.Sequence <= maxSequence)
        {
            throw new InvalidProviderAuthorizationTransitionException(
                $"Decision sequence {candidate.Sequence} does not follow " +
                $"the ledger's last sequence {maxSequence}.");
        }

        if (candidate.Scope is { } scope)
        {
            var current = ProviderAuthorizationFold.ScopeStateAt(
                existing,
                candidate.ProviderId,
                scope,
                candidate.EffectiveAtUtc,
                candidate.DecidedAtUtc,
                candidate.Sequence);

            if (current != candidate.FromState)
            {
                throw new InvalidProviderAuthorizationTransitionException(
                    $"Decision claims to start {scope} at " +
                    $"{candidate.FromState}, but the ledger projects " +
                    $"{current} at {candidate.EffectiveAtUtc:O}.");
            }

            return;
        }

        var providerState = ProviderAuthorizationFold.ProviderState(
            existing,
            candidate.ProviderId,
            candidate.EffectiveAtUtc,
            candidate.Sequence);

        if (providerState != candidate.FromState)
        {
            throw new InvalidProviderAuthorizationTransitionException(
                $"Provider-level decision claims to start at " +
                $"{candidate.FromState}, but the ledger projects " +
                $"{providerState} at {candidate.EffectiveAtUtc:O}.");
        }
    }
}
