# Provider authorization

UAM's provider terms record says what a provider's public position is. This
document describes the separate, provider-specific authorization record that
decides what UAM is allowed to do with that provider's data.

Authorization is **per provider** and **per scope**. A grant for one provider
or one scope never carries over to another. A missing, unknown, expired,
revoked or ambiguous record fails closed.

## Distinction from participant consent

Provider authorization is not participant consent. Provider authorization is a
terms/governance decision about a data source. Participant consent is an
individual's agreement to take part in a study. A study may require both, but
one does not imply the other.

## States

| State | Meaning |
|---|---|
| `NotEstablished` | No authorization decision has been recorded. This is not a denial and not a permission request. Import and collection stay blocked. |
| `PermissionRequested` | UAM has asked for permission, or the terms are ambiguous. Nothing is granted. |
| `PermissionGranted` | Documented permission exists for the recorded scope(s). The grant may still expire or be revoked. |
| `PermissionDenied` | Permission was explicitly refused. No integration may proceed. |
| `PermissionRevoked` | A previous grant was withdrawn. Future actions fail closed; historical research data is not silently promoted. |
| `PermissionExpired` | A previous grant passed its expiry. It is treated as unauthorized until re-reviewed. |

The states are deliberately explicit. In particular, `NotEstablished` is never
displayed as "denied", and `PermissionRequested` is never displayed as
"granted".

## Scopes

| Scope | What it permits |
|---|---|
| `ResearchCollection` | Collecting new research data from the provider. |
| `AutomatedExtraction` | Running automated extraction against files or telemetry the provider emits. |
| `LocalResearchStorage` | Keeping research data in local research storage. |
| `CanonicalTrainingImport` | Importing observations into UAM's canonical training store. |
| `Redistribution` | Publishing, sharing or otherwise redistributing the data. |

Each scope has its own state, evidence reference, decision date, optional review
date, optional expiry and optional revocation date. An authorization for
research collection does not imply local storage, automated extraction or
canonical import.

## Default records

The registry lives in `src/UAM.Core/Models/ProviderAuthorization.cs`.

| Provider | State | Granted scopes | Notes |
|---|---|---|---|
| UAM Lab | `PermissionGranted` | research collection, local research storage, canonical training import | First-party capture. Redistribution and automated extraction are not established. |
| Training JSON import | `PermissionGranted` | local research storage, canonical training import | UAM's own canonical format. Extraction and redistribution are not established. |
| Aimlabs | `PermissionRequested` | none by default | Research only. A local Experimental Mode acknowledgement can supply an audited import override; the registry record itself is unchanged. |
| KovaaK's | `NotEstablished` | none | No review recorded. This is not a denial. |
| Other training providers | `PermissionRequested` | none | Placeholder; each provider needs its own review. |
| Riot Games telemetry | `PermissionDenied` | none | Terms do not permit the integration. |

The Aimlabs and KovaaK's records are independent. Changing either record cannot
change the other.

## Enforcement

Canonical import checks three things in order:

1. the provider import policy. The default is exactly
   `ProviderDefinition.CanIntegrate`; the only alternative shipped is
   `ExperimentalProviderImportPolicy`, which admits Aimlabs only while the user
   has enabled Experimental Mode and acknowledged its warning. It never admits
   a `NotPermitted` provider;
2. that the authorization record returned for this provider belongs to the
   exact provider being imported (provider ids compared with
   `OrdinalIgnoreCase`; null, empty, whitespace-padded and mismatched ids are
   rejected);
3. a live, evidence-backed `CanonicalTrainingImport` grant in that provider's
   own authorization record. With Experimental Mode on, the Aimlabs record is
   produced by an audited local transition whose evidence is the stored
   acknowledgement; with it off, the baseline record is used unchanged.

The checks run before the store is created or any observation is written. If
the record is missing, cannot be loaded, belongs to another provider, expired,
revoked, ambiguous, not granted or lacks evidence, the import throws
`ProviderNotAuthorizedException` and writes nothing. Terms looking acceptable
is therefore not sufficient on its own.

