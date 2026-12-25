# Release notes

## v1.3.2 — Linux app detection and desktop layout polish

Released 2026-12-25.

- **Running applications on Linux.** The Input page now lists running
  applications by reading `/proc` directly, using each process's short name
  and skipping kernel threads, UAM itself and skipped system processes. Long
  names trim in the suggestion button with the full name in a tooltip, and the
  running-app list passes the mouse wheel to the page when it cannot scroll.
- **Sidebar navigation.** Navigation rows are more compact so all thirteen
  destinations fit at the default 1240×800 window, and the wheel moves between
  destinations and section headings without cutting a heading in half.
- **Training History table.** Fixed column widths keep headers and values
  aligned; narrower windows scroll the table sideways instead of squeezing
  columns together. A session with no measurable duration shows a dash.
- **UAM Lab session layout.** While a session runs, the setup controls collapse
  and the canvas moves to the top with the counters and Abort button beside
  it. The idle layout keeps the controls stacked above the canvas.
- **Copy and contrast.** Theme muted and input-label colours gain contrast in
  Graphite, Arctic, Obsidian and Aurora; the tutorial steps are renumbered; and
  notices point to the Input page for transformation settings.
- **Compatibility.** There is no database schema change; `uam.db` and
  `uam.themes.json` from v1.3.1 work unchanged.
- Full suite: 1245 tests (96 engine, 31 CLI, 903 desktop, 135 research, 80
  input).

## v1.3.1 — Gentler Liquid Glass navigation highlight

Released 2026-12-24.

- **Navigation highlight shape.** In `glass-light` and `glass-dark`, the
  selected sidebar row now uses a 14 px rounded rectangle instead of a full
  999 px pill. The wide, short row no longer looks like a lens. Status chips
  keep their pill shape, and the flat themes keep their 10 px radius.
- **Compatibility.** No other behaviour changes. There is no database schema
  change; `uam.db` and `uam.themes.json` from v1.3.0 work unchanged.
- Full suite: 1245 tests (96 engine, 31 CLI, 903 desktop, 135 research, 80
  input).

## v1.3.0 — Theme icons, Liquid Glass material and a larger voice assistant

Released 2026-12-23.

- **Sidebar and action icons.** 23 icons from the MIT-licensed
  **Infinity-Gen-Icons** pack (pinned at commit `d3ec6386`) ship as
  theme-tinted geometry: 13 sidebar icons and 10 action icons. Every navigation
  label stays visible beside its icon, and the icons are decorative in the
  accessibility tree. The generator and the source SVGs stay in the
  repository. No icon package, image library or runtime download is added.
- **Opt-in Liquid Glass material.** Two new built-in themes, `glass-light` and
  `glass-dark`, add a static glass material. The material uses explicit style
  classes on approved surfaces only: Dashboard KPI tiles, Settings cards,
  Optimization recommendation panels, navigation selection, status chips,
  primary action buttons and sidebar/header chrome. Training History tables,
  Aim Analysis sectors, heatmaps and speed bands, error and validation text,
  data tables, form text boxes and the Lab canvas stay flat. The existing six
  flat themes do not change. **Solid surfaces** and **Reduce motion** switches
  on Settings → Appearance turn the material off or stop transitions. The
  theme editor keeps the material of a copy. Theme export and import stay at
  `uam-theme` version 1: old `uam.themes.json` files without `material` load
  flat, and `material`, `solidSurfaces` and `reducedMotion` are optional.
- **More assistant voice lines and post-run comments.** The fixed manifest
  grows from 33 to 43 lines (15 tips, 24 game comments and 4 compliments),
  still with no counts, percentages, durations, dates or game names. A game
  comment can now describe an incomplete capture, an automatic-fire capture, a
  capture with no trigger pulls, a capture that cannot show an inferred rate,
  or a like-for-like comparison with an earlier capture. A comparison needs
  two runs of the same game, calibration profile and audio source kind with at
  least 50 trigger pulls each. Comparison lines are descriptive only and say
  they are not evidence that a gain setting helped.
