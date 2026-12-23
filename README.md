# Universal Adaptive Mouse (UAM)

**UAM v1.2 (stable)** — a provider-independent engine for learning a player's
aiming bias and generating conservative, game-specific optimization profiles,
with an Avalonia desktop app and a versioned, provenance-carrying import
pipeline.

The stable release adds two explicit, off-by-default surfaces: **Experimental
Mode**, a local opt-in that can enable Aimlabs canonical imports, and a
platform-neutral **input layer** with passive monitoring, controlled
calibration and future transformation modes. A Windows low-level mouse hook and
a Linux evdev/uinput adapter can scale movement inside one named application,
but only behind Experimental Mode and an explicit activation; no kernel driver
ships, and nothing is transformed automatically.

The v0.4 study protocol is **registered** (revision 4, tag
`v0.4-registered`) and its pilot and capture checks are recorded. No v0.4
study data has been collected yet. The v0.3 feature set and v0.4 research
tooling are implemented; the registered study still needs to be run and
analysed.

---

## Try UAM in five minutes

1. Open **Integrations** and run a UAM Lab grid session. The completed trial
   is imported automatically.
2. Open **Aim Analysis**. The directional map shows overshoot and undershoot
   per sector, with the confidence of each estimate.
3. Open **Optimization** and read the proposed gains. Approve only when the
   data is above the confidence gate.
4. Open **Game Profiles** to export the approved profile as JSON, TOML or INI,
   or to clone it for a second game.

