# Release notes

## v1.0.2 — the approval and profile buttons re-enable themselves

- Confirm approval no longer stays unclickable after Begin approval. The
  Optimization page announced the commands' availability but not the flags its
  buttons bind their `IsEnabled` to, so those buttons kept the disabled state
  they had when the page first opened. A pending recommendation can be approved
  again whatever produced it, including a UAM Lab session, and Begin approval,
  Reject, Generate recommendation and Customize gains follow the same change.
- Game Profiles had the same defect; Edit, Save and Export now refresh with the
  selection and the editors instead of staying as they were on first show.
- Both desktop artifacts are built from the `v1.0.2` tag with the 1.0.0
  packaging.
- 725 automated tests: 77 engine, 2 CLI, 510 desktop, 120 research, 16 input.

## v1.0.1 — crash reporting

- An unhandled exception or an unobserved task failure now writes a small
  report (`UAM/crash/uam-crash-<utc>.txt` under local application data) and the
  next launch opens a window with the report's path, so a crash is findable when
  the app was started from a desktop entry and nothing reaches a console. The
  report holds the exception, the app version and the host's OS and runtime.
- Both desktop artifacts carry the change: `UAM-1.0.1-win-x64.exe` and
  `uam_1.0.1_amd64.deb` are built from the `v1.0.1` tag, with the same packaging
  as 1.0.0.
- The input-transformation card states that only cursor-based input is affected
  and that injected movement is visible to anti-cheat software.
- 721 automated tests: 77 engine, 2 CLI, 506 desktop, 120 research, 16 input.

## v1.1.0 — live input state, profile revisions and progress

- Settings now reports every refused start of the Windows transformation in
  the red text of its own card: Experimental Mode off, no adapter, identity
  gains, a bad gain, UAM's own process, or a running study session. The text
  clears when the user corrects the value or stops the run, so no stale
  message stays on screen.
- The three Input Operating Modes cards show live state (`Idle`, `Recording`,
  `Ready in UAM Lab`, `Active on '<app>'`, `Instant restore`) and only offer a
  real action: `Open UAM Lab` on the Integrations page and `Jump to controls`
  in the transformation card. Passive monitoring has no switch in the backend,
  so its card has no button.
- The transformation card reports the live hook: boundary match, replaced and
  passed-through events, the panic hotkey and the instant-restore state. It
  keeps the 8-sector gains, the approved-profile loader and the gain typo
  guard.
- Game Profiles gained revisions, JSON and CSV export, clone and revert, and
  the CLI exposes the same operations.
- History and `UAM.Cli progress` share one progress model: it shows the trend
  across sessions, the spread, and the change across sessions. A trend is named
  improving or getting worse only when the change is larger than the spread;
  otherwise it reads as flat, and a selection that mixes scenarios says so.
- Added a diagnostic bundle (version, OS, settings state, trace tail, crash
  report names) with optional path redaction.
- This tag also contains the two items recorded under Unreleased below.
- The CLI and research banners print the assembly version, so the version has
  one source: `Directory.Build.props`.
- 893 automated tests: 89 engine, 24 CLI, 589 desktop, 135 research, 56 input.

## Unreleased — audit fixes and Aimlabs replay training derivation

- Fixed a CLI/UI disagreement in the flat progress trend. `UAM.Cli progress`
  now prints the same first-to-last error pair as History instead of a
  slope-derived number, so both surfaces report the same movement.
- Aim Analysis now names non-zero speed bands that are below the confidence
  gate and the additional trials they need, not only bands with no movement.
- Renamed the History error-change header and made the adjacent headers trim,
  so they no longer overlap at the default window width.
- The three changes came from the isolated [`v1.1` audit](v1.1-isolated-audit.md);
  the suite is now 894 tests (590 desktop).
- Added a removable `UAM.AimlabsExperimental` module behind the existing
  Experimental Mode + Aimlabs acknowledgement gate. It turns a local replay into
  a canonical `TrainingDocument` and imports it through the normal
  `ImportService` validation, provenance and idempotency path.
- Added schema-aware decoding for the raw Avro gameplay record (client schemas
  2.0 and 2.1). The structural packed-array scan remains as a warned fallback.
- Trials now come from the replay's recorded `TARGET_HIT` / `TARGET_MISS`
  outcome events rather than `PLAYER_SHOT`, because real replays often omit
  per-shot events while the outcomes are complete.
- Miss outcomes carry no target id, so they are attributed to the nearest live
  target, falling back to the nearest already-spawned target. The rule is
  written into each trial's source and never presented as a decoded id.
- Target centres and angular radii are reconstructed with the capsule/sphere
  rule used by Aimlabs' own replay viewer. On 50 real replays recorded hits had
  a median endpoint error of about 0.6° and a maximum of about 6.4°; misses
  remain unbounded by design.
- Tracking modes (roughly 100 Hz outcome samples) are documented separately from
  discrete click shots.