- **Rebuild your voice bank.** The manifest `bankVersion` is now 2. Run
  `scripts/generate-assistant-voice-bank.py` again to rebuild
  `<voiceFolder>/lines/`. An older bank is reported as outdated; UAM never
  replaces a bank by itself, and no bank ships with the installers.
- **Licence and third-party notices.** Settings has a **Licence and
  third-party notices** card that shows the MIT licence, `THIRD-PARTY-NOTICES.md`
  and the Infinity-Gen-Icons licence from text embedded in the app. The
  release also attaches `LICENSE` and `THIRD-PARTY-NOTICES.md` beside the
  binaries, so the single-file Windows build carries them without the
  repository.
- **Compatibility.** No database schema change. A database from v1.2.9 opens
  with all rows kept, and the before-upgrade copy still runs because the app
  version changes.
- Full suite: 1245 tests (96 engine, 31 CLI, 903 desktop, 135 research, 80
  input).

## v1.2.9 — Game detection, passive monitoring, table import and backups

Released 2026-12-23.

- **Optional crosshair overlay.** The Crosshair page can show the designed
  crosshair on a transparent, always-on-top, click-through window over a
  chosen monitor. It is off at every launch, starts only from **Show overlay**,
  stops with **Stop overlay** and closes when UAM quits. The crosshair stays
  centred on the selected monitor or follows the pointer while the pointer is
  on that monitor. It needs Windows or X11 Linux; a native Wayland window is
  refused with a plain reason. The overlay draws only the crosshair from the
  saved normalized settings, never captures the screen, moves the pointer or
  changes input, and leaves `uam.crosshair.json`, presets and PNG export
  unchanged. Exclusive full-screen games may cover it, and anti-cheat software
  may detect overlays.
- **Automatic game detection.** The Game Feedback page reads the foreground
  application and suggests a game id from the built-in table. The user can
  accept or correct the guess; the suggestion is never stored under the
  suggested game without confirmation, and the first saved calibration asks
  for confirmation.
- **Read-only passive monitoring sources.** Windows and Linux ship passive
  mouse sources that observe movement without blocking or changing input and
  need no Experimental Mode. The Input page starts and stops monitoring and
  shows live sample counts plus aggregate session telemetry (path, mean and
  peak speed, smoothness); telemetry is accumulated as samples arrive rather
  than retained in full.
- **Generic CSV/table import.** The Integrations page imports comma, semicolon
  or tab tables with column mapping, a preview and the normal canonical
  validation and idempotent import path. Cancellation reports what was stored
  and rolls back the current document; mapped-table imports report sessions
  completed before cancellation.
- **Per-player speed bands.** `SpeedBandCalibration` fits the slow/medium/fast
  boundaries as tertiles of the player's own valid, model-fitting
  observations (at least 60 observations across 2 sessions). With less data it
  falls back to the global defaults and shows a note saying so. Dashboard,
  Analysis and the CLI use the same cached calibration.
- **Automatic local backups with a visible retention limit.** UAM writes one
  dated `uam-backup-auto-<date>.db` copy at the first start of each day. The
  default keeps the newest five; the limit is adjustable on **Data & Backup**
  and turning automatic backups off stops new copies and automatic cleanup.
  Manual, upgrade and restore safety copies are never pruned.
- **CLI included in releases.** The `.deb` installs `uam-cli` at
  `/usr/bin/uam-cli` backed by `/opt/uam/cli/UAM.Cli`, and the release workflow
  builds and uploads `UAM-Cli-<version>-win-x64.zip` containing the
  self-contained Windows CLI. Both packaged CLIs are smoke-tested, and
  `UAM.Cli --version` / `-V` prints the version.
