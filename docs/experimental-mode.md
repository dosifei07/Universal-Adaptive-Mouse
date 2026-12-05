# Experimental Mode

Status: **stable release feature, opt-in only**. Experimental Mode is a local
switch on the Settings page. It is off for every fresh install and for every
database without a settings file.

## What it changes

Experimental Mode has one narrowly scoped effect in this release: it enables
canonical training import for Aimlabs documents while the user has explicitly
acknowledged the Aimlabs warning.

It does **not**:

- change the provider registry, Aimlabs maturity or terms;
- change any other provider's authorization;
- grant research collection, automated extraction, local research storage or
  redistribution;
- connect UAM to Aimlabs or read its service;
- turn the replay research document into a canonical document.

Aimlabs remains `Research` / `PermissionRequested` in the registry. The
experimental opt-in is a user-owned local decision, not a third-party grant.

## Gate sequence

```text
Settings: enable Experimental Mode + acknowledge Aimlabs warning
                │
                ▼
uam-experimental.json  (beside the local database)
                │
                ├── schema version, acknowledgement timestamp, exact text
                ▼
ExperimentalProviderImportPolicy
                │
                ├── default providers: registry CanIntegrate unchanged
                ├── Aimlabs: allowed only when acknowledged
                └── NotPermitted providers: always refused
                ▼
ExperimentalModeAuthorizationStore
                │
                ├── baseline record unchanged while disabled
                └── while enabled: audited local grant of
                    CanonicalTrainingImport with the acknowledgement as evidence
                ▼
ImportService (same validation, provenance and idempotency as any import)
```

Every import still passes observation validation and still writes a provenance
record. Experimental Mode does not bypass the store's content-hash identity or
the validation pipeline.

## Honest limits

- The Aimlabs replay decoder still emits a **research document**, not a
  canonical `TrainingDocument`, because shot events, hit flags and signed
  endpoint error are not decoded. Experimental Mode lets you import a canonical
  Aimlabs document that you already have; it does not fabricate outcomes for
  replay movement samples.
- No Aimlabs data is redistributed by UAM.
- The settings file is local. It is not a signed token and it is not a licence
  from Aimlabs.
- Deleting `uam-experimental.json` disables the opt-in. The next import of the
  same Aimlabs content still requires the opt-in to be enabled again.

## Failure behaviour

- Enabling without a non-empty acknowledgement is refused.
- A settings file with a future schema version is refused.
- A file that claims `aimlabsTermsAcknowledged` without a timestamp and the
  accepted text is refused.
- A provider whose terms are `NotPermitted` (currently Riot Games telemetry)
  can never be admitted by Experimental Mode.
- A failed settings load leaves Experimental Mode off; Settings reports the
  error instead of silently falling back to a grant.
