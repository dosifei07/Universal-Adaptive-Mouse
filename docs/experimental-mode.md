# Experimental Mode

Status: **stable release feature, opt-in only**. Experimental Mode is a local
switch on the Settings page. It is off for every fresh install and for every
database without a settings file.

## What it changes

Experimental Mode has one narrowly scoped effect in this release: it enables
canonical training import for Aimlabs while the user has explicitly
acknowledged the Aimlabs warning. That includes importing an Aimlabs document
the user already has and, through the removable experimental module, turning a
local replay into training rows.

It does **not**:

- change the provider registry, Aimlabs maturity or terms;
- change any other provider's authorization;
- grant research collection, automated extraction, local research storage or
  redistribution;
- connect UAM to Aimlabs or read its service;
- make the CLI research document canonical.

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

## Replay-to-training path

While the gate is open, the experimental module can read a local `.avro` replay
and its companion `.json` manifest and build a canonical `TrainingDocument`.

- Trials come from the replay's recorded `TARGET_HIT` / `TARGET_MISS` outcome
  events. Player-shot events are only a cross-check because the current client
  does not emit one per shot.
- Hit target ids are kept. A miss carries no target id, so it is attributed to
  the nearest live target and the trial source records that rule.
- Tracking modes emit outcomes at roughly 100 Hz, so those trials are frames of
  on-target contact, not clicks.
- Target centres and angular radii are reconstructed with the same
  capsule/sphere rule as Aimlabs' replay viewer. The decoded outcome still
  decides hit or miss.
- Movement comes from the decoded camera stream: direction, angular speed,
  acquisition time and signed endpoint error.
- The document then goes through the ordinary `ImportService` validation,
  provenance and content-hash idempotency path.

If the replay cannot support a trial (no outcome events, orphan target ids, or
missing camera samples), the document is refused and the warnings say why.

## Honest limits

- The replay path does not fabricate outcomes. If the client omitted an event,
  the trial list is shorter and the difference is reported.
- Miss error is measured against an attributed target because the event source
  has no target id; this is labelled in each trial, not hidden.
- The CLI `aimlabs-replay --document` output stays a research document. Only the
  gated experimental module writes canonical training rows.
- No Aimlabs data is redistributed by UAM.
- The settings file is local. It is not a signed token and it is not a licence
  from Aimlabs.
- Deleting `uam-experimental.json` disables the opt-in. The next import of the
  same Aimlabs content still requires the opt-in to be enabled again.
- The whole Aimlabs path is isolated. Replacing
  `AimlabsExperimentalComposition.Create` with
  `DisabledAimlabsExperimentalModule` and deleting
  `src/UAM.AimlabsExperimental` removes it without touching the training
  pipeline.

## Failure behaviour

- Enabling without a non-empty acknowledgement is refused.
- A settings file with a future schema version is refused.
- A file that claims `aimlabsTermsAcknowledged` without a timestamp and the
  accepted text is refused.
- A provider whose terms are `NotPermitted` (currently Riot Games telemetry)
  can never be admitted by Experimental Mode.
- A failed settings load leaves Experimental Mode off; Settings reports the
  error instead of silently falling back to a grant.