- **Keyboard access and headless UI coverage.** Sidebar destinations have
  `Ctrl+1`–`Ctrl+9` and `Ctrl+Shift+1`–`Ctrl+Shift+4` shortcuts; focus order and
  screen-reader names are covered for the shell and reorganised pages.
  Headless tests cover transformation-card state changes, restore confirmation
  and failure states.
- **Current docs and protocol status.** Current documentation points at the
  registered v0.4 protocol (revision 4, `v0.4-registered`); no registered study
  data has been collected yet, so the aim claim remains untested.
- Full suite: 1223 tests (96 engine, 31 CLI, 881 desktop, 135 research, 80
  input).

## v1.2.8 — Game feedback capture, crosshair export, voice lines, menu reorganisation

Released 2026-12-21.

- **Menu and Settings reorganisation.** The sidebar now groups its 13 pages
  under small **Analyze**, **Practice**, **Input** and **App** headings. Three
  pages moved out of Settings: **Input** (input operating modes, boundary
  picker, gain controls, approved profile loader, start/stop/panic/resume and
  live hook status), **Game Feedback** (experimental calibration, saved profiles
  and the per-run capture checkbox) and **Data & Backup** (database path and
  counts, backup/export/restore, health/maintenance and data management).
  Settings keeps tutorial, appearance, window/tray, the Experimental Mode
  opt-in gate, updates, diagnostics and identity. A shared
  `TransformationCoordinator` owns the transformation session, run-summary and
  game-feedback capture state for the pages and the app shell (tray
  panic/resume, close-to-tray and quit cleanup). Experimental Mode remains in
  Settings; the Input and Game Feedback pages show a message and an **Open
  Settings** link when it is off. No database schema, preference file, input
  behaviour or safety rule changed.
- **Crosshair PNG export.** The Crosshair page has **Export PNG…** with a save
  dialog. The exporter renders the normalized crosshair with a transparent
  background, centered on the crosshair origin with offsets preserved, at a
  selectable 1×–8× scale. UAM does not create a game overlay or change the OS
  pointer; `uam.crosshair.json` is unchanged.
- **Pre-recorded voice assistant lines.** The Assistant page now uses 33 fixed
  lines (15 tips, 14 game comments, 4 compliments) from one embedded manifest,
  with no counts, percentages, durations, dates or game names read aloud. The
  offline recorder `scripts/generate-assistant-voice-bank.py` runs the user's
  Piper + RVC pipeline once at pitch -4 (CPU, offline) and writes 48 kHz mono
  PCM16 WAVs plus `bank.json` under `<voiceFolder>/lines/`; the bank is not
  shipped. At runtime the app only validates `bank.json`/WAV headers and plays
  the matching file with a local player: no Python process, model load,
  synthesis, temporary audio file or network. A missing or outdated bank shows
  the line text with a "voice bank incomplete" notice and the missing IDs.

### Experimental inferred game feedback capture

- The **Game Feedback** page has a separate **Game feedback (experimental)**
  section, off at every launch. Calibration records physical trigger pulls while the user starts it,
  keeps derived feature frames in memory and lets the user label finished pulls
  as hitmarkers or non-hitmarkers; it saves only a compact template plus
  validation counts and the audio source kind. A profile becomes valid only at
  50 labelled trigger pulls, 95% precision and 80% recall on an allowed source.
  No raw audio is written, logged, sent over the network or included in
  diagnostics.
- The per-run **Capture inferred feedback for this run** checkbox is separate
  from the private summary checkbox, unchecked at every launch, disabled while
  a run is active and reset when the run ends. With no validated profile or no
  audio source it stays unavailable. Per-process capture is preferred: Windows
  targets the game process tree with WASAPI process loopback (build 20348+) and
  Linux records the game's PipeWire stream with `pw-record --target`. The
  default-device WASAPI loopback or Linux default-output monitor is a
  system-wide fallback that needs the explicit warning. A capture failure never
  stops the transformation.