Import, `ProviderHealthService` and the Integrations page read authorization
through `IProviderAuthorizationStore` (implemented by
`CodeDefinedProviderAuthorizationStore`), so they cannot disagree. A store
failure fails closed: the importer treats the record as absent and never falls
back to the built-in baseline grants. `ProviderHealthService` reports such a
failure, and a record that does not belong to the provider, as `Unavailable`
rather than an ordinary "not connected" state.

The Integrations page distinguishes an authorization record that was not
supplied from one that was intentionally looked up. A snapshot with no record
(other than the page's own baseline lookup) renders `Authorization: unavailable`
with `none` authorized scopes and `not permitted` capabilities; it never
reloads a baseline grant to fill the gap.

### Grant evidence

`ProviderScopeAuthorization` and `ProviderAuthorization` can only be created
through their validated `Create` factories; they have no public constructor or
public initializer. A `PermissionGranted` scope requires a visible evidence
reference: empty, whitespace-only and invisible-only values (including U+200B
ZERO WIDTH SPACE, U+FEFF and other Unicode format characters) are rejected, and
the import policy re-checks that evidence defensively. A lost, forged or
invisible evidence reference therefore cannot authorize anything.

Provider ids are validated the same way. Identifiers are never trimmed or
Unicode-normalised; an id containing whitespace, control or format characters
is rejected rather than silently rewritten into a different identity.

A `PermissionDenied` provider summary cannot contain a granted scope record.
`PermissionRevoked` and `PermissionExpired` may keep a historical granted scope
so the original evidence is not rewritten; `EffectiveState` returns the
terminal state and such a record never authorizes an import.

### Dates and collections

Authorization dates must be explicit UTC or local values; ambiguous
(`DateTimeKind.Unspecified`) and sentinel (`default`, `DateTime.MaxValue`)
values are rejected, and local values are stored as UTC. The scope map and
audit list are copied into read-only collections at construction, and every
scope record must match its dictionary key.

Provider summaries are derived from the scope map with the precedence
`Granted`, `Revoked`, `Expired`, `Denied`, `Requested`, `NotEstablished`.
Provider-level revocation and expiry are preserved over the scope summary. The
UI shows active, pending, expired and revoked scopes separately, so an
expired-only or revoked-only record never displays `PermissionGranted`.

The research pipeline is separately scoped. An Aimlabs research document can be
written for inspection as research data, but it cannot be converted to a
canonical `TrainingDocument` and cannot be imported. Existing Aimlabs research
observations are not promoted by this change. Experimental Mode can admit a
canonical Aimlabs document that the user already has; it does not make replay
movement canonical because outcomes and signed error remain undecoded. See
[`experimental-mode.md`](experimental-mode.md).

## Transitions and audit

`ProviderAuthorizationPolicy.Transition` is the only supported way to change a
scope. It validates the transition, requires an evidence reference before a
grant, and appends an immutable audit entry with:

- timestamp and provider id;
- scope;
- previous and next state;
- evidence reference;
- reason for the change.

Allowed transitions:

```text
NotEstablished    -> PermissionRequested | PermissionDenied
PermissionRequested -> PermissionGranted | PermissionDenied
PermissionGranted -> PermissionRevoked | PermissionExpired
PermissionDenied  -> PermissionRequested
PermissionRevoked -> PermissionRequested
PermissionExpired -> PermissionRequested
```

There is no bulk "grant all" operation and no transition that skips a recorded
request. Dates are optional in the model because an unknown date must remain
unknown; the code does not invent one.

## Adding a new provider

1. Add a `ProviderDefinition` to `ProviderRegistry` with a unique id and an
   honest maturity/terms position. A new provider starts at
   `TermsPosition.NotEstablished` unless a review has actually happened.
2. Add its own `ProviderAuthorization` record. Do not copy another provider's
   scopes or reuse another provider id.
3. Leave every scope `NotEstablished` until evidence exists.
4. Record a request before granting anything. A grant requires an evidence
   reference; add review/expiry dates when the evidence has them.
5. Keep `CanonicalTrainingImport` ungranted until that specific permission is
   documented. A research grant is not enough.
6. Add tests proving the new provider is independent and fails closed while
   incomplete.

## Authorization lifecycle (current classification)

This branch implements a **code-defined authorization baseline**, not an
operational authorization system. The reasons:

- Records in `ProviderAuthorizationRegistry` are the only authorization data.
  `IProviderAuthorizationStore` is read-only and exposes no approve, grant or
  revoke operation.
- There is no persistence of authorization transitions. Audit entries exist on
  a record produced by `ProviderAuthorizationPolicy.Transition`, but they live
  only in that object; a process restart returns to the baseline.
- No database schema or migration is added. The existing `uam.db` schema,
  including v0.4 registration data, is unchanged and remains compatible.
- The Integrations page has no approval or revocation controls. It reports the
  recorded policy only, so nothing in the UI suggests an operational approval
  that would not survive a restart.

Persistence was deliberately deferred: silently persisting a transition in the
same database as study data would mix governance state into research storage
without an audited migration, backup and recovery story. Adding an
`IProviderAuthorizationStore` now keeps every reader on one seam, so a future
persistent implementation can replace
`CodeDefinedProviderAuthorizationStore` without changing import, health or UI
call sites. Any such implementation must write the transition and its audit
entry atomically, fail closed when a read or write fails, and ship as a documented, additive migration.

## User interface

The Integrations page lists each provider with its authorization state,
authorized scopes, pending scopes, expired scopes, revoked scopes, evidence
reference, review date, and whether research collection and canonical training
import are currently permitted. There is no approval button: the page reports
recorded policy and cannot bypass evidence or governance checks. If an
authorization record cannot be supplied, the page says `unavailable` and shows
no permitted scope; it does not substitute the code-defined baseline.

## Resolution of the step 1-3 design decisions

This section resolves the open questions in the next-generation architecture
design before any code for steps 1-3 was written. Steps 1-3 add an evaluation
seam only:

- an explicit `asOf`/`TimeProvider` on every authorization read;
- immutable `ProviderAuthorizationDecision` and `EvidenceReference` records;
- `ProviderAuthorizationEvaluator`, which projects a decision ledger at an
  explicit instant, plus parity and golden-vector tests.

No persistence, no CLI, no UI write controls, no new package and no `uam.db`
change are part of this increment. The evaluator is not wired into import,
health or the Integrations page, so it cannot change a current authorization
outcome.

### 1. Seed versus transitions

**The seed uses a request and then a grant.** There is no code-baseline
exemption. `ProviderAuthorizationBaseline` converts each legacy record into
ordinary decisions: a granted scope becomes `PermissionRequested` followed by
`PermissionGranted`; a requested scope becomes one request; a denied scope
becomes one denial; a scope that was never established produces no decision
and projects as `NotEstablished`.

`ProviderAuthorizationDecision.Create` therefore refuses a grant whose
`FromState` is not `PermissionRequested`, and the seed is validated by
`ProviderAuthorizationDecisionRules.ValidateAppend` exactly like any other
append. This keeps the invariant that no grant exists without a recorded
request, and it means the baseline can be replayed as history rather than
treated as a privileged special case. The fixed seed instant is
`ProviderAuthorizationBaseline.SeedTimeUtc`; it is a deterministic convention
for ordering the baseline, not the real date of a provider's permission.

### 2. Migration decisions may never grant

The actor on every decision is explicit (`SystemSeed`, `Migration` or
`LocalOperator`). `ProviderAuthorizationDecision.Create` rejects
`ToState == PermissionGranted` when the actor is `Migration`. A migration may
request, deny, revoke or expire; it may not create permission. This is enforced
in the factory, not in a caller, so a future migration cannot forget the rule.
The baseline uses `SystemSeed`; interactive grants will use `LocalOperator`
once the admin CLI exists (step 7).

### 3. One definition of `FromState`

`FromState` is validated against exactly one definition:
`ProviderAuthorizationFold.ScopeStateAt`. It projects the state at the
candidate's `EffectiveAtUtc` over decisions with an earlier sequence for the
same provider and scope, where a decision counts only when its
`EffectiveAtUtc <= candidate.EffectiveAtUtc` and its
`DecidedAtUtc <= candidate.DecidedAtUtc`. Provider-level decisions use the
projected summary through `ProviderAuthorizationFold.ProviderState`.

`ProviderAuthorizationDecisionRules.ValidateAppend` also rejects a sequence
that does not move strictly forward. A mismatch rejects the append with
`InvalidProviderAuthorizationTransitionException`; the ledger never guesses
which state a writer saw. The factory checks the allowed transition table
first, then the ledger projection checks that the claimed starting state is
true.

### 4. Provider-level requests and expired evidence

A provider-level `PermissionRequested` decision is neutral. It never
authorizes anything, never changes a scope's state, and never overrides a
scope decision. It only describes a provider that has no scope decision at
all: such a provider projects as `PermissionRequested` instead of
`NotEstablished`.

Provider-level `PermissionDenied`, `PermissionRevoked` and
`PermissionExpired` are terminal overrides. The last one by
(`EffectiveAtUtc`, `Sequence`) sets the provider summary, which denies
authorization, while the historical scope states and their evidence remain
visible. Provider-level grants are rejected: a grant is always scope specific.

Evidence verification is part of the projection, never a rewrite of the
decision. Under policy 1.x, `Unknown` and `Verified` can support a live grant;
`Rejected` evidence is refused when a grant is created, and a grant recorded
with `Expired` evidence is historical, not live. If a recorded grant carries
`Rejected` evidence (only possible from an imported or forged ledger), the
scope projects as `PermissionDenied`; if it carries `Expired` evidence, the
scope projects as `PermissionExpired`. No date is inferred from the evidence
and the original decision is preserved. A grant's own `ExpiresAtUtc` is also
derived at projection time (`<= asOf`), with no expiry decision written.

### 5. Canonical hash serialization

`ProviderAuthorizationDecisionCanonicalizer` is the only serializer used for
hashing. Its rules are:

- one JSON object with no whitespace between tokens;
- fields in this order: `decisionId`, `sequence`, `providerId`, `scope`,
  `fromState`, `toState`, `policyVersion`, `decidedAtUtc`, `effectiveAtUtc`,
  `expiresAtUtc`, `reviewDueAtUtc`, `evidence`, `actor`, `reason`,
  `supersedes`, `previousHash`;
- `evidence` is either `null` or an object with `kind`, `locator`, `issuer`,
  `issuedAtUtc`, `capturedAtUtc`, `contentSha256`, `verification`,
  `verifiedAtUtc`, `verifiedBy`, `note`;
- `actor` is an object with `kind` and `id`;
- strings escape only quote, backslash, `\b`, `\f`, `\n`, `\r`, `\t` and
  other control characters as `\u00xx`; every other code point is literal;
- dates are UTC ISO-8601 with seven fractional digits, for example
  `2026-12-04T12:00:00.0000000Z`;
- enums are their invariant names, and a null value is the literal `null`;
- bytes are UTF-8 without a byte-order mark;
- `RecordHash` is the lowercase hexadecimal SHA-256 of that text and is not
  itself serialized into it.

`ProviderAuthorizationEvaluatorTests.Canonical_Hash_MatchesGoldenVector` fixes
one decision to the exact canonical text
(517 characters) and to the hash
`0388e1ba4c6511d5c76f0c17e033e3816d35238324570226659518c3a7649bd0`.
Changing field order, escaping, date format or null encoding breaks that test.

### 6. Explicit lookup result

A nullable store result conflated "no decision" with "could not read". The
evaluator replaces that with `ProviderAuthorizationLookup`:

- `Found(projection)`;
- `NotEstablished(providerId)` for an invalid or unknown provider id;
- `Unavailable(providerId, reason)` for a duplicate decision id, a broken
  hash chain, a non-increasing sequence or a policy major newer than
  `ProviderAuthorizationDecision.SupportedPolicyMajor`.

`ProviderAuthorizationLookup.Projection` is non-null only for `Found`, so a
caller cannot accidentally treat `Unavailable` as an ordinary absence.
`IsAuthorized` and `EffectiveState` return the fail-closed value for both
non-found results. `IProviderAuthorizationStore.Find` remains nullable during
steps 1-3 because it still serves only the code-defined baseline and changing
it would alter `ImportService`'s existing check order and exception surface.
The explicit result is the contract for every evaluator caller; the store
contract moves to it when persistence lands (step 5), together with the
`Unavailable` reason for a failed read.

### Other decisions recorded

- **Separate database:** the ledger will live in `provider-authorization.db`,
  not `uam.db`. Steps 1-3 create neither file nor schema.
- **Legacy evidence:** existing free-text references stay
  `Kind=LegacyText`, `Verification=Unknown`, so UAM Lab and canonical JSON
  remain importable under policy 1.x. They are not silently upgraded.
- **Admin surface:** a local CLI comes before any desktop admin screen. Steps
  1-3 add neither.
- **Policy versions:** each decision pins the policy version that produced
  it; current rules still control enforcement. The evaluator refuses a
  decision from a newer major instead of guessing.
- **Expiry:** expiry is derived from `ExpiresAtUtc` at projection time; no
  synthetic expiry decision is written.
- **Branch:** the permissions branch was pushed and merged into `main` before
  this work, so steps 1-3 sit on the merged baseline.
- **UAM Lab when the ledger is unavailable:** it stays blocked. The evaluator
  has no baseline fallback, and a broken ledger makes every lookup
  `Unavailable`. Recovery (design step 8) is not part of this increment, so
  the conservative behavior is the only one implemented.
- **Hash chain scope:** only the evaluator's integrity check and the canonical
  format are in scope now. Persistence, triggers, anti-rollback markers and
  audit export remain design steps 5-8 and are not implemented here.

### Tests for steps 1-3

`tests/UAM.Desktop.Tests/ProviderAuthorizationEvaluatorTests.cs` covers the
parity oracle (every registry provider and scope, summary, authorized, pending,
expired and revoked lists), the canonical golden vector, append validation,
migration-grant rejection, provider-level request and denial, evidence
rejection and expiry, derived grant expiry and the explicit lookup results. It
asserts in every case that Aimlabs is `PermissionRequested`, KovaaK's is
`NotEstablished` and Riot is `PermissionDenied`. The existing
`ProviderAuthorizationTests` are not modified and must keep passing.

### Verification run (2026-12-05)

- The v1.0 stable release passes **644 tests, 0 failed** (77 AdaptiveEngine, 2
  Cli, 436 Desktop, 113 Research, 16 Input). Experimental-mode tests cover
  Aimlabs gating, the `NotPermitted` refusal, the audited override and a
  crafted-settings file; input tests cover normalization, telemetry, the three
  modes and the no-engine-reference boundary.
- Before the v1.0 increment, `dotnet test UAM.slnx` on the permissions branch
  tip passed **619 tests, 0 failed** (77 AdaptiveEngine, 2 Cli, 427 Desktop,
  113 Research). The authorization-filtered subset passed 54/54. That working
  tree also had 11 uncommitted directional-bias-map tests, giving 630 when
  included.
- The Integrations page was opened in the running desktop app. Aimlabs rendered
  `Authorization: permission requested`, KovaaK's `Authorization: not
  established` and Riot `Authorization: permission denied`; UAM Lab rendered a
  live granted import scope. No provider card is colour-coded green merely for
  being available.
- Forwarding an injected clock past an expiry denied canonical import with
  `PermissionExpired`, wrote no observations, and the same clock made the
  authorization view show `Authorization: expired` with the scope listed under
  expired. Moving the clock *before* a grant's decision still imported through
  the legacy record path: the clock-anomaly (`now < lastDecidedAtUtc - skew`)
  denial in T6 is not implemented.
- A one-byte hash tamper made the evaluator return `Unavailable` with
  "does not match its recorded hash". Duplicate decision ids and broken chains
  are also `Unavailable`. This is evaluator-only: it is not wired into import.
- Rollback detection, SQLite `UPDATE`/`DELETE` triggers, durable concurrent
  writers and disable-after-revocation behaviour cannot be exercised yet.
  Steps 5-8 (SQLite ledger, high-water rollback marker, admin CLI, policy 2.0)
  are not implemented; there is no `provider-authorization.db` and no
  persistence enable/disable switch.

## Step 4: in-memory append-only ledger (opt-in)

Step 4 adds `InMemoryProviderAuthorizationLedger` in
`src/UAM.Core/Models/ProviderAuthorizationLedger.cs`. It is **opt-in and not
the default authorization source**: nothing in UAM constructs it, and import,
`ProviderHealthService`, `AppComposition` and the Integrations page still
resolve records through `CodeDefinedProviderAuthorizationStore`. No SQLite
database, CLI command, UI write control, new package or `uam.db` change is part
of this increment, and `ImportService` is not switched to the evaluator.

The writer exposes one append for both scope-level decisions and
provider-level overrides. A null scope records a provider-level request,
denial, revocation or expiry; a provider-level grant is rejected by the
decision factory because a grant is always scope specific. Under a single
per-ledger monitor it derives, rather than accepts from the caller, the three
facts a caller cannot be trusted with:

- `sequence`: the tail's sequence plus one;
- `previousHash`: the tail's `RecordHash`;
- `FromState`: `ProviderAuthorizationFold.ScopeStateAt` at the candidate's
effective and decided instants for a scope decision, or
  `ProviderAuthorizationFold.ProviderState` for a provider-level override.

`ProviderAuthorizationDecisionRules.ValidateAppend` then re-checks the sequence
and the projected start state before the decision is published. A disallowed
transition, missing grant evidence, a clock anomaly or an integrity failure
throws `InvalidProviderAuthorizationTransitionException` and changes nothing.
`Snapshot()` returns an evaluator over a copy of the decisions, so a snapshot
taken before an append never reflects it. For a provider-level append the
derived `FromState` is the projected provider summary
(`ProviderAuthorizationFold.ProviderState`) rather than a scope state; a
terminal override denies authorization while the historical scope states and
their evidence remain visible.

### One step numbering

This is the only numbering used from now on. Earlier text that says "steps
1-3" means rows 1-3; "step 7" is the local admin CLI and "step 8" is policy
2.0 plus recovery.

| Step | Content | State |
|---|---|---|
| 1 | Explicit `asOf`/`TimeProvider` and immutable decisions | done |
| 2 | Evaluator projection, registry parity and golden vector | done |
| 3 | Baseline seed, append validation, canonical hash, explicit lookup | done |
| 4 | In-memory append-only ledger and differential/contract tests | this increment |
| 5 | Durable SQLite ledger in `provider-authorization.db`, the writer transaction and the clock-skew recovery command | not started |
| 6 | High-water anti-rollback marker, triggers and audit export | not started |
| 7 | Local admin CLI (approve, revoke, export) | not started |
| 8 | Policy 2.0 and recovery tooling | not started |

### Writer transaction model (step 5 contract)

The in-memory writer is one monitor around: read the tail, derive the
sequence/previous hash/`FromState`, build and validate the decision, append.
Step 5 must reproduce that whole boundary inside one SQLite `BEGIN IMMEDIATE`
transaction:

```text
BEGIN IMMEDIATE;
  SELECT sequence, record_hash FROM decisions
    ORDER BY sequence DESC LIMIT 1;
  -- project FromState at the candidate's effective/decided instants
  -- create and validate the decision (sequence, previous hash, FromState)
  INSERT INTO decisions (... sequence, previous_hash, record_hash ...);
COMMIT;
```

`BEGIN IMMEDIATE` takes the write lock up front, so two processes cannot both
read the same tail and then race to append; a deferred transaction that only
upgrades on insert can return `SQLITE_BUSY` after the check. The tail read, the
`FromState` check, the previous hash, the sequence assignment and the insert
are all inside the one transaction, and no `SELECT MAX(sequence) + 1` may run
outside it. The caller never supplies `FromState`, `sequence` or
`previousHash`. A failure rolls the transaction back, so a partial or unhashed
row is never visible, and `INSERT` remains the only mutation: no `UPDATE`, no
`DELETE`, no rewriting of an existing decision.

### Clock-skew recovery command (step 5)

Step 5 also ships the persistent recovery command; it is no longer part of the
step 7 CLI:

```text
uam auth clock-skew acknowledge --observed <ISO-8601-UTC> --reason "<text>"
```

It must reject an implausible `--observed` time, re-base the stored high-water
clock floor, record an audited `LocalOperator` action, and grant, deny, revoke
or expire nothing: it writes no scope decision.

### Clock skew: value (step 4)

The tolerated skew is **5 minutes**
(`InMemoryProviderAuthorizationLedger.ClockSkewTolerance`). A write is refused
when `decidedAtUtc < latestDecidedAtUtc - 5 minutes`; nothing is appended and
the exception says so. The value absorbs ordinary NTP corrections and manual
clock adjustments without accepting a genuinely stale writer; it does not
reorder or rewrite decisions that already exist.

In-memory recovery is simply to construct a new ledger: step 4 holds process
state only, so there is no file to repair. Until the step 5 recovery command
exists, a backwards clock blocks **writes**; reads continue from the last
valid projection and no date is guessed.

### Older-build deny guard

Every decision pins its `policyVersion`. A build must refuse the whole ledger,
not skip the decisions it does not understand, when any decision's major
exceeds `ProviderAuthorizationDecision.SupportedPolicyMajor` (currently 1). The
evaluator returns `Unavailable`, `ProviderAuthorizationLookup.Projection` stays
null, and `IsAuthorized`/`EffectiveState` fail closed; the in-memory ledger
refuses such a seed at construction. Step 5 must run the same guard before any
row is exposed or any schema is touched: an older build must refuse to open or
rewrite a newer ledger, must not drop, renumber or reinterpret decisions it
cannot parse, and must surface `Unavailable` to every reader. A downgrade
therefore denies instead of silently authorizing. This guard must ship in a
released build **before** step 5 starts writing `provider-authorization.db`:
an older build that predates the guard would otherwise open and rewrite a
newer ledger.

### Differential and contract tests (step 4)

- `ProviderAuthorizationDifferentialTests` walks every scope depth-first over
  every reachable sequence up to four decisions, trying all six target states
  at every expanded node: 330 attempted edges (5 scopes x 11 expanded nodes x
  6 targets), of which 85 are accepted transitions and 245 are refused. 90
  nodes are compared (5 roots + 85 accepted transitions). At every node the
  legacy `ProviderAuthorizationPolicy` record and
  `ProviderAuthorizationEvaluator` must accept or refuse identically and agree
  on `IsAuthorized` and the effective scope/provider states at the decision
  instant and a day later, past a grant's derived expiry.
- `ProviderLevelOverrides_LegacyAndEvaluatorAgree` covers the provider-level
  combinations the legacy record can represent: a provider-level request on
  an empty history, a denial after that request, a revocation or expiry that
  keeps a historical grant visible, and a grant carrying expired evidence
  compared with a legacy grant whose own expiry has passed. Projections must
  agree at and after the override's effective time and a day later.
- Not compared, because the legacy policy cannot express it: evidence
  verification (`Unknown`/`Verified`/`Rejected`/`Expired` is a decision
  concept; the legacy record stores free text only, so rejected evidence is
  never compared and such a grant is refused by the decision factory); a
  provider-level request or denial combined with any scope record (legacy
  derives the summary from the scope map, so only an empty scope map preserves
  the declared provider-level state; `ProviderAuthorization.Create` also
  refuses a denied summary with a granted scope); the accepted/rejected edges
  of provider-level transitions (legacy `Transition` is scope-only, so only
  projected states of equivalent histories are compared); future-dated
  effective times, clock skew and cross-provider isolation (covered by the
  contract tests or elsewhere).
- `ProviderAuthorizationLedgerContractTests` pins: an empty ledger fails
  closed; sequence, previous hash and `FromState` are derived; a grant without
  evidence changes nothing; provider-level request, denial, revocation and
  expiry are recorded with a derived `FromState`, while a provider-level grant
  is rejected; snapshots are immutable; 64 parallel writers produce one valid
  chain; the 5-minute clock boundary; a newer policy major is refused; and a
  default `ImportService` still uses
  `CodeDefinedProviderAuthorizationStore`.

### Verification run (step 4)

- `~/.dotnet/dotnet test tests/UAM.Desktop.Tests/UAM.Desktop.Tests.csproj
  --filter FullyQualifiedName~ProviderAuthorization` passes **68 tests, 0
  failed** (54 existing authorization tests plus 14 new).
- `~/.dotnet/dotnet test UAM.slnx` on this branch passes **633 tests, 0
  failed** (77 AdaptiveEngine, 2 Cli, 441 Desktop, 113 Research). Step 4 adds
  one Core class and two test classes and does not modify `ImportService`, the
  store, the registry or any existing test.

