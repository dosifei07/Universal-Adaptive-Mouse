# Architecture

## Dependency direction

```text
                    ┌───────────────┐
                    │   UAM.Core    │
                    │ models        │
                    │ validation    │
                    │ JSON formats  │
                    └───────┬───────┘
                            │
          ┌─────────────────┼──────────────────┐
          │                 │                  │
  ┌───────▼────────┐ ┌──────▼─────────┐ ┌──────▼──────┐
  │ UAM.Analytics  │ │  UAM.Data      │ │  UAM.Input  │
  │ performance    │ │  EF Core +     │ │ normalized  │
  │ model          │ │  SQLite        │ │ observations│
  └───────┬────────┘ └──────┬─────────┘ └─────────────┘
          │                 │
  ┌───────▼────────────┐    │
  │ UAM.AdaptiveEngine │    │
  │ recommendations    │    │
  │ approval boundary  │    │
  └───────┬────────────┘    │
          │                 │
          └────────┬────────┘
             ┌─────▼─────┐
             │  UAM.Cli  │
             └───────────┘
```

`UAM.Analytics` and `UAM.AdaptiveEngine` must never reference `UAM.Data`, a UI,
an input driver, or a game integration. That boundary is what allows the
mathematics to be tested without a virtual mouse or a running game.

## Data flow

```text
JSON / future provider
        │
        ▼
TrainingObservation  ──►  ObservationValidator
        │                       │
        │ accepted              │ rejected (reported, not modeled)
        ▼                       ▼
PerformanceAnalyzer       AnalysisReport
        │
        ├── DirectionalEstimate[8]
        └── SpeedEstimate[3]
        │
        ▼
PlayerModel (other games) ──┐
                            ├──► OptimizationEngine ──► OptimizationRecommendation
PlayerModel (game)  ────────┘                         │
                                                      ├── IsActionable?
                                                      ├── RequiresApproval?
                                                      ▼
                                              RecommendationApprover
                                                      │
                                                      ▼
                                                 GameProfile
                                                      │
                                                      ▼
                                                  ProfileJson
```

## Key invariants

1. Domain models in `UAM.Core` do not depend on EF Core, Avalonia, or any OS API.
2. A recommendation is never an approved profile. Applying or exporting requires
   `RecommendationApprover`.
3. A gain can only move when confidence meets the configured minimum.
4. Every proposed gain stays inside `MaximumAdjustment` of neutral.
5. Game profiles contain adjustment parameters, not copies of the player model.
6. Invalid observations never influence a model and are never persisted.
7. Analysis is deterministic for a fixed set of observations and options, except
   for timestamps recorded as metadata.
8. The optimizer's player prior never includes the selected game's rows.

## Leave-one-game prior

`AnalysisResult` carries three models: the all-games `GlobalModel`, the
selected game's `GameModel`, and the `PriorModel` that the optimizer uses.

```text
all observations ──► PerformanceAnalyzer ──► GlobalModel   (display only)
selected game    ──► PerformanceAnalyzer ──► GameModel
other games      ──► PerformanceAnalyzer ──► PriorModel    (optimizer input)
```

- `AnalysisService` builds `PriorModel` from the player's rows where `GameId` is
  not the selected game. The selected game's own rows are absent, so they cannot
  count twice — once in the game's estimate and once in the prior.
- `OptimizationService` passes `PriorModel` to `OptimizationEngine`, never
  `GlobalModel`. `GlobalModel` stays as it was and the analysis page still shows
  it, so the all-games figure on screen and the optimizer input are different
  values by design.
- With no selected game, `PriorModel` is the all-games model. With one game,
  `PriorModel` is empty and the game's estimate is used alone.
- `AnalysisResult.PriorModel` is required, so every caller and fixture must set
  it. `LeaveOneGamePriorTests` covers the exclusion and the empty prior.

## Persistence

`TrainingStore` owns a `UamDbContext`. Persistence entities are deliberately
separate from domain records so database concerns cannot leak into the engine.