- Physical left-button pulls are paired with in-memory hitmarker detections.
  Overlapping trigger windows are marked ambiguous; held triggers and repeated
  fire are flagged `AutomaticFireUnsupported` and never show a rate. Runs are
  stored in the new `GameFeedbackRuns` table and profiles in
  `GameFeedbackProfiles` (migration `AddGameFeedback`), never in training
  tables. Backup and restore include them.
- **Transformation runs** detail has a labelled **Inferred game feedback
  (experimental)** section. The inferred rate appears only for a complete,
  validated and stable-source run, with the plain statement that it is inferred
  from audio and click timing, not game telemetry, and not evidence that the
  gains helped. There is no apply, optimize, recommend or profile action.
- Deleting a transformation summary deletes its linked feedback row in the same
  transaction; **Delete all summaries** deletes linked feedback rows too.
  Deleting a calibration profile is separate and keeps historical run
  snapshots. Architecture tests reject raw-audio model fields, audio file
  writes, network references, feedback reads from analysis/optimization/profile/
  history code and analysis/apply operations on the feedback service.

## v1.2.7 — Opt-in transformation run summaries

Released 2026-12-17.

- Transformation runs can now be reviewed descriptively. The Settings
  transformation card has a separate **Save a private summary of this run**
  checkbox, unchecked at every launch and not remembered across runs, and an
  inline **Summary capture is on for this run** note while capture is active.
  With the box unticked no observer is handed to the session and nothing is
  stored. A capture or store failure is shown in the card as “summary could not
  be saved” and the transformation still starts and stops normally.
- Capture is aggregate only: run id and UTC times, app version, platform,
  boundary, gain model/gains, adapter description, lifecycle status, matched and
  waiting time, transformed and passed-through counts, panic/resume/bypass,
  quality notes, and eight direction-sector plus six magnitude-band counters for
  movement that was actually transformed. It stores no raw deltas, cursor
  coordinates, per-event timestamps, titles, keystrokes or outcomes, and keeps
  no movement detail outside the matched boundary or during panic bypass. A
  small `uam.transformation-run.json` marker holds only metadata while a run is
  active; a leftover marker becomes an `Interrupted` partial record with zero
  counts at the next start.
- Summaries live in their own `TransformationRuns` SQLite table (migration
  `AddTransformationRuns`), never in training sessions or observations. Backup
  and restore include them. The new dedicated **Transformation runs** page lists
  runs with date, duration, boundary, status, transformed count and a factual
  one-line summary; the detail view shows configuration, what happened, coarse
  movement buckets and limits/completeness, including honest zero-movement,
  partial, truncated and capture-failed states. Per-run delete and a confirmed
  **Delete all summaries** are the only actions; there is no apply, optimize,
  recommend or send-to-analysis action and the page is separate from Training
  History and its filters/trends.
- Architecture tests now also reject any run-summary reference in analytics,
  optimization, profile or history application code, and pin the
  description-only service surface and the no-raw-movement model shape.
- Full suite: 1062 tests (89 engine, 30 CLI, 732 desktop, 135 research, 76
  input).

## v1.2.6 — Data management, explainability and reproducible releases

- Deterministic synthetic dataset generation is available as
  `UAM.Cli synthetic`, writing one canonical document per session from a
  seeded SplitMix64 generator. A repeatable performance harness over 150,000
  observations covers cold and warm page activation, startup composition,
  import, analysis, recommendation generation, search/filter and UI-thread
  blocking; it runs on schedule and manual dispatch in the build workflow and
  on tags, never on pull requests.
- **Settings** gained data management and database health. Import history lists
  observation and excluded-row counts and can delete a bad import after a
  confirmation that names the counts; sessions can be excluded in bulk with
  undo, old sessions can be archived atomically, and a session can be deleted
  as one action. Health runs `PRAGMA quick_check`, reports database and WAL
  sizes and the last backup, and offers checkpoint, `VACUUM`, `ANALYZE` and
  optimize with explicit disk-full and read-only messages.