- The stable app only sees `IAimlabsExperimentalModule`; replacing
  `AimlabsExperimentalComposition.Create` with the disabled module removes the
  whole path.
- 665 automated tests: 77 engine, 2 CLI, 450 desktop, 120 research and 16 input.

## Unreleased — dashboard directional bias map

- Added a directional bias map to the Dashboard: the eight directional
  estimates the ring heatmap shows are projected into one confidence-weighted
  two-dimensional vector, so both views read from the same estimates and cannot
  disagree about which sectors carry data.
- Derived entirely from the existing `HeatmapCellViewModel` values. A sector
  with no samples contributes nothing, and the readout never implies more
  confidence than the analyzer reports.

## v1.0 — stable release

The first stable release packages the v0.1–v0.4 pipeline with two explicit
opt-in surfaces and no silent input modification.

### Experimental Mode

- Added an **Experimental Mode** switch to Settings. It is off by default and is
  persisted in `uam-experimental.json` beside the local database.
- Enabling it requires a visible acknowledgement of the Aimlabs warning. The
  acknowledgement timestamp and exact accepted text are stored locally.
- While enabled, the Aimlabs provider may enter the canonical import path
  through `ExperimentalProviderImportPolicy`. The opt-in is limited to
  `Research` / `PermissionRequested` providers: a `NotPermitted` provider is
  still refused.
- `ExperimentalModeAuthorizationStore` derives an audited
  `CanonicalTrainingImport` grant from the baseline record, using the local
  acknowledgement as evidence. With Experimental Mode off, the baseline record
  is returned unchanged.
- The registry and terms positions are not rewritten. Aimlabs remains
  `Research` / `PermissionRequested`; UAM still does not connect to Aimlabs or
  redistribute its data.
- A crafted or corrupt settings file cannot grant access: the schema version,
  timestamp and acknowledgement text are validated, and a failed load leaves
  the mode off.

### Input layer

- Added `UAM.Input`, a platform-neutral input layer with normalized
  observations and an explicit `IInputObservationSink`.
- Added the three operating modes: passive monitoring, controlled calibration
  and future input transformation.
- Passive and calibration modes never modify mouse behavior. Transformation
  requires explicit user activation, a named application boundary and a loaded
  adapter; no adapter ships in this release.
- Added normalization (UTC, pixels, Y-up convention, direction and speed) and
  telemetry (velocity, smoothness, direction consistency, path efficiency).
- The input layer has no reference to the adaptive engine, the data layer or a
  UI, so it cannot alter a player model or an approved profile.

### Aimlabs replay research

- Added `UAM.Research aimlabs-replay`, a structural decoder for the packed
  float32 arrays found in Aimlabs replays. It classifies camera, target-track
  and scalar `(time[], value[])` pairs and reports byte ranges it cannot map.
- Added the target-endpoint/camera-position track fit from the research notes,
  including median angular error and within-3°/within-6° fractions.
- Added companion-JSON metadata parsing and a best-effort research document.
  Shot events, hit flags and signed endpoint error are still undecoded, so replay
  movement cannot be turned into canonical training observations.
- Documented the decoder in `docs/research/aimlabs-replay.md`, the opt-in in
  `docs/experimental-mode.md`, and the input boundary in `docs/input-layer.md`.

### Verification

- 644 automated tests: 77 engine, 2 CLI, 436 desktop, 113 research and 16 input.

## v0.3 — canonical imports and UAM Lab

- Added the canonical `TrainingDocument` envelope (`schemaVersion` 1.0) with
  provider, capture method, source session id, observations, and optional raw
  capture. Bare observation arrays remain accepted as legacy documents.
- Import identity is provider + source session id + SHA-256 content hash.
  Re-importing a document reports `Duplicate`, updates import metadata only, and
  writes no observations.
- Added `ImportRecords` and an additive schema upgrade so existing `uam.db`
  files open without data loss.
- Added `UAM.Cli import <file>` and `UAM.Cli import --folder <path>`. Folder
  imports are idempotent and never move or delete source files.
- Added a provider registry with maturity and terms positions. Imports are
  refused for providers whose terms are not recorded as `Permitted`.
- Added UAM Lab, a first-party 2D pointer task. Completed trials are imported
  automatically and appear in Dashboard and History with no manual JSON.
- Added `samples/training-document.json` for manual import verification.

Recorded limitation: UAM Lab measures 2D pointer flicks on a flat canvas, not
first-person camera aiming. It cannot model 3D sensitivity, FOV, or game-engine
acceleration.

## v0.2 — Avalonia desktop app

- Added the Avalonia desktop shell with seven pages: Dashboard, Analysis,
  Optimization, Profiles, Integrations, History, and Settings.
- All page numbers come from application services backed by SQLite. Empty
  databases show empty states, never placeholder metrics.
- Recommendations remain separate from approved profiles. Approval is a
  two-step action routed through `RecommendationApprover`.
- Added the Integrations page with the legacy provider list, the provider
  registry, and the UAM Lab task.