- `TrainingSessions` is keyed by `(SessionId, GameId)` and stores summary fields.
- `TrainingObservations` stores each accepted observation, indexed by
  `(GameId, TimestampUtc)`.
- `ImportRecords` stores one row per imported document identity
  (`Provider`, `SourceSessionId`, `ContentHash`), with `LastImportedAtUtc` and
  `ImportCount`. Re-imports touch this row and never re-write observations.
- The schema is built by EF migrations in `src/UAM.Data/Migrations/`. The first
  migration, `InitialCreate`, is the baseline: it has every table, column and
  index the model has today. `TrainingStore.InitializeAsync` creates a new file
  with `Database.MigrateAsync`, and a later change is one more migration.
- A database written before the migrations existed has no
  `__EFMigrationsHistory` table. `InitializeAsync` repairs it with the additive
  statements it always used, then records the baseline as applied, so no table is
  created twice and no row is rewritten. Only that repair path is hand-written
  SQL, and it goes away when support for pre-migration files goes away.
- The model is checked against the file before the baseline is recorded. Every
  table and column the model needs must be there. A half-repaired file fails with
  an `InvalidOperationException` that names the missing items, and nothing is
  stamped, so the gap cannot be hidden by the baseline being marked as applied.
- `dotnet ef` builds the context through `UamDbContextFactory`, which needs no
  app start and no data services. `UAM_DESIGN_DB` chooses its throwaway file.

### Data compatibility contract

This contract covers local, single-user databases written by released builds. A
new schema change is an EF migration; the rules below still apply to it.

- **Supported range.** Every database written by v0.2 or later opens with the
  current build. Opening only adds tables and columns; it never drops, renames or
  rewrites a row. `VersionThreeDatabase_OpensAndReceivesAdditiveColumns` and
  `LegacyObservationsWithoutExclusionColumn_KeepOldRowsAndAdmitATag` cover the
  path.
- **A release that needs a destructive change must ship a migration and a version
  bump.** There is no down-migration, so a downgrade is unsupported.
- **A database written by a newer build is refused.** If the file records a
  migration id this build does not know, `TrainingStore.InitializeAsync` throws
  `DatabaseNewerThanBuildException` (an `InvalidOperationException`) with the id
  in the message, before any read, write or migration. A partial read of a
  changed column is worse than a clear stop. The user is told to open the file
  with the newer build, or to move it aside and restore an earlier copy.
- **A copy is written before a different version opens the file.** `uam.db.version`
  beside the database names the last build that opened it. On the first start of a
  build with a different version, `DatabaseMaintenanceService.EnsureUpgradeBackup`
  writes `uam-backup-before-<version>-<UTC>.db` beside the database before any
  service opens it, then records the new version. Installs that predate the marker
  get one copy labelled `before-previous`. A copy made before the very first
  database exists is not made, because there is nothing to lose. On the first
  start of each day, one automatic copy `uam-backup-auto-<date>.db` is written
  beside the database. The retention limit defaults to five, is adjustable on
  Data & Backup, and turning automatic backups off stops both new copies and
  cleanup. Manual, upgrade and restore copies are never pruned.
- **Speed bands are fitted per player when there is enough data.**
  `SpeedBandCalibration` derives the slow/fast boundaries from the player's own
  sessions. With too little data the defaults apply and the Analysis and
  Dashboard pages show a note. Study sessions keep the frozen analysis bands.
- **Data & Backup can export and restore.** *Export my data* writes a consistent copy
  (SQLite `VACUUM INTO`) to a path the user chooses. *Restore from a file* checks
  the candidate for readable pages (`PRAGMA integrity_check`) and for the six
  tables the app reads before it replaces anything, keeps the replaced file as
  `uam-backup-replaced-<UTC>.db`, drops the version marker so the next start
  copies the restored file, and asks for a restart. A wrong restore is undone by
  restoring the kept copy.