- Recommendations carry persisted evidence: contributing games and sessions,
  leave-one-game prior influence, sample counts per bucket, cross-session
  dispersion, tracking quality and a confidence calibrated beyond sample count
  alone. The Optimization page shows it in an expander and older rows with no
  evidence still load.
- Study bundles can be exported from the CLI (`study-bundle`). Observations are
  de-identified with salted HMAC pseudonyms; the bundle records protocol
  revision and hash, participant/session metadata, a deterministic analysis
  command and result, per-file SHA-256 hashes, a manifest and `SHA256SUMS.txt`.
- Large imports report staged progress, can be cancelled with a clean rollback,
  remain idempotent on retry, and warm the shared analysis cache in the
  background after success.
- Accessibility and keyboard fixes cover the colour picker's saturation/value
  and hue canvases (arrow, Home/End, live readout), theme editor, profile
  mixing, lab controls and Settings controls, with headless coverage.
- Release packaging is reproducible: deterministic build flags, a stable path
  map, no debug symbols, a pinned `SOURCE_DATE_EPOCH` timestamp and a
  `release-provenance.json` naming commit, toolchain, flags and hashes.
  `scripts/verify-release.sh` verifies checksums, provenance and optional GPG
  signatures automatically in the release workflow before publication, and
  the packaged Linux and Windows artifacts are smoke-tested with `--self-test`
  before publishing.
- New headless and integration journeys cover backup/restore, seeded-database
  navigation across all pages, first-run tour persistence and theme restore
  after restart.
- Full suite: 1018 tests (89 engine, 30 CLI, 694 desktop, 135 research, 70
  input).

## v1.2.5 — Packaged self-test, concurrent access and faster pages

Released 2026-12-15.

- Page navigation no longer stalls the window for about half a second on a
  large database. Service reads run on worker threads instead of blocking the
  UI thread, and their results are cached on the shared `TrainingStoreFactory`
  until the database changes. The fingerprint covers the main file, the WAL
  and journal, SQLite's change counter and an explicit write revision that
  every write bumps in its own transaction, so a write or exclusion made
  through another store or the CLI is visible on the next read even before a
  checkpoint.
- Writes run in one transaction with that revision bump, and they retry with a
  short backoff when SQLite reports a busy or locked file. Two UAM processes,
  such as the app and the CLI, can now share one database without failing on
  the first collision. If the lock stays held, the app and the CLI say that
  another window or command is using the database, that no data was lost, and
  that a retry is safe, instead of raising a raw SQLite error.
- New multi-process tests start real `UAM.Cli` child processes against one
  file, hold a SQLite write lock, and check concurrent import and read, the
  retry path and the busy message.
- Repeated page activation reuses the cached observations, analysis and
  dashboard summary. Settings asks for lightweight SQL counts instead of
  building the whole analyzed model, and History and Progress use SQL
  aggregation (with the in-memory analyzer as a fallback when a session id
  repeats across groups). Profile, revision, recommendation and game-list
  reads are cached as well; provider health checks are offloaded without
  caching because they read authorization files outside the database.
- Re-opening an already migrated database skips `MigrateAsync`, so a read no
  longer writes to the WAL. A database from a newer build is still refused
  before any read or write.
- `tests/UAM.Desktop.Tests` now runs on xunit v3 with `Avalonia.Headless.XUnit`.
  Six headless tests cover the colour picker, theme editor save/reload and
  contrast warning, and profile mixing against SQLite. Servicing a profile
  selection no longer toggles the page busy flag while revisions load, so edit
  and export stay enabled.
- Added a `--self-test` health check to the desktop app. It boots the real
  Avalonia shell against a temporary data folder, opens and migrates the
  database, imports an embedded sample, checks the duplicate-import path, and
  opens every page against the stored data. It exits non-zero on any failure.
  The release workflow now runs it against the extracted `.deb` on Linux and
  the packaged single-file `.exe` on a Windows runner before publishing.
- New tests cover cache freshness across stores, SQL progress parity, duplicate
  session-id fallback and lightweight Settings activation.
