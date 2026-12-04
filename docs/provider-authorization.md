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

Canonical import checks two things in order:

1. the provider's maturity and terms position (`ProviderDefinition.CanIntegrate`);
2. a live `CanonicalTrainingImport` grant in that provider's own authorization
   record.

The second check runs before any observation is stored. If the record is
missing, unknown, expired, revoked, ambiguous or not granted, the import throws
`ProviderNotAuthorizedException` and writes nothing. Terms looking acceptable
is therefore not sufficient on its own.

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

## User interface

The Integrations page lists each provider with its authorization state,
authorized scopes, pending scopes, evidence reference, review date, and whether
research collection and canonical training import are currently permitted.
There is no approval button: the page reports recorded policy and cannot bypass
evidence or governance checks.