- **A restore closes pooled connections first.** Microsoft.Data.Sqlite pools
  connections, and their write-ahead logs belong to the old file, so the pool is
  cleared and the sidecars are deleted before the replacement is copied in.

## Import pipeline and provider policy (v0.3)

```text
Provider / UAM Lab / watched folder
              │
              ▼
   TrainingDocument (schemaVersion, provider,
     captureMethod, sourceSessionId, observations)
              │
              ▼
      TrainingDocumentJson
      validate major version
      compute SHA-256 hash
              │
              ▼
        ImportService
      ProviderRegistry gate ──► ProviderNotPermittedException
              │
      provider authorization gate
      CanonicalTrainingImport scope
              └──────────────► ProviderNotAuthorizedException
              │
              ├── duplicate (provider + session or hash)
              │        └── touch LastImportedAtUtc / ImportCount
              ▼
      TrainingStore observations + ImportRecord
              │
              ▼
   Dashboard / History / ProviderHealth
```

- The Integrations page can also read a delimited CSV/TSV table through
  `TableImportService`. Columns are mapped to canonical fields, previewed and
  then grouped into canonical documents, which pass the same validation,
  provenance and duplicate checks as every other import.
- A canonical document is a JSON object; a bare observation array is still
  accepted and wrapped as `provider = canonical-json`,
  `captureMethod = legacy-json`.
- The schema major version must be `1`; newer majors are rejected with
  `TrainingDocumentVersionException`.
- Import identity is provider + source session id + SHA-256 of the exact content.
  Duplicate detection also matches the hash alone, so white-space-only edits to a
  file still resolve to one session.
- Every canonical write goes through `ImportService`, including the CLI's
  `analyze --save`; there is no raw observation-save route in the application.
- The provider registry records maturity (`Available`, `Research`, `Planned`) and
  a terms position (`Permitted`, `PermissionRequested`, `NotEstablished`,
  `NotPermitted`). `ImportService` refuses any provider whose terms are not
  `Permitted` before reading or storing observations.
- Provider health is derived from real state: `Connected` only when import
  records exist, `Ready` when working code exists and canonical import is
  authorized without data, `NotConnected` for research/planned or unauthorized
  providers, and `Blocked` for `NotPermitted`.

## Provider-specific authorization

Terms position and authorization are separate records. A provider can have
acceptable terms and still lack permission for a particular action.

```text
ProviderDefinition (identity, maturity, terms summary)
        │
        ▼
ProviderAuthorization (per provider)
        │
        ├── ResearchCollection
        ├── AutomatedExtraction
        ├── LocalResearchStorage
        ├── CanonicalTrainingImport
        └── Redistribution
        │
        ▼
IProviderAuthorizationStore.Find(providerId)
        │  (code-defined baseline, read-only; no persistence)
        ▼
ProviderAuthorizationPolicy.IsAuthorized(providerId, record, scope, now)
        │
        ├── false / missing / unknown / expired / revoked / mismatched id /
        │   evidence-free / store failure
        │        └── fail closed
        ▼
ImportService canonical import
```

- Each provider has its own `ProviderAuthorization` record in
  `src/UAM.Core/Models/ProviderAuthorization.cs`. There is no inheritance and
  no shared grant.
- Unknown provider ids have no authorization record and are therefore
  unauthorized.
- `ImportService` requires a live, evidence-backed `CanonicalTrainingImport`
  grant for the same provider id in addition to permitted terms. A missing,
  expired, revoked, ambiguous, evidence-free or foreign-provider grant throws
  `ProviderNotAuthorizedException` before the store is created or any
  observation is stored. A store load failure also fails closed.
- Import, provider health and the Integrations page read authorization through
  the read-only `IProviderAuthorizationStore`; its only implementation is the
  code-defined baseline. Transitions are not persisted and there are no UI
  approval or revocation controls.
