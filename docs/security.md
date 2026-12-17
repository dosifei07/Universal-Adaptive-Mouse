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
`uam.boundaries.json`, `uam-experimental.json`, `uam.tray.json` and `imports/`.

## Backup, restore and upgrades

- Before a build with a different version opens an existing database,
  `DatabaseMaintenanceService.EnsureUpgradeBackup` writes a copy beside it
  named `uam-backup-before-<version>-<UTC>.db`. A failed copy is reported to
  the trace log and never blocks startup.
- **Settings → Local database** can export a consistent copy (`VACUUM INTO`)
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
software, and UAM says so in Settings before a run starts. A study session and
a transformation cannot run at the same time, enforced by a local lease file.

## Transformation run summaries

Opt-in run summaries are off by default and are stored in the local database
in a dedicated `TransformationRuns` table, separate from training sessions,
training observations, recommendations and approved profiles. Capture is a
separate tick box in Settings (`Save a private summary of this run`), unchecked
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
capture or write failure is reported in the Settings card without stopping the
transformation. A small marker file (`uam.transformation-run.json` beside the
database) holds only the run metadata while capture is active; it is removed
when the run is finalized, and a leftover marker from an unfinished run becomes
an `Interrupted` partial summary with zero counts at the next start. Summaries
are excluded from diagnostic bundles and crash reports. Stored summaries remain
until the user deletes one on the **Transformation runs** page or confirms
**Delete all summaries**; nothing rotates or expires them silently. They are
descriptive only and are never read by analysis, optimization or profile
approval code.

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
