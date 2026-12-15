# What the next release needs

This page lists the work that v1.2.4 leaves open and the reason it matters. It is
a plan, not a record of done work: nothing here is implemented unless the item
says so. Read [`release-readiness.md`](release-readiness.md) for the state of the
published build and [`architecture.md`](architecture.md) for how the current code
works.

| Item | Why it matters | Size | Blocked by |
| --- | --- | --- | --- |
| [1. Formal database migrations](#1-formal-database-migrations) | **Baseline done.** A later schema change must be a migration, not hand-written SQL | medium | nothing for the baseline; a destructive change still needs its own migration |
| [2. Code signing and update story](#2-code-signing-and-update-story) | An unsigned Windows `.exe` warns SmartScreen, so many users stop | large | a signing certificate, and a network design decision |
| [3. CI and tooling hygiene](#3-ci-and-tooling-hygiene) | Deprecated action runtimes; the README checksums come from a local build | small | nothing but a dispatch |
| [4. Headless UI tests](#4-headless-ui-tests) | **Done.** Six headless tests cover the picker, theme editor and profile mixing | medium | nothing |
| [5. Model correctness](#5-model-correctness) | **First half done** (leave-one-game prior). Speed bands are still global defaults | medium | study data for speed bands |
| [6. Game detection and aim claims](#6-game-detection-and-validated-aim-claims) | Users guess the game id; the aim claim is untested | large | the v0.4 protocol must be registered and run |

## Done in v1.2.5

These two items of the prioritized backlog are complete. The rest of the list
follows in order; nothing below them was started.

1. **Packaged-app smoke test — done.** The desktop app has a `--self-test`
   switch. It boots the real Avalonia shell against a temporary data folder,
   opens and migrates the database, imports an embedded sample, checks the
   duplicate-import path, and opens every page. It exits non-zero on any
   failure. The release workflow runs it against the extracted `.deb` on Linux
   and the packaged single-file `.exe` on a Windows runner before it publishes.
2. **Concurrency and cache-correctness hardening — done.** Every write runs in
   one transaction that bumps an explicit write revision (`PRAGMA
   user_version`), and the cache fingerprint includes that revision, so a write
   from another store or the CLI is seen on the next read. Busy or locked files
   are retried with a short backoff, and a lock that stays held gives a clear
   message that says no data was lost. Multi-process tests run real `UAM.Cli`
   child processes against one database.

## 1. Formal database migrations

**Done:** `src/UAM.Data/Migrations/InitialCreate` is the baseline, and
`TrainingStore.InitializeAsync` creates a new file with `Database.MigrateAsync`.
An existing file without `__EFMigrationsHistory` is repaired with the additive
statements, then stamped as already at the baseline, so no table is created
twice and no row is rewritten. Before the stamp, every table and column the model
needs is checked against the file: a half-repaired file throws an
`InvalidOperationException` that names the missing items and records nothing.
`DatabaseMigrationTests` covers a new file, an adopted pre-migration file, the
old duplicate-import repair and that refusal. A real v1.2.3
`uam.db` (written by the published binary) opened with 2 observations kept and
one history row. The `uam.db.version` marker and the before-upgrade copy are
unchanged, because a migration is not a substitute for the copy.

A database **newer** than the build is now refused, not read: an applied
migration id this build does not know throws `DatabaseNewerThanBuildException`
with the id in the message, before any read, write or migration. A test adds a
future id to a migrated file and checks the refusal.

**Still open:**

1. Retire the hand-written repair statements and the unique-index cleanup when
   support for pre-migration files ends. Until then they run only on the
   adoption path.
2. Keep `scripts/package.sh` and the release workflow honest: a schema change
   must bump the version, because the before-upgrade copy is keyed by it.

**Verify for a new migration:** the whole suite passes, and both a fresh file and
a copy of the previous release's `uam.db` open with no lost rows.

## 2. Code signing and update story

**Today:** both artifacts are unsigned. Windows shows a SmartScreen warning for
`UAM-1.2.4-win-x64.exe`, and there is no update check and no auto-update. The
`.deb` is also unsigned; it installs because `dpkg` does not require a signature
for a local file.

**What to do:**

1. **Windows signing.** Choose a certificate source (an OV/EV certificate, or
   Azure Trusted Signing, which needs no hardware token). Sign
   `UAM-<version>-win-x64.exe` in the release workflow after packaging, and
   timestamp the signature. A signed binary also allows a stable publisher name
   in the SmartScreen reputation path. Re-check `SHA256SUMS.txt` after signing,
   because signing changes the file.
2. **Linux signing.** Publish a detached signature for the `.deb` and
   `SHA256SUMS.txt` with a project GPG key, and document the key fingerprint in
   the README. A future apt repository needs this anyway.
3. **Update check.** The cheapest honest option is a small manifest
   (`version`, download URL, SHA-256) on GitHub Releases. A check must be
   opt-out-able and must send no identifier.
   **Important:** `tests/UAM.Desktop.Tests/ArchitectureTests.cs`
   (`ApplicationAssemblies_DoNotReferenceANetworkClient`) forbids
   `System.Net.Http` and the socket assemblies in application code. Any update
   check must therefore be a deliberate, documented exception with its own
   test, not a quiet dependency. Decide this before writing code.
4. **Auto-update** is a separate step. Prefer a design that keeps the local
   database and the per-user data folder untouched, and that a user can decline.

**Blocked by:** a certificate, which is a purchase decision, not a code change.

## 3. CI and tooling hygiene

**Done in v1.2.4:** `build.yml` ran on `main` with the new action majors, and
`release.yml` ran end to end on the `v1.2.4` tag. It failed first with exit 126
because `scripts/package.sh` was committed without the executable bit; the mode
is fixed and the tag was re-pushed. The run then built the two files and
published them. Its artifacts differ in bytes from the local package run, so the
README block and the readiness tables were regenerated from the downloaded CI
files, and `sha256sum -c` passes on both.

**Still to do:**

1. Move `softprops/action-gh-release@v2` off its Node 20 runtime when the action
   publishes a release that targets Node 24.
2. Keep the checksum block in the README generated by the script. Do not edit it
   by hand.

## 4. Headless UI tests

**Done.** `tests/UAM.Desktop.Tests` now runs on xunit v3 (3.2.2) with
`Avalonia.Headless` and `Avalonia.Headless.XUnit` 12.2.0. The earlier flake had
two causes, not one:

1. Any `AvaloniaObject` captures `Dispatcher.CurrentDispatcher` when it is
   constructed. Two ordinary test classes (`V04LabCanvasLifetimeTests` and
   `V04LabConfinementTagTests`) built `LabCanvasControl` on xunit worker threads,
   which could bind `Dispatcher.UIThread` to that thread before the headless
   platform started; `DefaultRenderLoop.Add` then failed `VerifyAccess`. Both
   classes now use `[AvaloniaFact]`, so every Avalonia control is created on the
   dispatch thread.
2. The headless XUnit integration defaults to a per-test Application. The
   headless tests share one Application per assembly
   (`[AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]`), and the
   test app boots the real `App` resources. The profile-mixing test waits for
   real SQLite work by pumping a `DispatcherFrame` instead of being an `async`
   xunit test, so its continuations cannot resume on a pool thread.

`Support/HeadlessTestApp.cs` holds the builder and wait helper; `xUnit1051` is
suppressed in the test project because existing tests do not pass `TestContext`
tokens. The tests cover:

- `ColorPickerHeadlessTests`: dragging the saturation/value square and the hue
  strip changes the hex and fires `ColorChanged`.
- `ThemeEditorHeadlessTests`: an edit updates the live preview, a low-contrast
  input-label colour shows the advisory warning with the measured ratio, and
  Save writes `uam.themes.json` and a new editor reloads the palette.
- `ProfilesHeadlessTests`: the real Profiles page against SQLite mixes two
  profiles and stores the result with `IsManuallyEdited = true`.

The suite was run 30 times standalone under load and 4 times as the whole
solution with no failures. Xvfb remains the check for full-window layout, file
dialogs and the packaged launch; a headless test cannot replace those.

## 5. Model correctness

**a. Leave-one-game prior — done.** `AnalysisResult.PriorModel` holds the model
built from every game except the selected one, and `OptimizationService` passes
it to the engine. The all-games model stays as `GlobalModel` for the analysis
page and the CLI table. With a single game the prior is empty, so the blend takes
the game's estimate alone instead of averaging it with itself.
`LeaveOneGamePriorTests` pins both cases.

**b. Per-player speed-band calibration.** Speed bands are global defaults.
Calibrate them from the player's own sessions once there are enough of them, and
fall back to the defaults with a visible note when there are not. This changes
confidence output, so it needs its own tests and a line in the release notes.

**Also open:** confidence still uses sample count only, not dispersion or
tracking quality. The README lists this under known limitations.

## 6. Game detection and validated aim claims

**a. Automatic game detection.** The user types or picks a game id today. The
Windows hook already resolves a foreground process name, and the Linux adapter
has a foreground query where the compositor provides one. Map a process name
(for example `VALORANT-Win64-Shipping.exe`) to a game id through the provider
registry, show the guess in the UI, and let the user correct it. A wrong guess
must never silently write rows under another game: require confirmation for the
first session, and record what was detected. There is no compositor-agnostic
Linux path; on a compositor without a foreground query the boundary applies to
all applications, so detection must stay explicit there.

**b. Validated aim improvement.** The README says the math is a prototype and
that no controlled experiment shows the proposed gains improve aim. The v0.4
protocol exists as revision 3 and is not registered. Nothing here can be claimed
until that study is registered, run and analysed. Until then the UI text and the
README must keep saying "prototype" and must not show a percentage improvement.