- Scope transitions are validated by `ProviderAuthorizationPolicy` and append
  an immutable audit entry. A grant requires a visible evidence reference
  (invisible-only values such as U+200B are rejected); the domain factories
  reject evidence-free grants, key/identity mismatches, ambiguous dates and
  mutable collection inputs.
- Aimlabs remains `Research` / `PermissionRequested` and has no granted scope.
  KovaaK's remains `NotEstablished` and has no granted scope; neither state
  implies the other.
- Provider authorization is distinct from participant consent. The v0.4 study
  registration and per-session consent rules are unchanged.

See [`provider-authorization.md`](provider-authorization.md) for the state
model, scope table, transitions and new-provider checklist.

## UAM Lab (v0.3)

- `LabSessionEngine` lives in `UAM.Application` and has no Avalonia or data
  dependency. The desktop canvas only forwards pointer points and hit flags.
- The Lab canvas is a fixed 640 × 640 logical size, independent of the window.
  Generated plans use the same arena size, so the canvas mapping scale is
  exactly 1.0. The mapping is kept only as a safety net; a plan that would be
  scaled, or target circles that do not fit, are refused at session start.
- During a block the OS cursor is hidden. Avalonia pointer capture keeps events
  flowing outside the canvas, and on X11 the hidden pointer is recentred when it
  reaches the edge. Recentre echoes are ignored and counted per block in the
  document's capture payload, so the drawn cursor depends only on accumulated
  relative deltas. The cursor is restored on completion, abort and focus loss.
  If confinement is unavailable, the study panel warns and the document is
  tagged for exclusion; the data is kept, but the freezer, exports, block
  metrics and the offline analysis skip tagged sessions.
- Each trial becomes one `TrainingObservation` labelled `gameId = uam-lab`,
  `captureMethod = 2d-canvas`.
- `LabSessionService.CompleteAsync` converts the capture, builds the canonical
  document, and runs it through the same `ImportService` as any other provider.
  The user never handles JSON.
- A study attempt is identified by participant, plan and session number.
  Starting one is refused when the database already has non-excluded rows for
  that identity. A fully excluded attempt may be redone, and the redo takes an
  `-attempt-N` suffix so two attempts never share a `SessionId`. Instrument
  checks are repeatable rehearsals: they are always allowed and always take the
  next attempt id, so they never block a calibration or study session. Pilot
  sessions are never imported and are therefore exempt, with a pilot-specific
  id for repeated rehearsals.
- `TrainingSessions` is keyed by `(SessionId, GameId)`, so before the attempt
  rule a repeated calibration id merged two attempts into one history row;
  import appended rows, the freezer counted one session, `export-blocks`
  grouped both attempts into one block file, and `analyze.py` paired them as one
  session. Distinct attempt ids keep those consumers separate. Excluded attempts
  remain stored but are still omitted from exports, block metrics, the freezer
  and the offline analysis.
- Recorded limitation: this is a 2D pointer task, not first-person camera aiming.
  It cannot measure game sensitivity, FOV, or engine acceleration.

## Experimental Mode (v1.0)

Experimental Mode is a local opt-in, not a provider permission. It is stored in
`uam-experimental.json` beside the database and is off for every fresh install.

```text
Settings: enable + acknowledge Aimlabs warning
        │
        ▼
FileExperimentalModeService  (validated schema, timestamp, accepted text)
        │
        ├── ExperimentalProviderImportPolicy
        │      └── default CanIntegrate, plus Aimlabs only while acknowledged;
        │          NotPermitted providers are always refused
        │
        └── ExperimentalModeAuthorizationStore
               └── baseline records unchanged while off;
                   while on, Aimlabs CanonicalTrainingImport is granted
                   through the audited transition with the acknowledgement
                   as evidence
        │
        ▼
ImportService (unchanged validation, provenance, idempotency)
```

- `ProviderRegistry` and `ProviderAuthorizationRegistry` are not rewritten.
  Aimlabs stays `Research` / `PermissionRequested`.
