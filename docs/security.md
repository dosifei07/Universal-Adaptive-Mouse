# Security and local data

UAM is a local, single-user desktop tool. It has no account system, no
telemetry endpoint and no network client; the application and CLI assemblies
do not reference `System.Net.Http` or `System.Net.Sockets` (enforced by
`ArchitectureTests`).

## Where state lives

Fresh installs keep all state together in a per-user folder:

- Windows: `%LOCALAPPDATA%\UAM`
- Linux: `~/.local/share/UAM`
- Override: `UAM_DATA_DIR`
- Legacy fallback: if the working directory already contains `uam.db`,
  `imports/` or another local state marker, that folder is used as before so
  an upgrade never splits or silently moves existing data.

The folder holds the SQLite database (`uam.db` and its SQLite sidecars), the
version marker (`uam.db.version`), `uam.themes.json`, `uam.tutorial.json`,
`uam.boundaries.json`, `uam-experimental.json`, `uam.tray.json`,
`uam.assistant.json`, `uam.crosshair.json` and `imports/`.

## Backup, restore and upgrades

- Before a build with a different version opens an existing database,
  `DatabaseMaintenanceService.EnsureUpgradeBackup` writes a copy beside it
  named `uam-backup-before-<version>-<UTC>.db`. A failed copy is reported to
  the trace log and never blocks startup.
- **Data & Backup** can export a consistent copy (`VACUUM INTO`)
  to a path the user chooses and restore a chosen file. Restore validates that
  the candidate is a readable SQLite database with the expected tables, keeps
  the file it replaces as `uam-backup-replaced-<UTC>.db`, drops the version
  marker and asks for a restart. Restoring the kept file undoes a wrong choice.
- No service deletes a user's database, backup, export, theme file or source
  import. Cleanup is limited to files UAM itself creates transiently (temporary
  theme files, SQLite sidecars of a file being replaced, and its own package
  staging folders).

## Imports

`ImportService` fails closed on provider policy and authorization before
creating a store. It also refuses runaway inputs: files or content over
`50 MiB` (`MaxFileBytes`) and documents over `1,000,000` observations
(`MaxObservations`) raise `ImportLimitExceededException` before parsing or
storing anything. Imports are idempotent by provider, source session and
content hash.

## Input transformation boundary

Transformation is off by default and needs explicit opt-in, a named
application boundary and an approved profile. On Windows only cursor-based
input is affected; on Linux UAM reads evdev mice and creates a uinput virtual
mouse. Linux requires write access to `/dev/uinput` (the packaged udev rule
grants the `input` group). Injected movement is visible to anti-cheat
software, and UAM says so on the Input page before a run starts. A study session and
a transformation cannot run at the same time, enforced by a local lease file.

## Transformation run summaries

Opt-in run summaries are off by default and are stored in the local database
in a dedicated `TransformationRuns` table, separate from training sessions,
training observations, recommendations and approved profiles. Capture is a
separate tick box on the Input page (`Save a private summary of this run`), unchecked
at every launch and not remembered across runs; it is not implied by
Experimental Mode or by starting a transformation. While capture is active the
transformation card shows `Summary capture is on for this run`. With the box
unticked the session receives no observer and the hook path stores nothing. A
summary keeps only aggregate descriptors: run identity and timestamps,
version/platform, application boundary, gain configuration, lifecycle status,
matched and waiting time, transformed/passed-through counts, panic and resume
events, bypass time, quality flags, and coarse direction-sector and
movement-magnitude counters for movement that was actually transformed. It
never stores raw deltas, cursor coordinates, per-event timestamps, replayable
traces, keystrokes, window titles, screenshots, clipboard data, process lists,
game state, network data or hit/miss outcomes, and no movement detail is
collected outside the matched boundary or during bypass. Collection uses fixed
counters and arrays with no I/O or allocation on the hook/evdev path, and a
capture or write failure is reported in the Input transformation card without stopping the
transformation. A small marker file (`uam.transformation-run.json` beside the
database) holds only the run metadata while capture is active; it is removed
when the run is finalized, and a leftover marker from an unfinished run becomes
an `Interrupted` partial summary with zero counts at the next start. Summaries
are excluded from diagnostic bundles and crash reports. Stored summaries remain
until the user deletes one on the **Transformation runs** page or confirms
**Delete all summaries**; nothing rotates or expires them silently. They are
descriptive only and are never read by analysis, optimization or profile
approval code.

## Experimental game feedback capture

Game feedback capture is a separate experimental opt-in and is off at every
launch. The **Game Feedback** page is its own switch:
it is not implied by Experimental Mode, by a transformation run or by the
private summary checkbox, and the per-run checkbox **Capture inferred feedback
for this run** is unchecked at every launch, disabled while a run is active and
reset when the run ends. With the feature off, no audio source is opened and no
observer is created; with no validated calibration profile the per-run
checkbox is unavailable. The feature is removable: a host without audio
capture gets the disabled module.

Calibration is a deliberate, separate action. Audio is read in 48 kHz mono
frames, converted to short-lived in-memory spectral feature vectors and never
written to disk, logs, crash reports or diagnostic bundles. Calibration pairs
physical trigger pulls with those derived frames inside the click window; the
user labels finished pulls as hitmarker or non-hitmarker pulls. It stores only
a compact derived feature template, a click-to-hit window, a detector
threshold, validation counts and the audio source kind in
`GameFeedbackProfiles`. Capture prefers per-process audio: Windows process-tree
loopback (Windows 10 build 20348 or later) or Linux per-application PipeWire
streams matched to the target process tree. A profile is `Validated` only when
the validation pass had at least 50 labelled trigger pulls with at least 95%
precision and 80% recall and the source mode is allowed. System-wide monitor or
loopback capture includes other audio such as voice chat or music and always
needs the explicit system-audio warning accepted; per-process capture does not
need that warning.