- Full suite: 981 tests (89 engine, 27 CLI, 660 desktop, 135 research, 70
  input).

## v1.2.4 — Database migrations and a leave-one-game prior

Released 2026-12-14.

- The optimizer's player prior is a leave-one-game prior. `AnalysisResult` now
  carries `PriorModel`, built from the player's other games only, and
  `OptimizationService` blends against that instead of the all-games model. The
  selected game's rows therefore count once. With a single game the prior is
  empty and the game's estimate is used alone. The analysis page and the CLI
  table still show the all-games model, and the CLI prints how many games the
  prior used.

- The SQLite schema is now built by EF migrations. `InitialCreate` is the
  baseline and matches the schema v1.2.3 writes, so a database from any released
  build opens with every row kept: the first open repairs the old file with the
  additive statements, then records the baseline as applied instead of running
  it. A new file is created by `MigrateAsync`. A later destructive change is now
  a migration rather than hand-written SQL.
- A database written by a newer build is refused, not read. If the file records a
  migration id this build does not know, the open stops with
  `DatabaseNewerThanBuildException`, which names the id, before any read, write or
  migration. The message tells the user to open the file with the newer build, or
  to move it aside and restore an earlier copy.
- `Microsoft.EntityFrameworkCore.Design` is a build-time package only. Tooling
  finds the context through `UamDbContextFactory`.
- An adopted file is checked against the model before the baseline is stamped.
  If a table or column is still missing, the open fails with a message that names
  it and nothing is recorded, so a half-repaired file cannot look migrated.
- Four tests cover the path: a new file is built by the baseline, a pre-migration
  file is adopted with its rows and gains the new tables and columns, old
  duplicate import records still collapse to one per identity, and a file with a
  dropped column stops before the baseline is stamped.

## v1.2.3 — Theme polish, profile mixing and import limits

Released 2026-12-14.

- The custom theme editor has a real colour picker: a saturation/value square
  and a hue strip, both dragged with the mouse, beside the hex field. A new
  input-label colour token styles the small field labels, the preview shows a
  contrast warning when a text/background pair is below 4.5:1 (saving is still
  allowed), and every edit still updates the live preview and `uam.themes.json`.
- Themes can be transferred. **Export JSON…** writes the current draft as an
  `uam-theme` version 1 envelope; **Import JSON…** loads a file into the editor
  as an unsaved copy, so nothing changes until **Save and apply** is pressed.
- Two approved profiles can be mixed. Game Profiles has a mixing card: pick two
  profiles, set the share with a slider, name a new game id and save. Gains,
  DPI and sensitivity are weighted, missing gains count as neutral 1.0, and the
  mixed profile is stored as a manually edited approved profile. The target id
  must differ from both sources.
- Imports are bounded before anything is parsed or stored: 50 MiB per document
  and 1,000,000 observations. A larger file fails with
  `ImportLimitExceededException` (an `IOException`) and writes nothing.
- Fixed the Linux transformation error *Cannot describe the virtual mouse:
  Invalid argument (errno 22)*. The `UI_SET_*BIT` ioctls take a raw bit value,
  unlike the pointer-taking `EVIOCGRAB`, and now pass it correctly, so the
  virtual mouse probe succeeds.
- New per-user data folder. A fresh install keeps `uam.db` and its state files
  in `%LOCALAPPDATA%\UAM` on Windows or `~/.local/share/UAM` on Linux, and
  `UAM_DATA_DIR` overrides both. An existing working-directory install keeps its
  folder when it holds the marker files or an `imports/` folder.
- Release automation. `.github/workflows/release.yml` restores, builds, tests
  and runs `scripts/package.sh` on a tag or by hand, then publishes the assets.
  `scripts/update-readme-artifacts.sh` writes the README download block from the
  built checksums, so its numbers no longer go stale by hand.
- The package icon is now a square 256×256 image; the earlier file was not
  square and the desktop rescaled it unevenly.