- `DefaultProviderImportPolicy` is exactly `ProviderDefinition.CanIntegrate`, so
  every existing import path is unchanged.
- Enabling without an acknowledgement, a future schema version, or an
  acknowledgement without its timestamp/text is refused. A failed load leaves
  the mode off.
- The replay decoder still emits a research document, not a canonical one;
  undecoded shot/hit/signed-error values are never fabricated.

See [`experimental-mode.md`](experimental-mode.md).

## Input layer (v1.0)

`UAM.Input` is a separate project that references only `UAM.Core` (currently
only conceptually; it uses no Core types at runtime). It has no reference to
`UAM.Analytics`, `UAM.AdaptiveEngine`, `UAM.Data`, `UAM.Application` or any UI.

`UAM.Input.Windows` and `UAM.Input.Linux` reference `UAM.Input` only and hold
the platform `IInputTransformationAdapter` implementations. Windows uses a
`WH_MOUSE_LL` hook that replaces physical movement with a scaled `SendInput`
movement while one named process is in the foreground. Linux grabs physical
mice through evdev and emits a scaled movement through a temporary uinput
virtual mouse. Both are hosted by `UAM.Application`'s
`ExperimentalInputTransformationService`, which is why `UAM.Application` now
references `UAM.Input`. The dependency still points one way: the input layer
never reaches the engine, the data layer or a profile.

```text
IMouseInputSource (read-only passive sources in UAM.Input.Windows/Linux;
        │          the harness and tests can also supply samples)
        │  PhysicalMouseSample
        ▼
InputNormalizer (UTC, pixels, Y-up, direction, speed)
        │
        ▼
InputTelemetryProcessor (velocity, smoothness, consistency)
        │
        ▼
IInputObservationSink  ──►  future research/adaptive consumer
```

- `InputModePolicy` allows passive monitoring and controlled calibration
  unconditionally but always returns `ModifiesInput = false` for them.
- Read-only passive sources ship for Windows and Linux through
  `IPassiveMouseSourceFactory`. `PassiveMonitoringCoordinator` runs one under
  `InputSessionRunner` in passive mode, counts samples and keeps aggregate
  telemetry; it never creates a transformation or writes observations.
- Input transformation is refused unless the user explicitly activated it, a
  non-empty application boundary is named, and a transformation adapter is
  loaded. Windows and Linux ship adapters; every other host reports that no
  adapter exists.
- `InputSessionRunner` asks the policy before reading samples, so a caller
  cannot bypass the refusal by constructing its own pipeline.
- Normalized observations are the only output. The adaptive engine is never
  called and cannot be modified from this layer.

See [`input-layer.md`](input-layer.md).

## Future extension points

- `PerformanceAnalyzer` can move from eight sectors to a continuous directional
  function without changing transport formats.
- A desktop UI should call the same engine and approval service as the CLI.
- Providers should produce `TrainingObservation` and nothing else; transport
  details belong in adapters outside the engine.
- Confidence should eventually incorporate dispersion and tracking quality, not
  only sample count.

## Desktop presentation layer (v0.2 batch A)

```text
UAM.Desktop (Avalonia, composition root)
   ├── UAM.Desktop.ViewModels   no Avalonia, no UAM.Data, no UAM.AdaptiveEngine
   │      └── UAM.Application   service interfaces
   └── UAM.Desktop.Shared       MVVM primitives, formatting, navigation catalog
```

- Experimental game feedback capture is an optional module behind
  `IGameFeedbackModule` with a disabled fallback. `UAM.GameFeedback` holds the
  platform-neutral detector, trigger-pull calibration and aggregate collector;
  `UAM.GameFeedback.Windows` supplies WASAPI default-device loopback and
  per-process loopback (`VAD\\Process_Loopback`) while
  `UAM.GameFeedback.Linux` captures a per-application PipeWire stream
  (`pw-dump` and `pw-record --target`) or the default-output monitor fallback,
  all as 48 kHz mono frames in memory. Storage lives in a separate application
  service and the dedicated `GameFeedbackProfiles` and `GameFeedbackRuns`
  tables, and the Transformation runs detail only displays the descriptive
  record.