The same loop works from a terminal: `UAM.Cli analyze`, then `import`, then
`profile export`. See [Run the pipeline](#run-the-pipeline).

---

## Status

Implemented through v0.3:

- Provider-neutral training observation model with JSON serialization.
- Pre-analysis validation (finite values, plausible timestamps, outlier guards).
- Directional (8-sector) and speed-band performance modeling.
- Confidence-weighted hybrid optimization recommendations.
- Explicit approval boundary between a recommendation and an approved profile.
- Game-specific profiles with a shared global player model as the prior.
- Local SQLite session storage (EF Core).
- A before/after gain diff on the Optimization page, with a ±5% sanity check
  and a live preview while the user edits the gains.
- Saved copies of earlier approved profiles. Every overwrite keeps the replaced
  profile, and a revert can itself be undone. A clone copies one profile to a
  second game id.
- Profile export to JSON, TOML or INI. JSON is the canonical round-trip format.
- CLI for the full pipeline: load → analyze → recommend → store → approve → export.
- Avalonia desktop app with thirteen pages grouped under Analyze, Practice,
  Input and App sections: Dashboard, Aim Analysis, Optimization, Game Profiles,
  Training History, Transformation runs, Integrations, Crosshair, Assistant,
  Input, Game Feedback, Data & Backup and Settings.
- Canonical versioned training documents (`schemaVersion` 1.0) carrying provider,
  capture method, source session id, observations, and optional raw capture.
- Idempotent import: identity is provider + source session + content hash. A
  duplicate updates import metadata only and writes no observations.
- Provider registry with maturity and terms positions. Integrations can only be
  built for providers whose terms are recorded as `Permitted`.
- Watched-folder import (`import --folder`) that re-scans safely on each event and
  never moves or deletes source files.
- UAM Lab: a first-party 2D pointer capture task whose completed trials are
  imported automatically and appear in the dashboard and history with no manual
  JSON handling.
- Experimental Mode: an explicit local opt-in in Settings that can enable
  canonical Aimlabs imports while keeping Aimlabs `Research` /
  `PermissionRequested`. See
  [`docs/experimental-mode.md`](docs/experimental-mode.md).
- A platform-neutral input layer with passive monitoring, controlled
  calibration and future transformation modes. It exposes normalized
  observations through an explicit sink and never references the adaptive
  engine. See [`docs/input-layer.md`](docs/input-layer.md).
- Experimental input transformation on Windows and Linux: an opt-in adapter
  that scales movement inside one named application, with a Simple X/Y gain
  model and an 8-sector model that blends one gain per direction. Windows uses
  a low-level mouse hook and transforms only while the named process is in the
  foreground. Linux reads physical mice through evdev and emits the scaled
  movement through a uinput virtual mouse, so raw-input and Flatpak
  applications see it too; when the compositor cannot report the front window,
  the boundary falls back to all applications. Linux needs the bundled
  `99-uam-input.rules` and membership of the `input` group.
  It is off by default, requires Experimental Mode and an explicit activation,
  and starts from the Input page or `UAM.Cli transform`. It may not name UAM's own
  process as the boundary, and it cannot run while a study session or Lab block
  is running (nor the reverse): a lease file beside the database keeps the two
  activities exclusive across processes. The Windows manual check list is
  [`docs/windows-smoke-test.md`](docs/windows-smoke-test.md).
- Opt-in transformation run summaries: the Input transformation card has a
  separate **Save a private summary of this run** checkbox, unchecked on every
  launch and not remembered, with a **Summary capture is on for this run**
  indicator while active. With it off, nothing is collected or written. With it
  on, UAM stores a private aggregate record in the dedicated `TransformationRuns`
  table: run metadata, boundary, gains, lifecycle status (`Completed`,
  `ExperimentalModeDisabled`, `ApplicationQuit`, `Interrupted`, `Truncated`,
  `CaptureFailed`), matched/waiting time, transformed and passed-through counts,
  panic/resume/bypass, quality flags and coarse direction/magnitude buckets for
  transformed movement only. It stores no raw movement, cursor coordinates,
  per-event times, titles, keystrokes or game outcomes, and it is excluded from
  diagnostic bundles and crash reports. The dedicated **Transformation runs**
  page lists and details stored runs with delete and confirmed clear-all only;
  it is separate from Training History and has no profile-adjustment action.
  Summaries are descriptive records, not evidence for changing gains or a
  profile.
- Experimental opt-in game feedback capture (inferred, not game telemetry): the
  separate **Game feedback (experimental)** section on the Game Feedback page is off at every
  launch. Calibration records physical trigger pulls only while the user starts
  it, keeps derived feature frames in memory and lets the user label finished
  pulls as hitmarker or non-hitmarker pulls; it stores a compact derived feature
  template and validation counts in `GameFeedbackProfiles`, and no raw audio is
  written or logged. A profile is usable only after the validation gate (at
  least 50 labelled trigger pulls, 95% precision, 80% recall) on an allowed
  source: per-process capture is preferred (Windows process-tree loopback, Linux
  per-application PipeWire), and system-wide capture needs the explicit
  system-audio warning accepted. The per-run **Capture inferred feedback for
  this run** checkbox is unchecked at every launch, disabled while a run is
  active and reset when the run ends. When on, physical left-button pulls are
  paired with in-memory hitmarker detections from the profile's audio source and
  stored as aggregate counts in the dedicated `GameFeedbackRuns` table, never
  in training tables. The Transformation runs detail adds a labelled **Inferred game
  feedback (experimental)** section; the inferred rate appears only for a
  complete, validated, stable-source run, and the section states that it is not
  game telemetry and not evidence that the gains helped. Capture failures never
  stop the transformation. Linked feedback rows go with summary delete and
  clear-all; profile delete is separate and keeps run snapshots.
- A directional bias map on the Dashboard that projects the eight ring
  estimates into one confidence-weighted vector.
- Session progress on the History page: mean absolute error and hit rate per
  session, the change against the previous session of the same scenario, the
  trend slope, the best session, the session spread and a plateau note. A list
  that mixes scenarios says so, because different tasks do not share a scale. A
  trend only counts as improving or getting worse when the change across the
  sessions is larger than the session spread. Otherwise it shows as flat.
  `UAM.Cli progress` prints the same trend from the same database, as text or
  JSON.
- Packaged-app `--self-test` health check run by the release workflow on both
  the extracted `.deb` and the Windows single-file executable before publishing.
- Data management and maintenance on **Data & Backup**: per-import history with
  observation and excluded-row counts, bulk session exclusion with undo,
  archive of old sessions, and an atomic one-step delete for a bad import or
  session after showing exactly what will be removed. **Database health** runs
  `PRAGMA quick_check`, reports database and WAL sizes plus the last backup,
  and offers safe checkpoint, `VACUUM`, `ANALYZE` and optimize actions with
  clear disk-full and read-only guidance.
- Recommendation explainability: each recommendation records the contributing
  games and sessions, leave-one-game prior influence, per-bucket sample counts,
  cross-session dispersion, tracking quality and a confidence calibrated beyond
  sample count alone. The Optimization page shows the evidence without
  approving anything.
- Reproducible releases: `scripts/package.sh` uses deterministic build flags,
  maps source paths, emits `release-provenance.json` (commit, toolchain, build
  flags and artifact hashes) and `scripts/verify-release.sh` checks checksums,
  provenance and optional GPG signatures in the release workflow.
- Crosshair overlay and PNG export: the Crosshair page can show the designed
  crosshair on a transparent, always-on-top, click-through window over a
  monitor you choose (Windows and X11 Linux, off by default, stops when UAM
  quits). The crosshair can stay centred on that monitor or follow the pointer.
  The page can also save it as a transparent PNG for use with an external
  overlay or crosshair tool. UAM does not capture the screen or change the OS
  pointer; `uam.crosshair.json` and its presets are unchanged.
- Optional voice assistant with pre-recorded lines: 43 fixed tips, compliments
  and game comments are recorded once, offline, from the user's own Piper + RVC
  voice at pitch -4 with `scripts/generate-assistant-voice-bank.py` into
  `<voiceFolder>/lines/` (`bank.json` version 2 plus WAVs; not shipped). At
  runtime the Assistant page only validates and plays the matching WAV locally
  — no Python process, model load, synthesis, temp audio or network — and shows
  a "voice bank incomplete" notice with missing IDs when the bank is absent or
  outdated. Game comments cover incomplete captures, unsupported automatic
  fire, single inferred rates and like-for-like comparisons (same game, profile
  version and audio source, at least 50 trigger pulls each); they never claim
  an outcome or that a gain setting helped.
- 1223 automated tests across five test projects, covering the engine,

Deliberately not included yet:

- A kernel virtual HID driver, a macOS transformation adapter, and any input
  transformation outside the Experimental Mode opt-in. A Linux session creates
  a temporary uinput virtual mouse, not a driver.
- Automatic Aimlabs service integration (replay research and an explicit
  experimental import gate only).
- Anti-cheat-sensitive game integrations.
- Code signing (the published binaries are unsigned), auto-update, and macOS packages.

---

<!-- release-artifacts:start -->
## Download and install (v1.2.9)

The v1.2.9 desktop binaries are published at
**[github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.2.9](https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.2.9)**:

| Platform | Asset | Size |
| --- | --- | --- |
| Windows 10/11 x64 | `UAM-1.2.9-win-x64.exe` | 52 MB |
| Linux x64 (Debian/Ubuntu/Kali) | `uam_1.2.9_amd64.deb` | 62 MB |
| Windows CLI x64 | `UAM-Cli-1.2.9-win-x64.zip` | 34 MB |

`SHA256SUMS.txt` ships beside them and checks out on the published files:

```bash
sha256sum -c SHA256SUMS.txt   # e712015e… UAM-1.2.9-win-x64.exe, 05324915… uam_1.2.9_amd64.deb, 5fdc24f2… UAM-Cli-1.2.9-win-x64.zip
```
<!-- release-artifacts:end -->

### Windows

Download the Windows `.exe` and run it. It is an unsigned single-file build, so
SmartScreen shows a warning; there is no signing certificate to verify. A fresh
install keeps `uam.db`, `uam.db.version`, `uam-experimental.json`,
`uam.themes.json`, `uam.tutorial.json`, `uam.boundaries.json` and `imports/` in
`%LOCALAPPDATA%\UAM`. An existing install that already has `uam.db` (or another
local state file) beside the executable keeps using that folder, so an upgrade
does not move or split existing data. Set `UAM_DATA_DIR` to choose a folder
explicitly.

### Linux (Debian/Ubuntu/Kali)

```bash
sudo apt install ./uam_1.2.9_amd64.deb
# or: sudo dpkg -i ./uam_1.2.9_amd64.deb

uam                # or launch "Universal Adaptive Mouse" from the menu
uam-cli --help     # command-line pipeline (same tool as the Windows CLI zip)
```

The package installs `/opt/uam` (the self-contained app), `/opt/uam/cli` (the
self-contained `UAM.Cli`), `/usr/bin/uam` and `/usr/bin/uam-cli` launchers,
`/usr/share/applications/uam.desktop`, a 256×256 hicolor icon and the licence
text in `/usr/share/doc/uam/copyright`. It depends on `libc6 (>= 2.34)`,
`libfontconfig1`, `libfreetype6`, `libx11-6`, `libice6`, `libsm6`,
`libxrandr2`, `libxi6`, `libgl1` and `libglib2.0-0`.
A fresh install keeps `uam.db`, `uam.db.version`, `uam-experimental.json`,
`uam.themes.json`, `uam.tutorial.json`, `uam.boundaries.json` and `imports/` in
`~/.local/share/UAM`; an existing install with local state in `$HOME` keeps
using `$HOME`. Set `UAM_DATA_DIR` to override either. Uninstall with
`sudo apt remove uam`; your data folder and its backups are left in place.

Before a build with a new version opens your database, UAM writes a copy beside
it, named `uam-backup-before-<version>-<date>.db`, and names that copy in
**Data & Backup**. Automatic local backups are on by default: at the first
start of each day UAM writes one dated `uam-backup-auto-<date>.db` copy beside
the database and keeps only the newest five automatic copies (the limit is
shown and adjustable on **Data & Backup**; turning automatic backups off stops
both new automatic copies and cleanup). Manual backups, upgrade copies and
restore safety copies are never removed by that limit. Two actions there keep
your data portable:
**Export my data** writes a copy to a path you choose, and **Restore from a
file** replaces the database with a copy you choose, keeping the file it
replaced as `uam-backup-replaced-<date>.db`. A restore needs a restart to load.
Uninstall with `sudo apt remove uam`; your database and its copies are left in
place.

### What the packages do not include

No macOS build is published. The binaries are **unsigned** and have no
auto-update. The CLI ships as a small Windows archive
(`UAM-Cli-<version>-win-x64.zip`, containing one self-contained `UAM.Cli.exe`)
and inside the `.deb` as `uam-cli`. The research tools (`UAM.Research`) are not
packaged; build them from source as described below. The v1.2.9 artifacts were
built from the `v1.2.9` tag by the release workflow. See
[`docs/release-readiness.md`](docs/release-readiness.md) for what was verified
and which release gates (CI) are still open.

---

## Licence

UAM is released under the MIT Licence; see [`LICENSE`](LICENSE). The binaries
are provided as they are, with no warranty. The experimental Aimlabs replay path
is covered by the same licence, but the provider's own terms still apply to any
replay you import.

---

## v0.4 research (registered, study not yet run)

v0.4 is a within-subject N-of-1 study of directional and speed sensitivity
adjustment in UAM Lab. The protocol is
[`docs/research/v0.4-protocol.md`](docs/research/v0.4-protocol.md), revision 4,
status **REGISTERED** (tag `v0.4-registered`, marker
`docs/research/v0.4-registration.json`). The pilot and capture checks are
recorded in [`docs/research/v0.4-run-log.md`](docs/research/v0.4-run-log.md);
no registered study data has been collected yet. The operational notes for
freezing and analysis are in
[`docs/research/README.md`](docs/research/README.md).

What exists in the repository today:

- **Training document schema 1.1**, adding study metadata: condition, applied
  gains and gains hash, block and trial indices, random seed, Latin-square row,
  `studyId`, gain-selection window, and hardware/display metadata. Schema 1.0
  documents remain valid.
- **Seeded Williams Latin-square schedule** for the four experimental
  conditions, with a seeded shuffle that assigns the four rows to a
  participant's four sessions and a separate seeded stream for the negative
  control.
- **Windowed motion transform**: gain selection uses a trailing window of input
  (proposed 40 ms) rather than a single delta, derives direction from net window
  displacement and speed from path length over the window, and never reads the
  target position. Sub-pixel movement is carried between samples.
- **Fixed Lab canvas**: a 640 × 640 logical canvas for every session. Plans are
  generated in that same coordinate space, so target distances and diameters
  keep their protocol pixel values and the source-to-canvas scale is exactly
  1.0. The required minimum for the current targets (300 px maximum distance,
  26 px diameter) is 626 × 626; a smaller canvas is refused with that size in
  the message rather than silently scaled.
- **Study session panel** on the Integrations page for the three protocol
  phases: instrument check, calibration and experimental. It collects
  participant id, per-session consent and acceleration attestation, then starts
  a generated plan through the normal validated import path.
- **Gain freezer with a hash-bound registration marker**: frozen gains are
  computed once by the audited freezer from eligible calibration rows and
  written to `docs/research/v0.4-frozen-gains.json`; the freeze is refused if
  the protocol file no longer matches the marker's SHA-256.
- **Pilot mode**: a rehearsal path that exists only before a marker does,
  writes `docs/research/v0.4-pilot-gains.json`, and tags everything it records
  as pilot data.
- **`UAM.Research` commands**: `export-blocks`, `freeze-gains` and
  `validate-capture`.
- **Offline analysis**: `research/analysis/analyze.py` for protocol sections 8,
  9 and 15, `research/analysis/simulate.py` for the pre-registration
  simulation, and committed synthetic fixtures with known, zero and
  negative-control effects.
- **Aimlabs replay decoder**: `UAM.Research aimlabs-replay` decodes the raw Avro
  gameplay record (schemas 2.0 and 2.1), with a structural packed-array scan as
  a warned fallback. It reports camera/target streams, decoded targets and
  events, companion statistics, target endpoints and unknown byte ranges. A
  removable experimental module can turn recorded hit/miss outcome events into
  canonical training rows while Experimental Mode is enabled. See
  [`docs/research/aimlabs-replay.md`](docs/research/aimlabs-replay.md).

### Safeguards

- Analysis scripts refuse to run without a registration marker unless
  `--allow-unverified` is passed, and then mark the report `UNVERIFIED`.
- Pilot sessions carry `isPilot`; study import rejects them.
- `docs/research/*-pilot-gains.json` is git-ignored.
- Frozen gains cannot be overwritten: a freeze is one-time.
- Pilot mode is unavailable once a registration marker exists.

### Registration

The protocol was registered at revision 4 on 2026-12-08 with the tag
`v0.4-registered`. The marker `docs/research/v0.4-registration.json` binds the
protocol, capture thresholds, analysis script, configuration and fixtures by
SHA-256. The section 18 decisions are fixed; any change now goes through the
amendment log (protocol section 16), not an edit in place. No registered study
data has been collected yet, so the main aim claim remains untested.

---

## Architecture decisions

### 1. Hybrid profiles

There is one underlying `PlayerModel` per player. A `GameProfile` stores only
adjustment parameters (`DirectionalGains`, `SpeedGains`, base sensitivity, DPI,
and in-game sensitivity) rather than a copy of the model. Game evidence is
blended with the global model using a pseudo-count prior, so a new game starts
from the player's general tendencies instead of a neutral blank slate.

### 2. Hybrid learning

The engine may analyze data continuously, but calculated changes are represented
as an `OptimizationRecommendation` and cannot be exported or applied until an
explicit approval step. Recommendations below the confidence gate or below the
noise floor are non-actionable and never reach the approval gate.

### 3. The engine is independent of the mouse input mechanism

`UAM.Analytics` and `UAM.AdaptiveEngine` depend only on `UAM.Core` models (and
`UAM.AdaptiveEngine` on `UAM.Analytics`). They have no knowledge of operating
systems, drivers, games, or input APIs. The reference graph is:

```text
UAM.Core                  (no project references)
UAM.Analytics             → Core
UAM.AdaptiveEngine        → Core, Analytics
UAM.Data                  → Core
UAM.Input                 → Core
UAM.Input.Windows         → Input
UAM.Desktop.Shared        → Core
UAM.Application           → Core, Analytics, AdaptiveEngine, Data, Input
UAM.Cli                   → Core, Analytics, AdaptiveEngine, Application, Data
UAM.Research              → Core, Analytics, Application, Data
UAM.Desktop.ViewModels    → Core, Application, Input, Desktop.Shared
UAM.Desktop               → Core, Application, ViewModels, Desktop.Shared

tests/
  UAM.AdaptiveEngine.Tests
  UAM.Desktop.Tests
  UAM.Input.Tests
  UAM.Research.Tests
```

Research code stays outside the shipped product. `ResearchArchitectureTests`
enforces three separate rules:

- `NoProductionProjectReferencesResearch`: no project under `src/` other than
  `UAM.Research` may reference `UAM.Research`.
- `ResearchReferencesOnlyTheLayersItUses`: `UAM.Research` may reference exactly
  `UAM.Core`, `UAM.Analytics`, `UAM.Application` and `UAM.Data`. `UAM.Application`
  is allowed because `freeze-gains` must call the audited `LabGainFreezer`
  rather than reimplement the fit.
- `ResearchAssemblyDoesNotLoadForbiddenAssemblies`: the compiled
  `UAM.Research` assembly must not reference `UAM.AdaptiveEngine`, `UAM.Desktop`,
  `UAM.Desktop.Shared`, `UAM.Desktop.ViewModels` or `UAM.Cli`.

The input layer consumes the same engine only through normalized observations
and an explicit sink; it cannot modify the engine's state.

More detail: [`docs/architecture.md`](docs/architecture.md) and
[`docs/release-notes.md`](docs/release-notes.md).

### 4. Experimental Mode

Experimental Mode is a local, off-by-default switch in Settings. Enabling it
requires the user to accept a visible Aimlabs warning; the acknowledgement time
and exact text are stored in `uam-experimental.json` beside the database.

While enabled, `ExperimentalProviderImportPolicy` admits Aimlabs canonical
documents, and `ExperimentalModeAuthorizationStore` derives an audited
`CanonicalTrainingImport` grant for Aimlabs from the baseline record. It never
admits a `NotPermitted` provider, never rewrites the registry, and never
connects to Aimlabs. The removable `UAM.AimlabsExperimental` module can also
turn a local replay's recorded hit/miss outcome events and camera movement into
canonical rows; those rows still pass the ordinary import validation,
provenance and idempotency checks. The CLI research document remains research
only.

Read [`docs/experimental-mode.md`](docs/experimental-mode.md) for the gate
sequence and failure behaviour.

### 5. Input operating modes

The input layer has three modes:

1. **Passive monitoring** — record normalized movement telemetry with a
   read-only Windows or Linux source; never alter mouse behavior. Recommended
   first.
2. **Controlled calibration** — run UAM Lab exercises and compare physical
   movement with target movement; never alter mouse behavior.
3. **Input transformation** — available on Windows and Linux in this build. It
   requires explicit user activation, Experimental Mode, a named application
   boundary and a loaded platform adapter; on any other platform, or without
   those, the mode is refused with the reason.

`InputModePolicy` is the single decision point; `InputSessionRunner` cannot run
a mode the policy refuses, and the experimental gate
(`ExperimentalInputTransformationService`) adds the opt-in on top of it. No
silent or automatic input modification exists. Read
[`docs/input-layer.md`](docs/input-layer.md).

---

## Requirements

- .NET 10 SDK (LTS)
- Linux, Windows, or macOS for the core/CLI
- Visual Studio 2026, Rider, or VS Code for editing

On this machine the SDK is installed side-by-side in `~/.dotnet` so it does not
disturb the system .NET 6 installation. Add it to your shell once:

```bash
export PATH="$HOME/.dotnet:$PATH"
```

To make it permanent, add that line to `~/.zshrc` or `~/.bashrc`. Verify with:

```bash
dotnet --version   # expected: 10.0.x
```

To install .NET 10 elsewhere:

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh -o dotnet-install.sh
chmod +x dotnet-install.sh
./dotnet-install.sh --channel 10.0
```

---

## Build and test

```bash
export PATH="$HOME/.dotnet:$PATH"

dotnet restore
dotnet build
dotnet test
```

`dotnet test UAM.slnx` currently passes 1223 tests: 96 in
`UAM.AdaptiveEngine.Tests`, 31 in `UAM.Cli.Tests`, 881 in
`UAM.Desktop.Tests`, 135 in `UAM.Research.Tests`, and 80 in
`UAM.Input.Tests`. See [`docs/release-readiness.md`](docs/release-readiness.md)
for the release review and its remaining open gates.

The 150,000-observation synthetic performance harness is tagged
`Category=Performance` and excluded from the normal test run. Run it with:

```bash
UAM_PERF_RUN=1 UAM_PERF_OUT=/tmp/uam-perf.jsonl \
  dotnet test tests/UAM.Desktop.Tests/UAM.Desktop.Tests.csproj \
  -c Release --filter "Category=Performance"
```

It measures deterministic dataset generation, import, startup composition,
cold and warm page activation, analysis, recommendation generation and
history filters, and prints one JSON line per measurement. The `build` workflow
runs it on a schedule, on manual dispatch and on tags, never on pull requests.

### Build the release artifacts

`scripts/package.sh` builds the three artifacts named in the download section:

```bash
scripts/package.sh            # writes to artifacts/
```

It reads the version from `Directory.Build.props`, publishes for `win-x64` and
`linux-x64`, and stages the Debian tree from `packaging/linux`, the udev rule
in `src/UAM.Input.Linux` and `LICENSE`. The output is
`UAM-<version>-win-x64.exe`, `uam_<version>_amd64.deb`,
`UAM-Cli-<version>-win-x64.zip`, `SHA256SUMS.txt` and
`release-provenance.json`. The `.deb` includes `uam-cli` (`/opt/uam/cli`).
The provenance file names the commit, ref, tag,
toolchain version, source date epoch, deterministic build flags and each
artifact's SHA-256 and byte size. `scripts/verify-release.sh [dir]` checks the
checksum file, the provenance hashes and any `SHA256SUMS.txt.sig` or
`.asc` signature; set `UAM_REQUIRE_PROVENANCE=1` or
`UAM_REQUIRE_SIGNATURE=1` to fail when they are absent. The release workflow
does this automatically after signing (when `RELEASE_GPG_PRIVATE_KEY` is
configured) and before publishing. It needs the .NET 10 SDK, `dpkg-deb` and
`zip`.
The Windows file is a cross-publish, so the script does not run it.
`SOURCE_DATE_EPOCH` pins the provenance timestamp.

---

## Run the pipeline

The two-observation sample is a serialization smoke test. It correctly produces
a **non-actionable** recommendation because confidence is zero below ten
samples per bucket:

```bash
dotnet run --project src/UAM.Cli -- samples/training-session.json
```

The extended synthetic sample has ten observations per direction sector, so it
exercises the full recommendation path:

```bash
dotnet run --project src/UAM.Cli -- \
  analyze samples/training-session-extended.json \
  --save \
  --db uam.db
```

`--save` writes through the same provider-authorization and provenance gate as
`import`; it does not write observations directly to the store.

Store and inspect sessions:

```bash
dotnet run --project src/UAM.Cli -- sessions --db uam.db

# Session-by-session trend, as a table or as JSON.
dotnet run --project src/UAM.Cli -- progress --db uam.db
dotnet run --project src/UAM.Cli -- progress --game valorant --json --db uam.db
```

### Import canonical documents

`import` accepts a versioned training document (or a legacy bare observation
array) and records provenance. Re-importing the same document reports
`Duplicate` and writes nothing:

```bash
dotnet run --project src/UAM.Cli -- \
  import samples/training-document.json --db uam.db

# Re-run: outcome is Duplicate, stored count is 0.
dotnet run --project src/UAM.Cli -- \
  import samples/training-document.json --db uam.db

# Scan a whole folder (files are left in place):
dotnet run --project src/UAM.Cli -- import --folder imports --db uam.db
```

Export requires explicit approval. Without `--approve`, the CLI refuses and
exits with code `2`:

```bash
dotnet run --project src/UAM.Cli -- \
  analyze samples/training-session-extended.json \
  --export out/valorant-profile.json

# After reviewing the recommendation:
dotnet run --project src/UAM.Cli -- \
  analyze samples/training-session-extended.json \
  --export out/valorant-profile.json \
  --approve
```

### CLI reference

```text
UAM.Cli analyze <training-session.json> [options]
UAM.Cli import <training-document.json> [--db <path>]
UAM.Cli import --folder <path> [--db <path>]
UAM.Cli sessions [--db <path>]
UAM.Cli transform --boundary <process> [--x-gain <n>] [--y-gain <n>]
    [--sector-gains g0,g1,g2,g3,g4,g5,g6,g7]
    [--seconds <n>] [--db <path>] [--experimental <path>]
    [--allow-extreme-gains]
UAM.Cli exclude-session <sessionId> --reason <reason>
    [--note <text>] [--actor <name>] [--db <path>]
UAM.Cli diagnostics [--out <dir>] [--db <path>] [--redact]
UAM.Cli progress [--game <id>] [--scenario <id>] [--json] [--db <path>]
UAM.Cli synthetic [--out <dir>] [--observations <n>] [--sessions <n>]
    [--seed <n>] [--game <id>] [--scenario <id>] [--participant <id>]
    [--start <iso>]
UAM.Cli study-bundle [--out <dir>] [--db <path>] [--game <id>]
    [--study <id>] [--protocol-revision <rev>] [--salt <s>]
UAM.Cli profile export --game <id> [--format json|toml|ini]
    [--out <path>] [--db <path>]
UAM.Cli profile clone --game <id> --as <newId> [--db <path>]
UAM.Cli profile revisions --game <id> [--db <path>]
UAM.Cli profile revert --game <id> --revision <id> [--db <path>]

Analyze options:
  --game <id>       Game to profile (default: first observation's game)
  --player <id>     Player id (default: player-001)
  --db <path>       SQLite database path (default: uam.db)
  --save            Store accepted observations through the import gate
  --export <path>   Export the approved profile as JSON
  --approve         Explicitly approve the recommendation for export
  --help            Show help

Import options:
  --db <path>       SQLite database path (default: uam.db)
  --folder <path>   Import every *.json document in a folder

Diagnostics options:
  --out <dir>       Bundle folder (default: beside the database)
  --redact          Reduce the home folder and full paths to file names
  --db <path>       SQLite database path (default: uam.db)

Progress options:
  --game <id>       Only sessions of this game
  --scenario <id>   Only sessions of this scenario
  --json            Print the trend as JSON instead of a table
  --db <path>       SQLite database path (default: uam.db)

Synthetic options:
  --out <dir>       Output folder for one document per session
                    (default: synthetic-data)
  --observations <n> Total observations (default: 150000)
  --sessions <n>    Number of sessions (default: 150)
  --seed <n>        Unsigned seed, decimal or 0x hex
  --game <id>       Game id (default: valorant)
  --scenario <id>   Scenario id (default: synthetic-gridshot)
  --participant <id> Participant id
  --start <iso>     First observation timestamp (UTC)

Study bundle options:
  --out <dir>       Bundle folder (default: beside --db)
  --game <id>       Only export this game
  --study <id>      Study id recorded in the manifest
  --protocol-revision <rev>  Protocol revision label
  --salt <s>        Pseudonym salt (stable across bundles)
  --db <path>       SQLite database path (default: uam.db)

Profile options:
  --game <id>       Approved profile to read or copy (required)
  --format <f>      json, toml or ini (default: json)
  --out <path>      Export file (default: exports/uam-profile-<game>.<f>)
  --as <newId>      Game id for the clone (required by clone)
  --revision <id>   Saved copy to restore (required by revert)
  --db <path>       SQLite database path (default: uam.db)

Exclude-session options:
  --reason <reason> Required: pointer-confinement-unavailable,
                    operator-interrupted, hardware-fault,
                    participant-withdrew or input-transformation-active
  --note <text>     Optional free-text detail, written to the log
  --actor <name>    Who excluded it (default: OS user name)
  --db <path>       SQLite database path (default: uam.db)
```

The shorthand `UAM.Cli session.json` remains supported.

### Excluding a completed attempt

A study attempt becomes excludable only when **every stored observation row**
of its `SessionId` carries an exclusion reason. A partially tagged attempt is
still treated as completed data and cannot be redone.

Use the audited command rather than editing the database:

```bash
dotnet run --project src/UAM.Cli -- \
  exclude-session 1-calibration-1 \
  --reason participant-withdrew \
  --note "asked to stop after block 2" \
  --actor researcher-1 \
  --db uam.db
```

`--reason` is restricted to the values defined in `StudyExclusionReasons`:
`pointer-confinement-unavailable`, `operator-interrupted`, `hardware-fault`,
`participant-withdrew` and `input-transformation-active`. Any other text is
refused and the allowed list is printed. `--note` is optional free text for the
audit trail. The last tag is also applied automatically when an input
transformation ran at some point during a session.

It writes that reason to every row of the session (no schema change) and
appends a JSON line with the UTC time, session id, reason, note, actor, row
count and database path to `uam-exclusions.log` next to the database. If a
`*-report.json` analysis report already exists in that directory, the command
prints a warning and records `lateExclusion` and the report names in the log;
the exclusion still proceeds, but the report must be regenerated. Only after all rows
are tagged may the same participant, plan and session number be redone; the redo
gets an `-attempt-N` id so it cannot share the original `SessionId`.

### UAM.Research commands

The research CLI supports the v0.4 operations. `--help` prints this usage:

```text
UAM.Research export-blocks --db <path> --out <directory>
UAM.Research freeze-gains --kind (frozen|pilot) --db <path>
    [--marker <json>] [--out <json>]
UAM.Research validate-capture (--document <json> |
    --timestamps <txt>) --nominal-hz <rate>
    [--thresholds <json>] [--marker <json>]
    [--allow-unverified]
    [--latency-ms <ms> --latency-method <name>]
    [--out <json>]
UAM.Research aimlabs-replay <replay.avro>
    [--metadata <json>] [--report <json>]
    [--document <json>] [--session <id>] [--scenario <name>]
    [--start-utc <iso8601>] [--pixels-per-degree <n>]
    [--no-track-fit]
UAM.Research --help
```

- `export-blocks` writes one canonical training document per stored block plus
  `block-metrics.csv` (participant, session, block, condition, warm-up
  exclusion, throughput, movement time, hit rate, absolute error and per-sector
  bias) and `exclusions.csv` (participant, session id, plan, reason and row
  count for excluded attempts, with no trial data).
- `freeze-gains` writes the gains file the desktop app loads. `--kind frozen`
  requires a registration marker and refuses to overwrite an existing freeze;
  `--kind pilot` is refused once a marker exists. `--db` has no default. Without
  `--out` it writes `docs/research/v0.4-frozen-gains.json` or
  `docs/research/v0.4-pilot-gains.json`.
- `validate-capture` reads Lab trajectory timestamps from a canonical document
  (or a plain timestamp list with `--timestamps`) and applies gates only from
  `--thresholds`. Without a marker it refuses to run unless
  `--allow-unverified` is passed, and the report is marked `UNVERIFIED`. Exit
  codes: `0` passed or ungated, `2` a gate failed, `1` usage or input error.
- `aimlabs-replay` decodes an Aimlabs `.avro` replay against the client schema
  (2.0 or 2.1) and, when that fails, falls back to the structural packed-array
  scan with a warning. `--report` writes the decoded gameplay, movement,
  derived trials and warnings; `--document` writes a research document. The CLI
  never imports it. The desktop's gated `UAM.AimlabsExperimental` module is the
  path that turns recorded replay outcomes into canonical training rows.

---

## How the v0.1 model works

1. **Validate.** Non-finite numbers, out-of-range directions, negative speeds,
   implausible timestamps, extreme error ratios, and undefined movement kinds
   are rejected before analysis.
2. **Group.** Observations are grouped into eight 45° direction sectors
   (0 = right, counter-clockwise) and three experimental speed bands
   (< 300 px/s, 300–899 px/s, ≥ 900 px/s).
3. **Estimate.** Each bucket reports sample count, mean signed error ratio, and
   confidence. Signed error is positive for overshoot and negative for
   undershoot. Confidence is `0` below 10 samples, otherwise
   `n / (n + 30)`.
4. **Blend.** Game-specific estimates are blended with the global model using
   `w = n / (n + 30)`. Missing game data leaves the global estimate in charge.
5. **Correct.** `correction = -0.15 × error × confidence`, clamped to ±2%.
   Corrections below 0.1% are treated as noise and left neutral. If confidence
   is below 20%, the gain stays at 1.0.
6. **Gate.** A recommendation is actionable only if at least one gain moved
   beyond the noise floor. Actionable recommendations always require approval.
7. **Export.** The approved `GameProfile` is serialized with camelCase JSON and
   string enum keys.

These constants are engineering defaults, not validated physiological
thresholds. The relationship between endpoint error and optimal sensitivity is
still a research question (see v0.4).

---

## Repository layout

```text
src/
  UAM.Core/            domain models, validation, JSON formats, provider registry
  UAM.Analytics/       directional/speed performance analysis
  UAM.AdaptiveEngine/  recommendations, approval boundary
  UAM.Data/            EF Core + SQLite storage, import records
  UAM.Input/           normalized input observations, telemetry, three modes
  UAM.Input.Windows/   low-level mouse hook and cursor transformation adapter
                       (Windows, Experimental Mode)
  UAM.Input.Linux/     evdev/uinput device transformation adapter
                       (Linux, Experimental Mode)
  UAM.Application/     import, provider health, experimental opt-in, watched
                       folder, UAM Lab engine, study freezer and gain gate
  UAM.Cli/             end-to-end test interface
  UAM.Research/        v0.4 research commands: export, freeze, capture validation
  UAM.Desktop/         Avalonia shell and composition root
  UAM.Desktop.ViewModels/  page view models (no Avalonia, no data layer)
  UAM.Desktop.Shared/  MVVM primitives, formatting, navigation catalog
tests/
  UAM.AdaptiveEngine.Tests/   engine, analytics, validation, data, serialization
  UAM.Desktop.Tests/          view models, workflow, import, Lab, registration
  UAM.Input.Tests/            normalization, telemetry, mode policy, sink
tools/
  UAM.Input.Harness/          prints synthetic raw/normalized/transformed
                              deltas without touching a device
  UAM.Research.Tests/         research commands, freezer, analysis scripts,
                              simulation, research architecture
research/
  analysis/
    analyze.py                  offline analysis (protocol 8, 9, 15)
    simulate.py                 pre-registration simulation
    config.example.json         proposed [DECISION] defaults, no built-ins
    fixtures/                   known-effect, zero-effect, negative-control data
samples/
  training-session.json          2-row serialization smoke test
  training-session-extended.json 80-row synthetic pipeline fixture
  training-document.json         canonical versioned import sample
docs/
  architecture.md
  experimental-mode.md           local opt-in gate for Aimlabs imports
  windows-smoke-test.md          manual checklist for the Windows hook
  input-layer.md                 normalized input boundary and three modes
  game-feedback-capture.md       design draft for inferred click/hit feedback
  release-readiness.md           release readiness review and open gates
  next-release.md                open work for the next release, with reasons
  research/
    v0.4-protocol.md            registered study protocol (revision 4)
    v0.4-registration.json      committed registration marker
    v0.4-registration.example.json
    capture-thresholds.example.json
    aimlabs-replay.md           replay decoder, track fit and open questions
    README.md                   registration, freeze and capture operations
```

---

## Known limitations

- The optimization math is a prototype, not a validated aiming algorithm.
- Confidence is reported with an evidence panel, but its calibration constants
  are engineering defaults rather than validated thresholds: sample count is
  adjusted by cross-session dispersion and tracking quality, and the panel shows
  the contributing games and sessions and the leave-one-game prior influence.
- The optimizer's player prior is a leave-one-game prior: it is built from the
  player's other games only, so the selected game cannot count twice in the
  blend. With a single game there is no prior, and the game's own estimate is
  used alone. The analysis page still shows the all-games model for comparison.
- Speed bands are fitted from the player's own sessions when there is enough
  data. With too little data the global defaults apply, and the page shows a
  note that says so.
- SQLite schema creation uses EF migrations with `InitialCreate` as the
  baseline. A database written before the migrations existed is still adopted
  without a rewrite: it is repaired with additive statements and stamped as
  already at the baseline. The unique-index repair for old duplicate import
  records runs only on that adoption path.
- Import identity uses the document's provider, source session id, and SHA-256
  content hash. Editing provenance fields creates a new document identity.
- UAM Lab measures 2D pointer flicks on a flat canvas. It is **not** first-person
  camera aiming and cannot model 3D sensitivity, field of view, or game-engine
  acceleration. Lab results must not be treated as game sensitivity measurements.
- Aimlabs and other third-party providers remain research/planned. Experimental
  Mode can admit a canonical Aimlabs document under the user's explicit local
  opt-in, but Aimlabs' registry entry stays `Research` /
  `PermissionRequested` and no Aimlabs service integration exists. Replay
  research output remains non-canonical because outcomes are undecoded.
- The platform-neutral input layer ships no OS hook, driver or virtual device.
  Read-only passive monitoring sources ship in `UAM.Input.Windows` and
  `UAM.Input.Linux`; they observe movement without blocking or changing it and
  need no Experimental Mode. The Windows hook and Linux evdev/uinput adapter
  are separate, Experimental-Mode-only transformation paths.
- The Windows transformation is cursor-level. It replaces physical movement
  with a scaled `SendInput` movement while the named process is in the
  foreground, so it affects applications that read the cursor position or
  `WM_MOUSEMOVE`. A game that reads raw device input (Raw Input, DirectInput)
  keeps seeing the physical movement and is **not** transformed.
- The Linux transformation is device-level. It grabs physical mice with evdev
  and emits movement through a temporary uinput virtual mouse, so applications
  that read the device or use raw input are affected too. Access needs the
  bundled udev rule and the `input` group; a compositor with no foreground
  query (for example GNOME Shell) makes the boundary apply to all
  applications. Other tools cannot read a mouse while the session holds it.
- On both platforms, injected movement can be detected by anti-cheat software,
  and a game's own pointer acceleration changes the result, so gains are
  approximate rather than a calibrated sensitivity. Use it in an offline or
  single-player application first. A session that nonetheless ran during a
  transformation (a bypass, or an older build) keeps its rows and is tagged
  `input-transformation-active` for exclusion.
- Transformation run summaries are opt-in, aggregate-only descriptions of one
  run. They are stored in the dedicated `TransformationRuns` table, never in
  training sessions or observations, and are not read by analysis,
  optimization or profile code. They contain no raw movement, coordinates,
  per-event times or game outcomes, so they cannot show that gains helped and
  are not evidence for profile adjustment. The marker file
  `uam.transformation-run.json` holds only run metadata while capture is active
  and is removed when the run is finalized; a leftover marker becomes an
  `Interrupted` partial record with zero counts. Stored summaries stay until the
  user deletes one or confirms **Delete all summaries** on the Transformation
  runs page.
- The crosshair overlay covers one chosen monitor and draws the crosshair
  either at its centre with the configured offset or at the pointer position
  while the pointer is on that monitor. It needs Windows or X11 Linux; on a
  native Wayland window it is refused, because UAM cannot make that window
  click-through. Exclusive full-screen games can cover it, and anti-cheat
  software may detect overlays. It starts off and closes when UAM quits.
- Inferred game feedback is a separate experimental opt-in and never affects
  training data, analysis, optimization or profile approval. It stores
  aggregate counts and calibration feature templates in `GameFeedbackRuns` and
  `GameFeedbackProfiles` only; no raw audio, clips, spectrograms, coordinates,
  per-event times, titles, keystrokes or outcomes are stored or logged. Per-
  process capture is preferred; the system-wide fallback includes other
  playback, needs an explicit warning, and the inferred rate is hidden until
  the validation gate and run checks pass. Deleting a summary deletes its
  linked feedback row; deleting a profile keeps historical run snapshots.
- Evaluation is offline. The v0.4 protocol is registered at revision 4, but no
  study data has been collected, and there is no completed controlled
  experiment showing that the proposed gains improve aim.
- During a Lab block the OS cursor is hidden, Avalonia pointer capture keeps
  receiving events, and X11 recentres the hidden pointer at the canvas edge.
  Recentre echoes are dropped and counted per block in the document's
  provider-specific capture payload. If confinement is unavailable (for
  example on Wayland), the study panel warns and the session carries the
  `pointer-confinement-unavailable` exclusion tag, which study import
  preserves on the stored rows and every analysis and export consumer
  (freeze, export-blocks, block metrics and `analyze.py`) applies. A failure
  is only evaluated while a block runs: cursor restore, capture release, a
  pointer outside the canvas on its way to Save & import, and a focus change
  after the final target never tag a session. Set `UAM_TRACE` to log capture,
  confinement, tag and save events with UTC timestamps to `~/uam-trace.log`
  (override with `UAM_TRACE_FILE`); tracing is off by default. An unhandled
  exception or an unobserved task failure always writes a small crash report
  to `UAM/crash` in the local application data folder. The next launch opens a
  window with that report's path, so a crash is findable even when the app was
  started from a desktop entry and nothing reaches a console.
- The Lab canvas is now a fixed 640 × 640 logical size and plans are generated
  at that size, so the mapping scale is 1.0. The mapping remains as a safety
  net. The physical canvas size is recorded per session; a separate logical size
  and display scale factor would need new `DisplayMetadata` fields, which would
  be a schema change and is therefore not stored yet.

---

## Roadmap

| Version | Focus |
| --- | --- |
| v0.1 | Core models, analytics, recommendations, CLI |
| v0.2 | Avalonia desktop app: dashboard, directional heatmap, profiles, history, approval workflow |
| v0.3 | Canonical versioned imports, provenance, idempotency, watched folder, provider registry and terms gate, UAM Lab capture |
| v0.4 | UAM Lab N-of-1 study of directional and speed adjustment, with preregistration tooling: schema 1.1 study metadata, Williams-square conditions, capture validation, hash-bound frozen gains, offline analysis and pre-registration simulation (protocol registered at revision 4; study not yet run) |
| v0.5 | Input sandbox independent of games and anti-cheat (delivered as the platform-neutral `UAM.Input` layer in v1.0) |
| v1.0 | Stable release: experimental opt-in for Aimlabs canonical imports, platform-neutral input layer with three operating modes, no OS hook or automatic transformation |
| v1.2.3 | Custom themes with a colour picker and import/export, profile mixing, import size and observation limits, Linux uinput fix, per-user data folder, release automation |
| v1.2.4 | EF Core migrations with an adopted baseline, a refusal of databases from newer builds, and a leave-one-game prior for the optimizer |
| v1.2.5 | Packaged-app `--self-test` run by the release workflow on both packages, an explicit write revision so caches stay correct across processes, a retry and clear message for a busy database, and faster page navigation |
| v1.2.6 | Synthetic performance harness, data management and database health, recommendation evidence, study bundles, import progress and cancellation, accessibility fixes, reproducible releases |
| v1.2.7 | Opt-in aggregate transformation-run summaries, a dedicated descriptive Transformation runs review page, and an interrupted-run marker |
| v1.2.8 | Experimental opt-in inferred game feedback capture, crosshair PNG export, pre-recorded voice assistant line bank, and Input / Game Feedback / Data & Backup pages with sidebar sections |
| v1.2.9 | Automatic game detection, read-only passive monitoring sources, generic CSV/table import, per-player speed bands, automatic local backups, CLI packaging, keyboard/accessibility coverage, headless state-transition tests, and crosshair overlay monitor selection/follow-cursor |
| next | Code signing and an update story, real-desktop smoke tests for the native paths, and a native Wayland overlay path. See [`future-plans.md`](future-plans.md) |

### Aimlabs research questions

Before designing the final connector, establish which of these are available
through legitimate telemetry or supported integration points:

- starting mouse position and target position
- full movement trajectory
- target acquisition time
- endpoint error and overshoot/undershoot direction
- movement speed

The analytics layer is deliberately provider-neutral so a second data source can
be added without making Aimlabs a hard dependency.

The current replay decoder and its experimental training path are documented in
[`docs/research/aimlabs-replay.md`](docs/research/aimlabs-replay.md). It now
decodes the client schema, so recorded hit/miss outcomes, target size and camera
movement are available. A removable, Experimental-Mode-gated module turns them
into canonical rows through the ordinary import pipeline; the CLI research
document remains research only.
