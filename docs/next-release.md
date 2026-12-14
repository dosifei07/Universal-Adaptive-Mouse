# What the next release needs

This page lists the work that v1.2.3 leaves open and the reason it matters. It is
a plan, not a record of done work: nothing here is implemented unless the item
says so. Read [`release-readiness.md`](release-readiness.md) for the state of the
published build and [`architecture.md`](architecture.md) for how the current code
works.

| Item | Why it matters | Size | Blocked by |
| --- | --- | --- | --- |
| [1. Formal database migrations](#1-formal-database-migrations) | Public distribution needs a schema path that is not hand-written SQL | large | `Microsoft.EntityFrameworkCore.Design` must be restorable |
| [2. Code signing and update story](#2-code-signing-and-update-story) | An unsigned Windows `.exe` warns SmartScreen, so many users stop | large | a signing certificate, and a network design decision |
| [3. CI and tooling hygiene](#3-ci-and-tooling-hygiene) | Deprecated action runtimes; the README checksums come from a local build | small | nothing but a dispatch |
| [4. Headless UI tests](#4-headless-ui-tests) | The Xvfb checks ran by hand and are not in CI | medium | `Avalonia.Headless` must be restorable |
| [5. Model correctness](#5-model-correctness) | Two known biases in the optimizer | medium | study data for the second one |
| [6. Game detection and aim claims](#6-game-detection-and-validated-aim-claims) | Users guess the game id; the aim claim is untested | large | the v0.4 protocol must be registered and run |

## 1. Formal database migrations

**Today:** `TrainingStore.InitializeAsync` calls `EnsureCreatedAsync`, then runs
additive `CREATE TABLE IF NOT EXISTS` and `ALTER TABLE ... ADD COLUMN`
statements. [`architecture.md`](architecture.md) writes this down as the data
compatibility contract, and the README names formal migrations as a requirement
before public distribution. This works for additive changes only. A rename, a
type change or a dropped column has no path at all today.

**What to do:**

1. Add `Microsoft.EntityFrameworkCore.Design` as a build-time package to
   `UAM.Data`, and enable `dotnet ef migrations`.
2. Add a baseline migration that matches the current schema exactly, so an
   existing `uam.db` is adopted without a rewrite. The four existing upgrade
   tests (`VersionThreeDatabase_OpensAndReceivesAdditiveColumns`,
   `LegacyObservationsWithoutExclusionColumn_KeepOldRowsAndAdmitATag` and the
   `DatabaseBackupTests` cases) must keep passing against the same fixtures.
3. Replace `EnsureCreated` plus the hand-written statements with
   `Database.MigrateAsync`, and keep the `uam.db.version` marker and the
   before-upgrade copy in `DatabaseMaintenanceService` as they are. A migration
   is not a substitute for the copy.
4. Add a test that opens each released fixture database (v0.2, v0.3, current) and
   shows `MigrateAsync` reaching the same schema version.
5. Decide the failure path for a database that is newer than the build. Today an
   older build reads only the columns it knows; with migrations it must refuse
   loudly instead of migrating down. There is no down-migration.

**Verify:** the whole suite passes, and a copy of a real v1.2.3 `uam.db` opens
with no lost rows after a manual launch.

## 2. Code signing and update story

**Today:** both artifacts are unsigned. Windows shows a SmartScreen warning for
`UAM-1.2.3-win-x64.exe`, and there is no update check and no auto-update. The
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

**Part done in the tree (not yet committed):** `actions/checkout@v4` →
`@v7`, `actions/setup-dotnet@v4` → `@v6`, `actions/upload-artifact@v4` → `@v7`
in both workflows. These are the current majors; the inputs used
(`dotnet-version`, `path`, `name`, `if-no-files-found`, `ref`) did not change.
`softprops/action-gh-release@v2` is unchanged.

**Still to do:**

1. Commit the bump and let `build.yml` run on `main` to prove both jobs on the
   new runtimes.
2. Run `release.yml` end-to-end with `workflow_dispatch` on tag `v1.2.3`, and
   compare its artifacts with the published ones. If the CI build differs from
   the local build, publish the CI artifacts and regenerate the README block with
   `scripts/update-readme-artifacts.sh` from those files. The point is that the
   pipeline is proven, not that the numbers change.
3. Keep the checksum block in the README generated by the script. Do not edit it
   by hand.

## 4. Headless UI tests

**Today:** the picker, theme save, contrast warning, mixing, backup and the
packaged launch were checked by hand under Xvfb. No test covers them, so a later
change can break them silently.

**What to do:**

1. Add `Avalonia.Headless.XUnit` (or `.NUnit`) to `tests/UAM.Desktop.Tests`
   together with the matching `Avalonia.Headless` package. This needs a package
   restore; it was deferred only because the local NuGet cache lacks them.
2. Port the manual checks as tests: colour picker drag changes the hex field and
   the live preview; a custom theme saves and reloads; the contrast warning
   appears at low contrast; mixing two profiles writes one profile with
   `IsManuallyEdited`; backup writes a file.
3. Give `build.yml` a Linux job that runs these tests, so the Xvfb step becomes
   CI work. Keep the Windows job as it is.
4. Keep at most one screenshot check per view. A headless render test proves the
   layout loads, not that it looks right.

## 5. Model correctness

**a. Leave-one-game prior.** The global model that informs a game's
recommendation today includes that same game's observations. That double-counts
the game. Compute the prior from the other games only, and state the fallback
when there is no other game with data (a flat prior, or the global mean with a
note in the UI). `src/UAM.Analytics/LeaveOneSessionOut.cs` is the nearest
existing idea and is the pattern to follow.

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
