# Experimental Mode

Status: **stable release feature, opt-in only**. Experimental Mode is a local
switch on the Settings page. It is off for every fresh install and for every
database without a settings file.

## What it changes

Experimental Mode has two narrowly scoped effects in this release.

1. It enables canonical training import for Aimlabs while the user has
explicitly acknowledged the Aimlabs warning. That includes importing an Aimlabs
document the user already has and, through the removable experimental module,
turning a local replay into training rows.
2. On Windows and Linux, it is the gate for real input transformation: an
explicitly started OS adapter that scales movement inside one named
application. Windows uses a low-level mouse hook; Linux uses evdev and a uinput
virtual mouse. See
[Input transformation](#input-transformation-windows-and-linux).

It does **not**:

- change the provider registry, Aimlabs maturity or terms;
- change any other provider's authorization;
- grant research collection, automated extraction, local research storage or
  redistribution;
- connect UAM to Aimlabs or read its service;
- make the CLI research document canonical.

Aimlabs remains `Research` / `PermissionRequested` in the registry. The
experimental opt-in is a user-owned local decision, not a third-party grant.

## Input transformation (Windows and Linux)

```text
Experimental Mode on (uam-experimental.json)
                │
                ▼
ExperimentalInputTransformationService
                ├── experimental mode off → refused
                ├── user activation not set → refused
                ├── no application boundary → refused
                └── no platform adapter → refused
                ▼
InputModePolicy                     (the single decision point)
                ▼
WindowsInputTransformationAdapter   → WH_MOUSE_LL session → SendInput
LinuxInputTransformationAdapter     → evdev grab → uinput virtual mouse
```

- The service adds the opt-in on top of `InputModePolicy`; it cannot allow a
  mode the policy refuses, and the policy cannot be satisfied by a flag alone.
- A session runs only while it is started: `UAM.Cli transform --boundary <name>`
  (Windows or Linux). Closing the process, `--seconds`, or Ctrl+C stops it, and
  `DisposeAsync` unhooks the hook or releases the Linux devices.
- The boundary is required. A transformation that applies everywhere is
  refused, which is why the command has no option for one. On Linux, a
  compositor that cannot report the front window makes the boundary global;
  the adapter's status line says so before the session starts.
- The Windows hook is cursor-level: applications that read the cursor or
  `WM_MOUSEMOVE` are transformed, while games reading raw device input are not.
  The Linux adapter is device-level: it grabs the physical mice and emits
  through a uinput virtual mouse, so raw-input and Flatpak applications see the
  change. On Linux, install `99-uam-input.rules` and add the user to the
  `input` group before starting.
- Both paths run in the user's own process, so anti-cheat software may detect
  injected or virtual movement. That is a user decision, not a provider
  permission, and it is why the path stays experimental.
- No macOS adapter exists; there the adapter reports itself unavailable and
  the command refuses with that reason.

## Aimlabs local data (experimental)

While the opt-in is on, the Integrations page can scan a folder for `.avro`
replays and import them through the removable module.

- Only files the user already has are read, in place: nothing is moved,
  renamed or deleted, and nothing is uploaded.
- `AimlabsLocalData` suggests the local Aimlabs replay folder when one exists
  (Windows `%LOCALAPPDATA%` and the default Steam library). A folder can always
  be typed instead; a missing folder is reported, not invented.
- A scan stops at 500 replays and lists them newest first, so a large folder
  cannot stall the page.
- The page keeps no scan result: activating it rescans the folder on screen,
  and an import scans again before reading, so a replay written after the last
  scan is still imported and a folder that was changed is never reused.
- Import is refused unless Experimental Mode is on and the Aimlabs warning was
  acknowledged. Each file then goes through `ImportService` validation,
  provenance and duplicate detection, exactly like any other document.
- The batch reports `imported` / `duplicates` / `refused or unreadable` counts.
  One unreadable replay does not stop the rest.
- **Not implemented:** UAM still makes no network request to Aimlabs, scrapes
  nothing, and uses no Aimlabs account or API. Aimlabs' registry entry stays
  `Research` / `PermissionRequested`; a service integration would need their
  permission and is out of scope for this build.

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