- Dependencies are pinned by per-project `packages.lock.json` files. New
  architecture tests fail the build on a network reference, a missing lock file
  or a deletion call outside the state-file owners. `docs/theming.md` and
  `docs/security.md` document the theme tokens and the security properties.
- Full suite: 961 tests (89 engine, 24 CLI, 643 desktop, 135 research, 70 input).

## v1.2.2 — Licence file and theme editor save fix

Released 2026-12-13.

- Added a `LICENSE` file (MIT). The source and the earlier binaries had no terms
  of use; the README now names the licence and links to the file. The `.deb`
  installs the licence text as `/usr/share/doc/uam/copyright`.
- Saving a custom palette no longer closes the Settings “Custom theme colours”
  expander. The page is no longer rebuilt for a theme change it already repaints
  through theme resources, so the editor, its fields and its “Saved …” message
  stay in place after a save. Delete and reload keep the same behaviour.
- No engine, data or profile behaviour changed. The full suite is still 925
  tests (89 engine, 24 CLI, 607 desktop, 135 research, 70 input).

## v1.2.1 — Custom themes, first-run tour and interface audit fixes

- Themes are now editable. Settings → Appearance has a custom colour editor
  with a live preview: brand, surfaces, text, status colours and the advanced
  heatmap shades can each be set from a hex value with a swatch. A palette is
  saved under a name in `uam.themes.json` beside the database, appears in the
  sidebar theme picker, and survives restarts. Built-in palettes stay read-only;
  editing one starts a copy. Saving applies the palette to the whole app
  immediately, and a saved palette can be deleted.
- Added a short first-run tour (seven steps) that introduces the Dashboard,
  Integrations, Aim Analysis, Optimization, Game Profiles and Settings. It
  closes with Escape or Skip, can open the page it describes, and is shown once;
  the seen flag is stored in `uam.tutorial.json`. Replay it any time from the
  “Getting started” card in Settings.
- Finished the interface audit that started before v1.2.0. Empty pages no
  longer render their loading skeletons: Analysis hides the metric cards, tables
  and per-game sections until data exists, and Profiles hides its split view
  until a profile is selected. The speed-band tables gained header rows. A page
  notification now updates the whole page, so the empty state appears on the
  first load instead of after a second refresh.
- Integrations gained a real import card: choose a canonical training JSON file
  and import it through the normal validation, provenance and idempotency path,
  with a duplicate reported as such. The card shows the watched import folder’s
  full path. The UAM Lab controls now sit above the fixed-size canvas instead of
  beside it, so they stay usable at the supported window size, and a running
  session has an explicit Abort button in addition to the Escape key.
- Optimization shows a “No recommendations yet” hint when training data exists
  but nothing was generated, instead of two empty panels; the recommendation
  grid is hidden in that state. Disabled primary buttons now look disabled
  rather than like an active call to action.
- The sidebar keeps the page description in a tooltip and the page header
  rather than in every nav item, so all pages, including Settings, fit at the
  640 px minimum height. Settings moved its “Re-check database” action into the
  Local database card next to the counts it refreshes.
- Added tests for theme validation, palette persistence, the tutorial seen flag
  and tour coverage. Full suite: 925 automated tests (89 engine, 24 CLI, 607
  desktop, 135 research, 70 input).

## v1.2.0 — Linux input transformation, tray, cm/360 and replay derivation

- Input transformation now works on Linux as well as Windows. `UAM.Input.Linux`
  reads the mouse through evdev and writes the transformed movement to a uinput
  virtual device, reusing the same sector gains, boundary match and panic
  hotkey as the Windows low-level hook. The desktop app and `UAM.Cli transform`
  pick the adapter for the host; any other host gets an adapter that reports
  why it cannot transform instead of pretending to be ready. The `uam` package
  installs `99-uam-input.rules` under `/usr/lib/udev/rules.d` and tells the user
  to join the `input` group.