- The **Crosshair** page can export its crosshair as a transparent PNG through
  `CrosshairImageExporter` (local Skia rendering from the normalized
  `CrosshairSettings`). The page also offers an optional click-through
  crosshair overlay (`CrosshairOverlayHost`) on Windows and X11 Linux
  (`DISPLAY`). The user can choose one monitor and either keep the crosshair
  centred or follow the pointer on that monitor. Native Wayland without X11
  is reported as unsupported. The overlay is off at launch, never captures
  the screen, changes no input and closes when UAM quits.
- The optional **Assistant** page reads 43 fixed tips, compliments and game
  comments aloud through `IAssistantVoiceService`. The line inventory lives in
  one embedded manifest (`Assistant/voice-lines.json` in
  `UAM.Desktop.ViewModels`); `AssistantMessages` selects an applicable line and
  `AssistantVoiceService` validates `<voiceFolder>/lines/bank.json` and plays
  the matching WAV with a local audio player. No Python process, model load,
  synthesis or network runs at runtime; the bank is recorded offline once with
  `scripts/generate-assistant-voice-bank.py` from the user's own Piper + RVC
  voice at pitch -4 (bank version 2; a version 1 bank is refused as
  outdated). Game comments describe stored evidence only: an incomplete
  capture, an unsupported automatic-fire run, a single inferred rate, or a
  like-for-like comparison with an earlier capture of the same game, profile
  version and audio source when both runs can show an inferred rate and each
  recorded at least 50 trigger pulls. The assistant is off by default and is
  not read by analysis, optimization or profile approval.
- The sidebar groups its 13 destinations under **Analyze** (Dashboard, Aim
  Analysis, Optimization, Game Profiles, Training History, Transformation
  runs), **Practice** (Integrations, Crosshair, Assistant), **Input** (Input,
  Game Feedback) and **App** (Data & Backup, Settings). `NavigationCatalog`
  carries the section and order; the sidebar renders one small caption per
  group.
- `TransformationCoordinator` owns the optional transformation session and its
  lifecycle for the Input page, the shared game-feedback opt-in for the Game
  Feedback page, the opt-in run summary and the app shell (tray panic/resume,
  close-to-tray and quit cleanup in `App.axaml.cs`). The Input page holds the
  boundary picker, gain controls, start/stop/panic/resume and live status; the
  Game Feedback page holds calibration, saved profiles and the per-run capture
  checkbox; Data & Backup holds the database path, counts, backup/export/
  restore, health/maintenance and data management; Settings keeps tutorial,
  appearance, tray, the Experimental Mode opt-in gate, updates, diagnostics and
  identity.
- `MainViewModel` owns the pages and routing, including the dedicated
  Transformation runs review page. Pages request navigation
  through `NavigationRequested`; they never reference each other. Navigation is
  refused while the current page has unsaved edits.
- Page loads go through `PageViewModelBase.LoadLatestAsync`: only the newest
  request may update a page, and a superseded request's result or failure is
  discarded.
- Every displayed number comes from an application service. Before data exists,
  pages show an empty state rather than placeholder metrics.
- Approval boundary: loading, generating, selecting and filtering never
  approve. Approval is two steps (begin, confirm) for one actionable pending
  recommendation, and the only route is `IOptimizationService.ApproveAsync`,
  which runs `RecommendationApprover`. `ArchitectureTests` fail the build if the
  view models gain a reference to the data layer or the approval engine.
- Manual overrides happen inside that boundary: the Optimization page may send
  `GainOverrides` with the approval, the approver validates them (finite,
  positive, and only keys the proposed profile already carries), and the stored
  profile records `GainBasis` as `Recommended` or `Custom`. The recommendation
  itself is never mutated, so the measured values stay available.
