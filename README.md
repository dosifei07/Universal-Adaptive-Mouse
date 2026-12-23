# Universal Adaptive Mouse (UAM)

[![Licence: MIT](https://img.shields.io/badge/licence-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)](https://dotnet.microsoft.com/)
[![Platforms](https://img.shields.io/badge/platforms-Windows%20%7C%20Linux-lightgrey.svg)](#download)
[![Release](https://img.shields.io/github/v/release/dosifei07/Universal-Adaptive-Mouse)](https://github.com/dosifei07/Universal-Adaptive-Mouse/releases)

**UAM v1.3 (stable)** is a free, open-source desktop app that helps you
understand and tune your aiming. It learns your personal aiming bias from aim
training and turns that into conservative, game-specific sensitivity profiles
for you to review and approve.

- **Measure:** import aim-training sessions from a file, a folder, or the
  built-in **UAM Lab** task.
- **Analyze:** see where you overshoot or undershoot, by direction and by
  movement speed.
- **Approve:** review the suggested gains and the evidence behind them. UAM
  never applies a change without your explicit approval.
- **Export:** save an approved profile as JSON, TOML or INI for your game.

UAM is local-only. It has no accounts, no cloud service and no runtime network
access. A small optional voice assistant uses pre-recorded local audio files
that are not shipped with the app.

> **Read this first:** UAM is an aiming-analysis tool, not a cheat. Input
> transformation is optional, needs Experimental Mode and only scales movement
> inside the one app you name. No kernel driver ships, and nothing changes
> automatically. Some games treat input tools as against their rules, so read
> the safety notes before you use any transformation. See
> [Known limitations](#known-limitations).

---

## Contents

- [Download and install](#download)
- [Try UAM in five minutes](#try-uam-in-five-minutes)
- [Features](#features)
- [Documentation](#documentation)
- [Build and test](#build-and-test)
- [Run the pipeline from the CLI](#run-the-pipeline-from-the-cli)
- [How the model works](#how-the-model-works)
- [Development status and roadmap](#development-status-and-roadmap)
- [Known limitations](#known-limitations)
- [Licence](#licence)

---

<a id="download"></a>

<!-- release-artifacts:start -->
## Download and install (v1.3.1)

The v1.3.1 desktop binaries are published at
**[github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.3.1](https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.3.1)**:

| Platform | Asset | Size |
| --- | --- | --- |
| Windows 10/11 x64 | `UAM-1.3.1-win-x64.exe` | 52 MB |
| Linux x64 (Debian/Ubuntu/Kali) | `uam_1.3.1_amd64.deb` | 62 MB |
| Windows CLI x64 | `UAM-Cli-1.3.1-win-x64.zip` | 34 MB |

`SHA256SUMS.txt` ships beside them and checks out on the published files:

```bash
sha256sum -c SHA256SUMS.txt   # b29ffb53… UAM-1.3.1-win-x64.exe, 6898fab6… uam_1.3.1_amd64.deb, 2e148fc0… UAM-Cli-1.3.1-win-x64.zip
```
<!-- release-artifacts:end -->

<details>
<summary><strong>Install notes (Windows and Linux)</strong></summary>

### Windows

Download the `.exe` and run it. It is an unsigned single-file build, so
SmartScreen shows a warning. A fresh install keeps `uam.db`, `uam.db.version`,
`uam-experimental.json`, `uam.themes.json`, `uam.tutorial.json`,
`uam.boundaries.json` and `imports/` in `%LOCALAPPDATA%\UAM`. An existing
install that already has `uam.db` (or another local state file) beside the
executable keeps using that folder, so an upgrade does not move or split
existing data. Set `UAM_DATA_DIR` to choose a folder explicitly. The licence
and third-party notices are built into the app under **Settings → Licence and
third-party notices**, and the release also attaches `LICENSE` and
`THIRD-PARTY-NOTICES.md` beside the binaries.

### Linux (Debian/Ubuntu/Kali)

```bash
sudo apt install ./uam_1.3.1_amd64.deb
# or: sudo dpkg -i uam_1.3.1_amd64.deb

uam                # or launch "Universal Adaptive Mouse" from the menu
uam-cli --help     # command-line pipeline (same tool as the Windows CLI zip)
```

The package installs `/opt/uam` (the app), `/opt/uam/cli` (`UAM.Cli`),
`/usr/bin/uam` and `/usr/bin/uam-cli` launchers, a desktop entry, a 256×256
icon, the licence text in `/usr/share/doc/uam/copyright` and the third-party
notices under `/usr/share/doc/uam/`. It depends on
`libc6 (>= 2.34)`, `libfontconfig1`, `libfreetype6`, `libx11-6`, `libice6`,
`libsm6`, `libxrandr2`, `libxi6`, `libgl1` and `libglib2.0-0`.

A fresh install keeps its data in `~/.local/share/UAM`; an existing install
with local state in `$HOME` keeps using `$HOME`. Set `UAM_DATA_DIR` to override
either. Uninstall with `sudo apt remove uam`; your data folder and its backups
are left in place.

### Backups and moving your data

Before a new version opens your database, UAM writes a copy beside it named
`uam-backup-before-<version>-<date>.db` and names that copy on **Data &
Backup**. Automatic local backups are on by default: UAM writes one dated
`uam-backup-auto-<date>.db` copy at the first start of each day and keeps the
newest five (the limit is adjustable on **Data & Backup**). Manual backups,
upgrade copies and restore safety copies never count toward that limit.
**Export my data** saves a copy where you choose. **Restore from a file**
replaces the database and keeps the replaced file as
`uam-backup-replaced-<date>.db`. A restore needs a restart to load.

### Not included

No macOS build is published. The binaries are unsigned and have no
auto-update. The research tools (`UAM.Research`) are built from source. The
v1.3.1 artifacts were built from the `v1.3.1` tag by the release workflow. See
[`docs/release-readiness.md`](docs/release-readiness.md) for what was verified.

</details>

---

## Try UAM in five minutes

1. Open **Integrations** and run a UAM Lab grid session. The finished trial
   imports automatically.
2. Open **Aim Analysis**. The directional map shows overshoot and undershoot
   per sector, with the confidence of each estimate.
3. Open **Optimization** and read the proposed gains. Approve only when the
   data passes the confidence gate.
4. Open **Game Profiles** to export the approved profile as JSON, TOML or INI,
   or clone it for a second game.

The same loop works from a terminal with `UAM.Cli analyze`, `import` and
`profile export`. See [Run the pipeline from the CLI](#run-the-pipeline-from-the-cli).

---

## Features

### Desktop app

- **Thirteen pages** in four sections:
  - *Analyze*: Dashboard, Aim Analysis, Optimization, Game Profiles
  - *Practice*: Training History, Transformation runs, Integrations,
    Crosshair
  - *Input*: Assistant, Input, Game Feedback
  - *App*: Data & Backup, Settings
- **Dashboard bias map** that projects the eight direction estimates into one
  confidence-weighted vector.
- **Optimization with explainability:** each recommendation lists the games
  and sessions it came from, leave-one-game prior influence, sample counts,
  dispersion, tracking quality and calibrated confidence. Below the gate, or
  below the noise floor, nothing reaches the approval step.
- **Before/after preview** with a ±5% sanity check while you edit gains.
- **Saved profile copies** for every overwrite, with revert and undo. Clone a
  profile to a second game id.
- **Session progress on History:** mean absolute error and hit rate per
  session, change against the previous session of the same scenario, trend
  slope, best session and spread. Mixed scenarios are labelled, and a trend
  only counts when it beats the session spread.
- **Themes:** six flat themes, two opt-in Liquid Glass themes (light and dark),
  a custom theme editor with import/export, and switches for solid surfaces and
  reduced motion. See [`docs/theming.md`](docs/theming.md).
- **Data & Backup:** per-import history, bulk exclusion with undo, archive old
  sessions, an atomic one-step delete that shows what it removes, and database
  health tools (`quick_check`, sizes, last backup, checkpoint, `VACUUM`,
  `ANALYZE`).
- **Crosshair overlay:** show a crosshair on a transparent, always-on-top,
  click-through window on a monitor you choose (Windows and X11 Linux, off by
  default), centred on that monitor or following the pointer. You can also
  save it as a transparent PNG.
- **Optional voice assistant:** 43 fixed tips, compliments and game comments
  from a line bank you record once, offline, with your own voice. At runtime
  UAM only validates and plays local WAV files. It shows a notice when the bank
  is absent or outdated.

### Data and import

- **Canonical training documents** (`schemaVersion` 1.0 and 1.1) with provider,
  capture method, source session id, observations and optional raw capture.
- **Idempotent import:** identity is provider + source session + content hash.
  A duplicate updates import metadata only.
- **Provider registry** with maturity and terms positions. New integrations
  require terms marked `Permitted`.
- **Watched-folder import** (`import --folder`) that scans safely on each event
  and never moves or deletes source files.
- **Generic CSV/table import** and a small local SQLite store (EF Core) with
  a leave-one-game prior for the optimizer.

### UAM Lab

- A first-party 2D pointer capture task. Completed trials import
  automatically and appear on the Dashboard and History with no manual JSON.
- The canvas is a fixed 640 × 640 logical size for every session. Plans use the
  same coordinate space, so distances and diameters keep their pixel values.

### Experimental features (all off by default)

<details>
<summary><strong>Experimental Mode and Aimlabs imports</strong></summary>

Experimental Mode is a local switch in **Settings**. Enabling it requires
accepting a visible Aimlabs warning; the time and exact text are stored in
`uam-experimental.json` beside the database. While enabled, UAM can admit
canonical Aimlabs documents and a removable module can turn recorded replay
outcomes into canonical training rows through the normal import checks.
Aimlabs stays `Research` / `PermissionRequested` in the registry. UAM never
connects to Aimlabs. See [`docs/experimental-mode.md`](docs/experimental-mode.md)
and [`docs/research/aimlabs-replay.md`](docs/research/aimlabs-replay.md).

</details>

<details>
<summary><strong>Input layer and transformation</strong></summary>

The input layer has three modes: **passive monitoring** (read-only, never
changes movement), **controlled calibration**, and **input transformation**
(needs Experimental Mode, a named application, and explicit activation).

On Windows, transformation uses a cursor-level low-level mouse hook. On Linux,
it reads physical mice through evdev and sends scaled movement through a
temporary uinput virtual mouse, so raw-input and Flatpak apps see it too.
Linux needs the bundled `99-uam-input.rules` and membership of the `input`
group. UAM cannot tell the input layer to transform its own process, and
transformation cannot run while a study session or Lab block runs (or the
reverse): a lease file beside the database keeps them exclusive.

Read [`docs/input-layer.md`](docs/input-layer.md). The Windows manual check
list is [`docs/windows-smoke-test.md`](docs/windows-smoke-test.md).

</details>

<details>
<summary><strong>Transformation run summaries</strong></summary>

The Input transformation card has a **Save a private summary of this run**
checkbox, unchecked on every launch, with a **Summary capture is on for this
run** indicator while active. With it on, UAM stores a private aggregate
record in `TransformationRuns`: run metadata, boundary, gains, lifecycle
status, matched/waiting time, transformed and passed-through counts,
panic/resume/bypass, quality flags and coarse direction/magnitude buckets for
transformed movement only. It stores no raw movement, cursor coordinates,
per-event times, titles, keystrokes or game outcomes, and it is excluded from
diagnostic bundles and crash reports. The **Transformation runs** page lists
and details stored runs with delete and confirmed clear-all only. Summaries are
descriptive, not evidence for changing gains.

</details>

<details>
<summary><strong>Inferred game feedback</strong></summary>

The **Game feedback (experimental)** section on the Game Feedback page is off
at every launch. Calibration records physical trigger pulls only while you
start it, keeps derived feature frames in memory and lets you label finished
pulls as hitmarker or non-hitmarker. It stores a compact derived template and
validation counts in `GameFeedbackProfiles`; no raw audio is written or
logged. A profile is usable only after the validation gate (at least 50
labelled pulls, 95% precision, 80% recall) on an allowed source. Per-process
capture is preferred; system-wide capture needs the explicit system-audio
warning accepted. With **Capture inferred feedback for this run** on, pulls
are paired with in-memory hitmarker detections and stored as aggregate counts
in `GameFeedbackRuns`, never in training tables. The inferred rate appears only
for a complete, validated, stable-source run, and the page states that it is
not game telemetry and not evidence that the gains helped. See
[`docs/game-feedback-capture.md`](docs/game-feedback-capture.md).

</details>

---

## Documentation

| Document | What it covers |
| --- | --- |
| [`docs/architecture.md`](docs/architecture.md) | Layers, dependency rules and design decisions |
| [`docs/theming.md`](docs/theming.md) | Themes, Liquid Glass material, effects and compatibility |
| [`docs/experimental-mode.md`](docs/experimental-mode.md) | Experimental Mode and Aimlabs import gate |
| [`docs/input-layer.md`](docs/input-layer.md) | Normalized input boundary and three modes |
| [`docs/game-feedback-capture.md`](docs/game-feedback-capture.md) | Inferred game feedback design |
| [`docs/windows-smoke-test.md`](docs/windows-smoke-test.md) | Manual check list for the Windows hook |
| [`docs/release-readiness.md`](docs/release-readiness.md) | Release review and open gates |
| [`docs/next-release.md`](docs/next-release.md) | Open work for the next release |
| [`docs/research/v0.4-protocol.md`](docs/research/v0.4-protocol.md) | Registered v0.4 study protocol (revision 4) |
| [`docs/research/README.md`](docs/research/README.md) | Registration, freeze and capture operations |
| [`future-plans.md`](future-plans.md) | Done work and forward plan |
| [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md) | Third-party packages and icon licence |

---

## Build and test

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/) (LTS). Linux, Windows
or macOS for the core and CLI; Visual Studio 2026, Rider or VS Code to edit.

```bash
dotnet restore
dotnet build
dotnet test
```

The suite has **1245 tests**: 96 in `UAM.AdaptiveEngine.Tests`, 31 in
`UAM.Cli.Tests`, 903 in `UAM.Desktop.Tests`, 135 in `UAM.Research.Tests` and
80 in `UAM.Input.Tests`. See
[`docs/release-readiness.md`](docs/release-readiness.md) for the release review.

If `dotnet` is not on your PATH and the SDK is in `~/.dotnet`, run:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet --version   # expected: 10.0.x
```

<details>
<summary><strong>Synthetic performance harness</strong></summary>

The 150,000-observation harness is tagged `Category=Performance` and excluded
from the normal run:

```bash
UAM_PERF_RUN=1 UAM_PERF_OUT=/tmp/uam-perf.jsonl \
  dotnet test tests/UAM.Desktop.Tests/UAM.Desktop.Tests.csproj \
  -c Release --filter "Category=Performance"
```

It measures dataset generation, import, startup composition, cold and warm
page activation, analysis, recommendation generation and history filters, and
prints one JSON line per measurement. CI runs it on a schedule, on manual
dispatch and on tags, never on pull requests.

</details>

<details>
<summary><strong>Build the release artifacts</strong></summary>

```bash
scripts/package.sh            # writes to artifacts/
```

The script reads the version from `Directory.Build.props`, publishes for
`win-x64` and `linux-x64`, and stages the Debian tree from `packaging/linux`,
the udev rule in `src/UAM.Input.Linux` and `LICENSE`. It writes
`UAM-<version>-win-x64.exe`, `uam_<version>_amd64.deb`,
`UAM-Cli-<version>-win-x64.zip`, `SHA256SUMS.txt` and
`release-provenance.json`. The provenance file names the commit, ref, tag,
toolchain version, source date epoch, deterministic build flags and each
artifact's SHA-256 and byte size. `scripts/verify-release.sh [dir]` checks
checksums, provenance hashes and any signature; set `UAM_REQUIRE_PROVENANCE=1`
or `UAM_REQUIRE_SIGNATURE=1` to fail when they are absent. `SOURCE_DATE_EPOCH`
pins the provenance timestamp. It needs the .NET 10 SDK, `dpkg-deb` and `zip`.
The Windows file is a cross-publish, so the script does not run it.

</details>

---

## Run the pipeline from the CLI

The two-observation sample is a serialization smoke test. It correctly gives a
**non-actionable** recommendation because confidence is zero below ten samples
per bucket:

```bash
dotnet run --project src/UAM.Cli -- samples/training-session.json
```

The extended synthetic sample has ten observations per sector, so it runs the
full recommendation path:

```bash
dotnet run --project src/UAM.Cli -- \
  analyze samples/training-session-extended.json \
  --save \
  --db uam.db
```

`--save` goes through the same authorization and provenance gate as `import`.
Import a canonical document, or scan a folder (files stay in place):

```bash
dotnet run --project src/UAM.Cli -- import samples/training-document.json --db uam.db
dotnet run --project src/UAM.Cli -- import --folder imports --db uam.db

dotnet run --project src/UAM.Cli -- sessions --db uam.db
dotnet run --project src/UAM.Cli -- progress --db uam.db
dotnet run --project src/UAM.Cli -- progress --game valorant --json --db uam.db
```

Re-importing the same document reports `Duplicate` and writes nothing. Export
needs explicit approval; without `--approve` the CLI exits with code `2`:

```bash
dotnet run --project src/UAM.Cli -- \
  analyze samples/training-session-extended.json \
  --export out/valorant-profile.json \
  --approve
```

<details>
<summary><strong>CLI command reference</strong></summary>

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

</details>

<details>
<summary><strong>Excluding a completed study attempt</strong></summary>

An attempt is excludable only when **every stored observation row** of its
`SessionId` carries an exclusion reason. A partially tagged attempt still
counts as completed data.

```bash
dotnet run --project src/UAM.Cli -- \
  exclude-session 1-calibration-1 \
  --reason participant-withdrew \
  --note "asked to stop after block 2" \
  --actor researcher-1 \
  --db uam.db
```

`--reason` must be one of `pointer-confinement-unavailable`,
`operator-interrupted`, `hardware-fault`, `participant-withdrew` or
`input-transformation-active`. The command tags every row of the session,
appends a JSON line to `uam-exclusions.log` beside the database and warns if an
existing `*-report.json` is now stale. An automatic tag is also applied when an
input transformation ran during a session. Only a fully tagged attempt can be
redone, and the redo gets an `-attempt-N` id.

</details>

---

## How the model works

1. **Validate.** Reject non-finite values, out-of-range directions, negative
   speeds, implausible timestamps, extreme error ratios and unknown movement
   kinds.
2. **Group.** Use eight 45° direction sectors (0 = right, counter-clockwise)
   and three speed bands (< 300 px/s, 300–899 px/s, ≥ 900 px/s).
3. **Estimate.** Each bucket reports sample count, mean signed error ratio and
   confidence. Positive error is overshoot; negative is undershoot. Confidence
   is `0` below 10 samples, otherwise `n / (n + 30)`.
4. **Blend.** Blend game estimates with the global model using
   `w = n / (n + 30)`. Missing game data leaves the global estimate in charge.
5. **Correct.** `correction = -0.15 × error × confidence`, clamped to ±2%.
   Corrections below 0.1% count as noise. Below 20% confidence, the gain stays
   at 1.0.
6. **Gate.** A recommendation is actionable only when at least one gain moves
   beyond the noise floor. Actionable recommendations always need approval.
7. **Export.** Serialize the approved `GameProfile` with camelCase JSON and
   string enum keys.

These constants are engineering defaults, not validated physiological
thresholds. The link between endpoint error and best sensitivity is still a
research question (see [Research](#research)).

---

## Research

v0.4 is a within-subject N-of-1 study of directional and speed sensitivity
adjustment in UAM Lab. The protocol is
[`docs/research/v0.4-protocol.md`](docs/research/v0.4-protocol.md), revision 4,
status **REGISTERED** (tag `v0.4-registered`, marker
`docs/research/v0.4-registration.json`). The pilot and capture checks are in
[`docs/research/v0.4-run-log.md`](docs/research/v0.4-run-log.md). **No
registered study data has been collected yet, so the main aim claim is
untested.**

<details>
<summary><strong>What exists for v0.4 today</strong></summary>

- **Training document schema 1.1** with study metadata: condition, applied
  gains and hash, block and trial indices, random seed, Latin-square row,
  `studyId`, gain-selection window and hardware/display metadata. Schema 1.0
  documents remain valid.
- **Seeded Williams Latin-square schedule** for the four conditions, plus a
  separate seeded stream for the negative control.
- **Windowed motion transform:** gain selection uses a trailing window (40 ms)
  of input, derives direction from net displacement and speed from path length,
  and never reads the target position. Sub-pixel movement carries between
  samples.
- **Fixed Lab canvas** (640 × 640) so distances and diameters keep protocol
  values. A smaller canvas is refused instead of scaled.
- **Study session panel** on Integrations for the instrument check, calibration
  and experimental phases.
- **Gain freezer** with a hash-bound registration marker; frozen gains cannot
  be overwritten. **Pilot mode** is available only before a marker exists and
  tags every row as pilot data.
- **`UAM.Research` commands:** `export-blocks`, `freeze-gains`,
  `validate-capture`, `aimlabs-replay`.
- **Offline analysis:** `research/analysis/analyze.py`, `simulate.py` and
  committed synthetic fixtures.
- **Aimlabs replay decoder** for recorded outcomes, with a removable
  Experimental-Mode-gated import path.

Analysis refuses to run without a registration marker unless
`--allow-unverified` is passed, and then marks the report `UNVERIFIED`.
See [`docs/research/README.md`](docs/research/README.md) for operations.

</details>

---

## Development status and roadmap

<details open>
<summary><strong>Implemented through v1.3</strong></summary>

- Provider-neutral observation model, pre-analysis validation, directional and
  speed-band modeling, and confidence-weighted recommendations.
- Explicit approval boundary, game-specific profiles with a leave-one-game
  prior, saved profile copies with revert/undo, and JSON/TOML/INI export.
- Local SQLite storage (EF Core) with migrations, additive baseline adoption
  and a refusal of databases from newer builds.
- Full CLI pipeline: load → analyze → recommend → store → approve → export,
  plus import, folder scan, sessions, progress, diagnostics, synthetic data,
  study bundles and profile management.
- Avalonia desktop app with thirteen pages, themes, custom theme editor and
  opt-in Liquid Glass material.
- Canonical versioned documents, idempotent import, provider registry with
  terms gate, watched folders and UAM Lab capture.
- Platform-neutral input layer with passive monitoring, calibration and
  opt-in transformation on Windows and Linux.
- Run summaries, inferred game feedback capture, crosshair overlay and PNG
  export, and a local pre-recorded voice assistant.
- Packaged `--self-test` in the release workflow, reproducible builds with
  provenance and checksum verification, automatic local backups and database
  health tools.

</details>

| Version | Focus |
| --- | --- |
| v0.1 | Core models, analytics, recommendations, CLI |
| v0.2 | Avalonia desktop app: dashboard, directional heatmap, profiles, history, approval workflow |
| v0.3 | Canonical imports, provenance, idempotency, watched folder, provider gate, UAM Lab capture |
| v0.4 | UAM Lab N-of-1 study tooling (protocol registered at revision 4; study not yet run) |
| v0.5 | Input sandbox independent of games and anti-cheat (shipped as `UAM.Input` in v1.0) |
| v1.0 | Stable release: Experimental Mode Aimlabs import, input layer, no automatic transformation |
| v1.2.x | Themes and Liquid Glass material, profile mixing, migrations, self-test, performance harness, data management, run summaries, game feedback capture, crosshair export, voice assistant, passive monitoring, CSV import, automatic backups, CLI packaging |
| v1.3.x | Infinity-Gen-Icons sidebar and action icons, opt-in Liquid Glass material with effect switches, 43-line voice assistant with post-run game comments and capture comparisons |
| next | Code signing and an update story, real-desktop smoke tests for native paths, a native Wayland overlay path. See [`future-plans.md`](future-plans.md) |

---

## Architecture

UAM keeps the analytics engine independent of operating systems, drivers, games
and input APIs:

```text
src/
  UAM.Core/                domain models, validation, JSON formats, provider registry
  UAM.Analytics/           directional/speed performance analysis
  UAM.AdaptiveEngine/      recommendations, approval boundary
  UAM.Data/                EF Core + SQLite storage, import records
  UAM.Input/               normalized input observations, telemetry, three modes
  UAM.Input.Windows/       mouse hook and cursor transformation (Windows, experimental)
  UAM.Input.Linux/         evdev/uinput adapter (Linux, experimental)
  UAM.Application/         import, provider health, opt-in gates, Lab engine, study freezer
  UAM.Cli/                 end-to-end CLI
  UAM.Research/            v0.4 research commands (outside the shipped product)
  UAM.Desktop/             Avalonia shell and composition root
  UAM.Desktop.ViewModels/  page view models (no Avalonia, no data layer)
  UAM.Desktop.Shared/      MVVM primitives, formatting, navigation catalog
tests/
  UAM.AdaptiveEngine.Tests/  engine, analytics, validation, data, serialization
  UAM.Cli.Tests/             CLI commands
  UAM.Desktop.Tests/         view models, workflow, import, Lab, themes, registration
  UAM.Input.Tests/           normalization, telemetry, mode policy, sink
  UAM.Research.Tests/        research commands, freezer, analysis, architecture rules
research/
  analysis/                  offline analysis, simulation, config and fixtures
samples/                     small serialization and pipeline fixtures
docs/                        guides, reviews and the v0.4 registration set
tools/                       input harness, icon generator and source SVGs
licenses/                    third-party licence texts
scripts/                     packaging, verification, README update, voice bank
```

Design rules enforced by tests:

- **Hybrid profiles:** one `PlayerModel` per player; a `GameProfile` stores only
  adjustment parameters, blended with the global model by a pseudo-count prior.
- **Approval boundary:** recommendations cannot be exported or applied until
  explicit approval.
- **Layered dependencies:** analytics and engine depend only on `UAM.Core`.
- **Research isolation:** no shipped project references `UAM.Research`, and the
  research assembly loads no engine, app or CLI assembly.

More detail in [`docs/architecture.md`](docs/architecture.md) and
[`docs/release-notes.md`](docs/release-notes.md).

---

## Known limitations

<details open>
<summary><strong>Read before using transformation or study features</strong></summary>

- The optimization math is a prototype, not a validated aiming algorithm.
  Confidence constants are engineering defaults, and the panel shows the
  contributing games and sessions.
- With a single game there is no leave-one-game prior, so the game's own
  estimate is used alone. Speed bands use global defaults when data is thin.
- UAM Lab measures 2D pointer flicks on a flat canvas. It is **not**
  first-person camera aiming and cannot model 3D sensitivity, field of view or
  game-engine acceleration. Do not treat Lab results as game sensitivity.
- **Windows transformation** is cursor-level: it affects apps that read the
  cursor or `WM_MOUSEMOVE`. Games that read raw device input keep seeing
  physical movement and are not transformed.
- **Linux transformation** is device-level: it grabs physical mice and emits
  through a temporary uinput mouse, so raw-input apps are affected too. It
  needs the udev rule and the `input` group. With a compositor that has no
  foreground query (for example GNOME Shell), the boundary applies to all apps.
  Other tools cannot read the mouse while the session holds it.
- On both platforms, injected movement can be detected by anti-cheat software,
  and a game's own pointer acceleration changes the result. Gains are
  approximate. Try it in an offline or single-player app first. A session that
  ran during transformation keeps its rows and is tagged
  `input-transformation-active` for exclusion.
- Run summaries are opt-in, aggregate-only descriptions of one run, stored in
  `TransformationRuns` and never read by analysis or profile code. They store
  no raw movement, coordinates, per-event times or outcomes, so they cannot
  show that gains helped. A leftover `uam.transformation-run.json` marker
  becomes an `Interrupted` record with zero counts.
- Crosshair overlay needs Windows or X11 Linux; native Wayland windows are
  refused because UAM cannot make them click-through. Exclusive full-screen
  games can cover it, and anti-cheat software may detect overlays. It starts
  off and closes when UAM quits.
- Inferred game feedback never affects training data, analysis, optimization
  or approval. It stores aggregate counts and calibration templates only, no
  raw audio, clips, coordinates, titles, keystrokes or outcomes. The
  system-wide fallback includes other playback and needs an explicit warning.
- Experimental Mode keeps Aimlabs at `Research` / `PermissionRequested`. No
  Aimlabs service integration exists, and the provider's terms still apply to
  any replay you import.
- The v0.4 protocol is registered at revision 4, but no study data has been
  collected and no completed controlled experiment shows that the proposed
  gains improve aim.
- During a Lab block the cursor is hidden and X11 recentres the hidden pointer
  at the canvas edge; recentre echoes are dropped and counted. If confinement
  is unavailable (for example on Wayland), the session is tagged
  `pointer-confinement-unavailable` and every consumer applies that tag. Set
  `UAM_TRACE=1` to log capture events to `~/uam-trace.log` (override with
  `UAM_TRACE_FILE`). An unhandled error writes a small crash report to
  `UAM/crash`; the next launch shows its path.
- Evaluation is offline. No completed controlled study shows that the
  suggested gains improve aim.

</details>

---

## Licence

UAM is released under the MIT Licence; see [`LICENSE`](LICENSE). The binaries
come as they are, with no warranty. The experimental Aimlabs replay path uses
the same licence, but the provider's own terms still apply to any replay you
import. Third-party assets and packages are listed in
[`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).