- Closing the window can now hide UAM to the system tray instead of quitting.
  The choice is off by default and persisted in `uam.tray.json` beside the
  database, so a desktop without a visible tray icon still quits normally. The
  tray menu restores the window, toggles the setting and quits.
- A second copy of the app now signals the first copy to come to the front and
  exits, instead of fighting over the database file, the imports folder and the
  global hotkey. The lock is a named mutex; the activation signal is a file in
  the temporary folder, because .NET named events are Windows-only.
- UAM Lab can match the game's cm/360: enter mouse DPI, in-game cm/360 and the
  OS pointer multiplier, and the simple grid spawns targets at the distance the
  flick needs on the mouse pad. The session shows the physical distance of the
  current target, clamps a radius that would leave the canvas and says so, and
  never changes the fixed distances of a scored study protocol.
- Added a removable `UAM.AimlabsExperimental` module behind the existing
  Experimental Mode + Aimlabs acknowledgement gate. It turns a local replay into
  a canonical `TrainingDocument` and imports it through the normal
  `ImportService` validation, provenance and idempotency path.
- Added schema-aware decoding for the raw Avro gameplay record (client schemas
  2.0 and 2.1); the structural packed-array scan remains as a warned fallback.
  Trials come from the recorded `TARGET_HIT` / `TARGET_MISS` outcomes rather
  than `PLAYER_SHOT`, because real replays often omit per-shot events while the
  outcomes are complete. Miss outcomes carry no target id, so they are
  attributed to the nearest live target, falling back to the nearest
  already-spawned target; that rule is written into each trial's source and is
  never presented as a decoded id. Target centres and angular radii are
  reconstructed with the capsule/sphere rule used by Aimlabs' own replay viewer.
  On 50 real replays recorded hits had a median endpoint error of about 0.6° and
  a maximum of about 6.4°; misses remain unbounded by design. Tracking modes
  (roughly 100 Hz outcome samples) are documented separately from discrete click
  shots. The stable app only sees `IAimlabsExperimentalModule`; replacing
  `AimlabsExperimentalComposition.Create` with the disabled module removes the
  whole path.
- Added a directional bias map to the Dashboard: the eight directional
  estimates the ring heatmap shows are projected into one confidence-weighted
  two-dimensional vector, so both views read from the same estimates and cannot
  disagree about which sectors carry data. A sector with no samples contributes
  nothing, and the readout never implies more confidence than the analyzer
  reports.
- Settings reports the Linux adapter state and the tray preference, and the
  transformation card and fallback message no longer describe transformation as
  Windows-only. The docs (`input-layer.md`, `experimental-mode.md`,
  `architecture.md`, `windows-smoke-test.md`) now cover both adapters.
- Fixed tests that had gone stale against the current Lab layout and cm/360
  calibration, and extended the research transform-path isolation check to
  `UAM.Input.Linux`. A host without libX11 now reports the front-window probe as
  unavailable instead of failing adapter construction, so a headless or minimal
  Linux environment can still open Settings.
- 917 automated tests: 89 engine, 24 CLI, 599 desktop, 135 research, 70 input.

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
- In a flat trend, `UAM.Cli progress` prints the same first-to-last error pair
  as History instead of a slope-derived number, so the two surfaces report the
  same movement. Aim Analysis now names non-zero speed bands that are below the
  confidence gate and the additional trials they need, not only bands with no
  movement. The History error-change header is renamed and the adjacent headers
  trim, so they no longer overlap at the default window width. These three
  changes came from the isolated [`v1.1` audit](v1.1-isolated-audit.md).
- Added a diagnostic bundle (version, OS, settings state, trace tail, crash
  report names) with optional path redaction.
- The Aimlabs replay derivation and the dashboard bias map landed after this
  tag; they are recorded in v1.2.0 above.
- The CLI and research banners print the assembly version, so the version has
  one source: `Directory.Build.props`.
- 894 automated tests: 89 engine, 24 CLI, 590 desktop, 135 research, 56 input.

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