Run capture pairs physical left-button pulls from the active input session with
hitmarker candidates from the in-memory detector. Injected or synthetic button
events are ignored. Runs are stored in the dedicated `GameFeedbackRuns` table,
separate from `TransformationRuns`, training sessions and observations, and
contain only aggregate counts, quality flags, profile/validation snapshots and
audio source provenance. They store no raw audio, clips, spectrograms, cursor
coordinates, per-event timestamps, window titles, keystrokes, process lists,
screenshots, game state, network data or game outcomes. The software does not
read game memory, inject into a game, capture the screen, use the network or
ship game audio assets. The inferred rate is hidden until the validation gate
passed, the run completed and the audio source stayed stable; automatic or
held fire is flagged and never gets an inferred rate. Any capture, profile or
store failure is reported on the Game Feedback page or on the run record as a quality state
and never stops, delays or fails the transformation.

Deleting a transformation summary deletes its linked feedback row in the same
transaction, and **Delete all summaries** deletes linked feedback rows too.
Profile deletion is a separate explicit action and does not delete historical
runs, which keep their own snapshots. Feedback records are descriptive only:
`ArchitectureTests` fail the build if analytics, optimization, profile or
history application code references game feedback, if the service exposes an
analysis, recommendation, approval or apply operation, or if a model contains
raw-audio fields. The **Transformation runs** detail section labels the values
as inferred and states that they are not game telemetry and not evidence that
the gains helped.

## Crosshair overlay and PNG export

The Crosshair page can show the previewed crosshair on a transparent,
always-on-top overlay window that covers one monitor the user chooses. The
overlay is off at every launch, starts only when the user clicks **Show
overlay**, stops with **Stop overlay**, and closes when UAM quits. It draws only
the crosshair from the normalized settings, either centred on that monitor or
following the pointer while the pointer is on it; it never captures the screen,
moves the pointer or changes input settings. Before it is kept open, the platform helper must make
the window click-through (Windows `WS_EX_TRANSPARENT` and `WS_EX_NOACTIVATE`, or
an empty X11 input shape); if that fails, the window closes at once and the
Crosshair page shows the reason. A native Wayland window is refused. On X11,
following the pointer also needs an X11 display. The overlay covers one chosen
monitor, may be covered by exclusive full-screen games, and anti-cheat software
may detect overlays.

The Crosshair page can also export the previewed crosshair as a transparent
PNG for use with an external overlay or crosshair tool. The bitmap is rendered
locally from the same normalized settings as the preview; the exported file is
only written where the user chooses.

## Optional voice assistant

The **Assistant** page is an optional, local voice assistant. It is off by
default and stored in `uam.assistant.json` beside the database. When enabled, it
reads one of 43 fixed practice tips, compliments and supportive game comments
aloud. The selector checks stored UAM data (session counts, the latest feedback
capture or transformation run, and earlier comparable captures) to choose an
applicable line; it never feeds analysis, optimization, profile approval or
input. A comparison comment is produced only for like-for-like validated
captures of the same game, profile version and audio source, each with at
least 50 trigger pulls, and is always spoken as descriptive only, not proof
that a setting helped.

Speech stays local and playback-only. The heavy Piper and RVC voice model is
never loaded by the desktop app at runtime. The user records the bank once,
offline, on their own machine with `scripts/generate-assistant-voice-bank.py`
and their own voice model (Piper base voice plus `.pth` and optional `.index`,
CPU only, `HF_HUB_OFFLINE=1`, `TRANSFORMERS_OFFLINE=1`, pitch -4). The generator
writes 48 kHz mono PCM16 WAV files and `bank.json` under
`<voiceFolder>/lines/`; the bank is not shipped in the installer. At runtime
the app validates `bank.json` (version 1, pitch -4, matching IDs and readable
WAV headers) and plays the matching WAV with a local audio player. It starts no
Python process, loads no model, synthesizes nothing and creates no temporary
audio file. No audio is recorded, stored or sent anywhere. A missing or
outdated bank shows the line text with a "Voice bank incomplete" notice and
lists the missing IDs instead of synthesizing anything.
Game comments are supportive only. They label detected hitmarker figures as
inferred from audio, never claim an enemy was hit, that aim improved or that a
profile helped, and stay separate from the descriptive game feedback record.

## Experimental Aimlabs mode

Experimental Mode is a local opt-in with a recorded acknowledgement. It never
contacts Aimlabs, scrapes its service, changes provider terms or permits
redistribution. A corrupt or crafted settings file cannot grant access: schema
version, timestamp and acknowledgement text are validated and a failed load
leaves the mode off.

## Diagnostics and crash reports

The CLI `diagnostics` command writes a local text bundle (version, OS,
settings state, trace tail, crash report names). `--redact` removes paths. The
desktop crash reporter writes reports under local application data and shows
the path on the next launch. Nothing is uploaded.

## Supply chain and binaries

- Package versions are pinned by the per-project `packages.lock.json` files;
  CI restores and builds from the checked-in lock files.
- The release workflow packages on a tagged commit and attaches the Windows
  `.exe`, Linux `.deb` and `SHA256SUMS.txt` to the GitHub release.
- Binaries are not code signed; Windows SmartScreen warns. Verify downloads
  with `sha256sum -c SHA256SUMS.txt`.
- The test suite includes architecture checks for the no-network rule and
  library references that keep view models away from the data layer, SQLite and
  the approval engine.
