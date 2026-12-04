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
| Aimlabs | `PermissionRequested` | none | Research only. No Aimlabs data may enter canonical training. |
| KovaaK's | `NotEstablished` | none | No review recorded. This is not a denial. |
| Other training providers | `PermissionRequested` | none | Placeholder; each provider needs its own review. |
| Riot Games telemetry | `PermissionDenied` | none | Terms do not permit the integration. |

The Aimlabs and KovaaK's records are independent. Changing either record cannot
change the other.

## Enforcement

Canonical import checks three things in order:

1. the provider's maturity and terms position (`ProviderDefinition.CanIntegrate`);
2. that the authorization record returned for this provider belongs to the
   exact provider being imported (provider ids compared with
   `OrdinalIgnoreCase`; null, empty, whitespace-padded and mismatched ids are
   rejected);
3. a live, evidence-backed `CanonicalTrainingImport` grant in that provider's
   own authorization record.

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
observations are not promoted by this change.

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
