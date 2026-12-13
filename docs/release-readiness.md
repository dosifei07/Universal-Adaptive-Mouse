# Release readiness review

Date: 2026-12-13 (refreshed after the v1.2.2 release was published)
Reviewer: v1.2.2 licence and theme-editor fix packaging pass
Scope: tag `v1.2.2` (commit `211aa00`, branch `release/v1.2.1`, merged to
`main`) and its published Windows and Debian artifacts, on top of the `v1.0.0`
review below.

This document evaluates UAM for a **stable release**. It records only what was
actually executed or read; nothing here is a claim of experimentally validated
quality. The v0.4 study is still a draft and no study data exists, so no
release claim about aim improvement is possible or intended.

## Verdict

**v1.2.2 is tagged and both desktop binaries are published; one
release-engineering gate remains open.** A self-contained Windows x64 `.exe` and
a Debian `amd64` `.deb` are attached to the
[v1.2.2 release](https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.2.2),
built from the tag and checksum-matched after download. v1.2.2 is a small
follow-up to v1.2.1: it ships the MIT licence and the theme-editor save fix, and
no engine, data or profile behaviour changed. The full UI pass for this line of
work was done for v1.2.1 under Xvfb; for v1.2.2 the binary from the published
`.deb` was started and the theme save was driven again, so the packaged build is
the one that was seen working.

One gate remains open and cannot be fixed by feature code:

- the database still has no migration contract beyond "additive, best effort"
  (G3).

The licence gate (G4) closed on 2026-12-13 with a `LICENSE` file (MIT).
v1.2.2 ships it: the source tree carries the file, the README names it, and the
`.deb` installs the text as `/usr/share/doc/uam/copyright`. The Windows
single-file `.exe` carries the licence in its own file only through that
repository file, not inside the executable.

The CI gate (G5) closed at v1.2.0 and `.github/workflows/build.yml` is
unchanged, but **this tree's CI run was not watched**. The recorded check for
v1.2.2 is the local `Release` build and test run below.

Both shipped binaries are **unsigned**, there is no auto-update, and no macOS
artifact exists. The app remains a local, single-machine tool with no game
integration and no validated aim claim, which matches what the README says the
project is.

## Published v1.2.2 artifacts

Release: <https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.2.2>
(tag `v1.2.2`, draft `false`, prerelease `false`, published
2026-12-13T02:01:24Z).

| Asset | Bytes | SHA-256 | What it is |
| --- | --- | --- | --- |
| `UAM-1.2.2-win-x64.exe` | 53,742,840 | `893eabe0d6c1881918aba26e6cfeb6f54dec7bf56f4c09d06dc7299e13fa7750` | Windows 10/11 x64 single-file, self-contained PE32+ GUI executable (.NET 10 bundled, no `.pdb` files in the release); resource version `1.2.2.0`, informational version `1.2.2+211aa00` |
| `uam_1.2.2_amd64.deb` | 35,839,564 | `c86557946bf2cbd1b8a42d05b372ede44e25618edf54d98234c98bd5027ae538` | Debian `amd64` package `uam` 1.2.2: `/opt/uam`, `/usr/bin/uam` launcher, desktop entry, 256×256 hicolor icon, `99-uam-input.rules` under `/usr/lib/udev/rules.d`, and the MIT licence as `/usr/share/doc/uam/copyright` |
| `SHA256SUMS.txt` | 174 | see the release | Checksums for the two files above |

The `.deb` declares the same `Depends: libc6 (>= 2.34), libfontconfig1,
libfreetype6, libx11-6, libice6, libsm6, libxrandr2, libxi6, libgl1,
libglib2.0-0` list as earlier releases and an `Installed-Size` of 115572 KB. Its
launcher does `cd "$HOME"` before exec, so `uam.db`, `uam-experimental.json`,
`uam.tray.json`, `uam.themes.json`, `uam.tutorial.json` and `imports/` land in
the user's home directory. The Windows build uses the same relative paths, so
local state is created in the process working directory (the executable's folder
when launched from Explorer, or a shortcut's *Start in* folder) — this is
documented in the README and is a deliberate consequence of
`UamApplicationOptions` defaults, not an installer.

The Linux app uses evdev/uinput for Experimental Mode transformation, so the
package installs the udev rule and the user must be in the `input` group for the
`/dev/input/event*` and `/dev/uinput` nodes to be readable. The adapter refuses
to start when those permissions are absent; the package does not add the user to
the group itself.

### What was verified for these artifacts

| Check | Result |
| --- | --- |
| Build | `dotnet build UAM.slnx -c Release` at `211aa00`: **0 warnings, 0 errors** |
| Tests | `dotnet test UAM.slnx -c Release --no-build`: **925 passed, 0 failed, 0 skipped** (89 engine, 24 CLI, 607 desktop, 135 research, 70 input) |
| Windows publish | `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none` — exit 0; the native `.pdb` files it also emits are not shipped |
| Linux publish | `dotnet publish -c Release -r linux-x64 --self-contained true -p:DebugType=none` — exit 0; `.pdb` files deleted, then staged into a `dpkg-deb --root-owner-group` tree |
| Package metadata | `dpkg-deb -I` / `-c`: `Package: uam`, `Version: 1.2.2`, `Architecture: amd64`, `Installed-Size: 115572`, root-owned paths, all installed files present including `99-uam-input.rules` and `usr/share/doc/uam/copyright` (1066 bytes, starts `MIT License`) |
| Published bytes | Both assets downloaded again from the release: byte sizes identical to the local build, `sha256sum -c SHA256SUMS.txt` → both `OK` |
| Desktop UI | The published-command build was driven under Xvfb (`:99`) from a clean directory with `xdotool` and screenshotted with ImageMagick `import`; 26 numbered screenshots plus one from the packaged Linux binary. Details below |
| Packaged app launches | The extracted `.deb` `opt/uam/UAM.Desktop` started under Xvfb from an empty directory and showed the first-run tour |
| Packaged app, theme save | In the same packaged build: the tour was skipped, Settings → Appearance was opened, “Custom theme colours” was expanded, and **Save and apply** on the default `Graphite copy` name left the expander open with its fields, the message `Saved "Graphite copy" and applied it.` further down the editor, and the new name in both theme pickers. The theme was written to `uam.themes.json` in the working directory |
| Version in the package | `strings` on the packaged `UAM.Core.dll` and the `.exe` show `1.2.2.0` and `1.2.2+211aa00`, so the artifacts come from the release commit |

### What the Xvfb run covered

The full run below was made for v1.2.1, on sample training documents and a
clean working directory, so local state started from nothing. Screenshots were
captured of each step. For v1.2.2 only the packaged binary was driven, on the
theme save (see the row above); the rest of this table was not repeated, because
no engine, data or view code changed between the two tags apart from the theme
editor guard.

| Area | What was done and seen |
| --- | --- |
| First-run tour | The seven-step window opened on the first launch, stepped forward, and its *Open this page* action switched the app to Aim Analysis. After a restart the tour did not open again, so the `uam.tutorial.json` seen flag persisted |
| Theme editor | Settings → Appearance showed the custom colour editor. A palette was typed as hex values with a live preview, saved under a name, and applied to the whole app in the same action |
| Theme pickers | The saved palette appeared in both the sidebar compact picker and the full picker; a restart restored it and still showed it as selected |
| Theme deletion | A saved palette was deleted; the list and the applied theme updated, and the stale compact-picker text bug (the compact template copied the name instead of binding it) was found and fixed during this pass |
| Import | The Integrations import card showed the watched folder's **absolute** path, and the watcher imported three sample sessions, which appeared in the history list |
| Empty states | Analysis with no data showed only its notice — no metric cards, tables or per-game sections. Profiles with no selection hid its split view and showed the selection hint |
| Data states | With imported data, Analysis drew the dashboard bias map, Optimization generated a recommendation, and *Begin approval* enabled *Confirm approval*, which created the profile; Game Profiles then listed it |
| Chrome | The Optimization page showed "No recommendations yet" instead of two empty panels, disabled primary buttons looked disabled, the compact sidebar fitted the 640 px minimum height with Settings reachable, and a running UAM Lab session had a usable Abort button above the canvas |
| Packaged binary | The `linux-x64` binary from the `.deb` tree started and showed the tour, so the packaged entry point is not broken |

### What was not verified for these artifacts

- The Windows `.exe` was **cross-published on Linux and never run on Windows**;
  no Windows machine, VM or Wine run was performed. The tutorial window and the
  theme persistence path are therefore unverified on Windows.
- Neither binary is code signed; SmartScreen will warn on Windows.
- The Xvfb run drives the app but does not replace a real desktop session: no
  window manager, no tray, no real pointer, and no input transformation. The
  tray menu, Wayland behaviour and the evdev/uinput path were not exercised.
- Linux transformation itself was not exercised: no evdev device was read and no
  uinput device was created, and the `input`-group prerequisite was not tested.
- No install/upgrade path across versions was exercised, so installing 1.2.2
  over an installed earlier package was not tried. The `.deb` was not installed
  with `dpkg` in this pass; its tree was extracted and run directly.
- The CLI and research tools are not packaged at all.

## How this review was verified

All commands used the repository-selected SDK, `global.json` pinning
`10.0.100` with `rollForward: latestFeature`; the machine resolves it to
**10.0.404**.

| Check | Command | Result |
| --- | --- | --- |
| Build | `dotnet build UAM.slnx -c Release` | passed, **0 warnings, 0 errors** at the v1.2.2 tree |
| Tests | `dotnet test UAM.slnx -c Release --no-build` | **925 passed, 0 failed, 0 skipped** (89 AdaptiveEngine, 24 Cli, 607 Desktop, 135 Research, 70 Input) |
| v1.0 baseline | tests on `0544752` | **644 passed** (77 / 2 / 436 / 113 / 16), carried over from the v1.0.0 pass and not re-run |
| Clean clone | `git clone` to `/tmp`, then build + test | last recorded for the pre-v1.0 tree (`619` at `94f4d05`). Not re-run for v1.2.2 |
| Version metadata | `Directory.Build.props`, CLI banners | `<Version>1.2.2</Version>`, `<AssemblyVersion>1.2.2.0</AssemblyVersion>`, `<FileVersion>1.2.2.0</FileVersion>`; both `UAM.Cli` and `UAM.Research` print the assembly version through `UAM.Core.AppVersion`, so no banner is hardcoded |
| Coverage | `dotnet test --collect:"XPlat Code Coverage"`, merged per file | last measured **76.0% line (11374/14975), 47.8% branch (3618/7565)** over 133 source files, before `UAM.Input` landed. **Not re-measured for v1.2.2** |
| Vulnerabilities | `dotnet list UAM.slnx package --vulnerable --include-transitive` | last run in the v1.0.0 pass: no vulnerable package. **Not re-run for v1.2.2** |
| Outdated packages | `dotnet list UAM.slnx package --outdated` | last run in the v1.0.0 pass: Avalonia 12.2.0 → 12.2.1 (patch); `Microsoft.Extensions.DependencyInjection` 10.0.15 → 11.0.0 (major, outside the .NET 10 band); test stack behind. **Not re-run for v1.2.2** |
| Determinism | rebuild and compare `UAM.Core.dll` | last recorded: identical SHA-256 on both builds. **Not re-run for v1.2.2** |
| Publish | `dotnet publish src/UAM.Desktop -c Release` for `win-x64` and `linux-x64` | both exit 0 and produce the files listed above |
| Desktop UI | Xvfb run with `xdotool` and `import` | tour, theme editor, theme pickers, restart persistence, deletion, import card, empty and loaded page states, approval flow, profiles, compact sidebar and Lab Abort all reached; see the table above |
| Analysis script | `analyze.py` on the three committed fixtures | last recorded: `known_effect` → `positive`, `zero_effect` → `negative`, `negative_control` → `harmful`. **Not re-run for v1.2.2** |
| Simulation | `simulate.py` with the example config | not run for v1.2.2; the documented full run is about 33 hours |
| CLI surface | `UAM.Cli --help`, `UAM.Research --help` | last recorded: match the README reference, except the `--save` wording noted below. **Not re-checked for v1.2.2** |

Coverage per assembly (merged, pre-v1.0): Core 87.2%, Analytics 99.1%,
AdaptiveEngine 94.4%, Data 94.2%, Application 87.9%, Research 88.8%,
Desktop.Shared 84.2%, Desktop.ViewModels 87.7%, **Cli 36.6%**, **Desktop 8.7%**.
`UAM.Input` is not in this merged figure; its 70 tests cover the normalizer,
telemetry, mode policy, session runner and both platform adapters, but its line
coverage was not measured.

The two low numbers are structural, not accidental: the CLI has few tests and the
Avalonia views are not unit-tested, so `UAM.Desktop` coverage is the view
locator and composition root only. Neither is a release blocker; both limit how
much a green test run proves about the user-facing surface. The Xvfb pass above
is the compensating check for this release.

## Software quality

| Area | Finding | Severity |
| --- | --- | --- |
| Architecture | Consistent. Dependencies match the documented graph, `UAM.Core` has no project references, the engine layers have no data/UI/OS dependency, and `ResearchArchitectureTests` plus `ArchitectureTests` enforce the boundaries at build time. `UAM.Input` references only `UAM.Core` and is forbidden in the research assembly; it cannot reach the engine or a profile. The theming and tutorial code sits in `UAM.Desktop`/`UAM.Desktop.ViewModels` and holds no engine or data reference. | pass |
| Code duplication | The one real duplication risk is governance: `ProviderAuthorization.cs` (1120 lines) and `ProviderAuthorizationDecision.cs` (1015 lines) implement two authorization models side by side. The ledger is documented as steps 1-3 and is not wired into import, so both must stay correct until persistence lands. Everything else checked (import gate, provider health, Lab engine, theme tokens, tour steps) has a single implementation. | should-fix |
| Error handling | 18 `catch (Exception)` sites reviewed; all narrow with a `when` filter or are deliberate fail-closed/UI-isolation boundaries. `WatchedFolderImportService.ScanQuietlyAsync` swallows watcher-triggered scan failures on purpose (retried on the next event, manual imports report their own errors). A malformed `uam.themes.json` or `uam.tutorial.json` falls back to the defaults instead of throwing, so a hand-edited file cannot stop the app from starting. | pass |
| Error handling (desktop) | `CrashReporter.Install()` attaches `AppDomain.UnhandledException` and `TaskScheduler.UnobservedTaskException` handlers before Avalonia starts. A crash writes a small report (`uam-crash-<utc>.txt` under `UAM/crash` in local application data) holding the exception, the app version and the OS/runtime, names it in a `last-crash.txt` marker, and announces the path on stderr and in the trace sink. The next launch reads the marker and opens a small window with the path in a selectable text box. There is still no restart prompt or report upload. | pass |
| Theme state | Custom palettes are validated token by token before they are applied (`UamTheme.IsValid`), saved under a name in `uam.themes.json`, and applied before the first window is created, so a restart never flashes the default palette. Built-in palettes are read-only; editing one starts a copy. Deleting the applied palette falls back to a built-in one. | pass |
| Theming ergonomics | Fixed after v1.2.1 and shipped in v1.2.2. A theme change no longer rebuilds the Settings page, because that page paints only through `DynamicResource` brushes and hosts the editor. The expander, its fields, the scroll position and the "Saved …" status now stay in place after a save or a delete. A theme change made from any other page still rebuilds that page. | pass |
| Test coverage | 925 tests at v1.2.2 and v1.2.1 (917 at v1.2.0, 655 at `0544752`), 76.0% line / 47.8% branch pre-v1.0 and not re-measured; no coverage gate in the build, so the number can silently fall. The 8 new tests cover theme validation, palette persistence, the tutorial seen flag and tour coverage. | note |
| Performance | **Not measured.** No benchmark or load test exists in the repository, so this review makes no performance claim. The only bounded-cost facts that can be stated from the code are the fixed 640 × 640 Lab canvas and the 40 ms gain window. | note |
| Cross-platform | Build and unit tests verified on Linux only; the desktop UI was driven on Linux under Xvfb. The desktop pointer confinement path is X11-specific with a documented Wayland fallback that tags the session for exclusion; the Linux evdev/uinput transformation adapter is covered by unit tests but was not run against real devices; Windows and macOS were not exercised in this review. | note |

## Security

| Area | Finding | Severity |
| --- | --- | --- |
| Authorization enforcement | Solid and fail-closed. `ImportService` checks an injectable `IProviderImportPolicy` (default: exactly `ProviderDefinition.CanIntegrate`), then that the authorization record belongs to the exact provider id, then a live evidence-backed `CanonicalTrainingImport` grant, all **before** the store is created. A store read failure is treated as "no record", never as the baseline. Import, health and the Integrations page share one store seam. | pass |
| Experimental Mode | Off by default and local only. Enabling requires a non-empty acknowledgement with an explicit UTC timestamp; the settings file is schema-validated and a hand-edited file that enables Aimlabs without acknowledgement is rejected, leaving the mode off. `ExperimentalProviderImportPolicy` admits Aimlabs only while `Research` / `PermissionRequested` **and** acknowledged, and never admits `NotPermitted`. The authorization override is an audited `ProviderAuthorizationPolicy.Transition` with the stored acknowledgement as evidence, and falls back to the baseline record if the transition is invalid. The registry and terms records are never rewritten. | pass |
| Input layer boundary | `UAM.Input` turns samples into normalized observations and telemetry and hands them to an explicit sink. It has no reference to `UAM.AdaptiveEngine`, `UAM.Data`, `UAM.Application` or a UI, so it cannot change a player model or an approved profile. Passive and calibration modes always report `ModifiesInput = false`; transformation is refused unless Experimental Mode is on, the user explicitly activated it, a non-empty application boundary is named, and a platform adapter is loaded. A Windows adapter (`UAM.Input.Windows`, a low-level mouse hook) and a Linux adapter (`UAM.Input.Linux`, evdev read plus a temporary uinput virtual mouse) are reached from Settings or `UAM.Cli transform`; other hosts get an adapter that reports why it cannot transform. Neither OS hook has been exercised on a real host: they are covered by the gate tests and the manual check list in [`windows-smoke-test.md`](windows-smoke-test.md). | pass, with both hooks unverified |
| Authorization persistence | Deliberately absent: the only store is the code-defined baseline, so a grant made in memory does not survive a restart. Documented in `provider-authorization.md`, including why (governance state must not be mixed into study storage without an audited migration). The decision-ledger evaluator with its hash chain and golden vector exists but is not wired into import. | note (by design) |
| Participant consent | Enforced in code, not only in the UI: `LabExperimentalProfile.Create` throws when consent is absent, the study panel requires consent for experimental sessions, and pilot data is refused at import. | pass |
| Data provenance | Import identity is provider + source session id + SHA-256 of the exact bytes; a re-import only touches metadata. Editing provenance fields creates a new identity — accurate, and documented. The Integrations import card uses this same path, so a file picked by hand is not privileged over a watched one. | pass |
| Import validation | Schema major version, enum membership, per-observation validation and hash-based duplicate detection are all present. **There is no size, count or byte limit on an untrusted document**: the importer reads the whole file (`File.ReadAllTextAsync`) and the raw-capture payload can be arbitrary JSON. A large or hostile document is bounded only by available memory. The new file picker widens this surface from a watched folder to any file the user chooses. | should-fix |
| Theme files | `uam.themes.json` and `uam.tutorial.json` are local only, read with a fallback to defaults, and contain no executable content. A theme only sets colours and a name; it cannot inject markup, because values are validated as colours before use. The saved palette name is only rendered as text. | pass |
| Storage boundaries | No networking API is used anywhere in `src/` (a grep for `HttpClient`, `WebRequest`, `Socket` finds nothing outside an Avalonia doc comment). Watched-folder import is read-only — there is no `File.Move`/`File.Delete` in `src/` — non-recursive, sequential, and idempotent. The SQLite database is unencrypted, so participant ids live in plaintext on disk. | note |
| Sensitive information | No credentials, tokens or keys are present in the tree. The only study-shaped file outside version control is `docs/research/v0.4-pilot-gains.json`, which is git-ignored; it must stay uncommitted and unpublished. | pass (see G6) |
| Dependency vulnerabilities | None reported by NuGet audit for any project, including transitive packages. Not re-run for v1.2.2; no dependency version changed in this release. | pass |

## Documentation

| Document | Status |
| --- | --- |
| `README.md` | Test counts state the measured tree (`925`, 89 / 24 / 607 / 135 / 70), the download section names the v1.2.2 assets, their rounded sizes, their checksums and the licence, and the README links to this review. Two remaining imprecisions: the repo-layout `tests/` list omits `UAM.Cli.Tests`, and the `--save` text says observation storage goes through the import gate while `UAM.Cli --help` still says "Store accepted observations locally" — the README is the correct one. |
| `docs/release-notes.md` | A `v1.2.2` section covers the MIT licence, the theme-editor save fix and the unchanged 925 tests, above the `v1.2.1` section (custom themes, the first-run tour, the interface audit fixes). No `Unreleased` section remains. |
| `docs/architecture.md` | Accurate. Its dependency diagram now shows `UAM.Input` and the experimental/import gate; it still omits `UAM.Research`, `UAM.Desktop.ViewModels`, `UAM.Desktop` and several test projects, but the capability statements it makes are correct. |
| `docs/experimental-mode.md` | Documents the gate sequence, the audited override, the crafted-file refusals and the Windows and Linux transformation adapters, including the Linux evdev/uinput and `input`-group requirements. |
| `docs/input-layer.md` | Documents the normalization/telemetry rules, the three modes, the transformation refusals, and the Windows low-level hook and Linux evdev/uinput adapters (no kernel driver; Linux uses a temporary virtual mouse). |
| Installation instructions | The README has a *Download and install (v1.2.2)* section with the release link, per-platform install steps, checksum verification, the Linux licence path and `input`-group prerequisite, and the unsigned/no-auto-update caveat, and it still documents the side-by-side SDK bootstrap, `PATH`, and `dotnet restore/build/test` for building from source. |
| Themes and the tour | No standalone document. The behaviour is described in the README download section, in `docs/release-notes.md` and in the “Getting started” card in Settings. That is adequate for two small local features, but a short `docs/theming.md` that lists the theme tokens and where the two state files live would help a user who hand-edits them. |
| Research methodology | `docs/research/v0.4-protocol.md` is revision 3, DRAFT, not registered; `docs/research/README.md` covers registration, freeze and capture operations. `docs/v0.4-protocol.md` was a stale pre-revision-3 copy that nothing linked to; it now opens with a superseded banner pointing at the canonical file. |
| Provider authorization | The most thorough document in the repository. It clearly separates what exists (code-defined baseline, evaluator) from what does not (persistence, admin CLI, triggers, rollback marker). |
| CLI reference | Matches both binaries' `--help` output except the `--save` wording above. Both banners read the assembly version (`UAM v1.2.2`, `UAM Research v1.2.2`), so neither goes stale at the next tag. |
| Known limitations | Thorough and honest; nothing in it was found to be understated. |
| Security documentation | No standalone security document exists. Security properties are spread across `architecture.md` (import gate, provider policy), `provider-authorization.md` (scopes, evidence, fail-closed rules) and the README (Lab confinement, `UAM_TRACE`). A short `docs/security.md` index of those properties and their threat model is recommended; it was not written in this pass because it would duplicate the three documents above. |

## Release engineering

| Area | Finding | Severity |
| --- | --- | --- |
| Versioning | Version `1.2.2` is defined in `Directory.Build.props` (`Version`, `AssemblyVersion`, `FileVersion`), both CLI banners read it from the assembly, and the `.deb` metadata carries `Version: 1.2.2`. Remaining: no `<InformationalVersion>` is set in the props file. | pass |
| Release notes | `docs/release-notes.md` has dated sections through `v1.2.2`. The `v1.2.2` section carries the MIT licence, the theme-editor save fix and the unchanged 925 tests; `v1.2.1` carries custom themes, the first-run tour and the interface audit fixes. No `Unreleased` sections remain. | pass |
| Licensing | `LICENSE` (MIT) is in the tree, named in the README, and installed by the `.deb` as `/usr/share/doc/uam/copyright`. `v1.2.2` is the first tag whose tree and Debian package carry it. The Windows `.exe` holds no copy of the text. | pass |
| CI | `.github/workflows/build.yml` restores, builds and tests `UAM.slnx` on `ubuntu-latest` and `windows-latest` for every push and pull request; it passed on the v1.2.0 tree (run `48900090793`) and the file is unchanged. **The v1.2.1 run was not watched**, so this tree's CI result is unknown to this review; its local `Release` build and test run is the recorded check. A tagged release job that runs the publish and packaging commands is still absent. | pass at v1.2.0, unconfirmed for v1.2.1 |
| Migration strategy | `EnsureCreated` plus additive `CREATE TABLE IF NOT EXISTS`/column statements. Covered by `VersionThreeDatabase_OpensAndReceivesAdditiveColumns` and `LegacyObservationsWithoutExclusionColumn_KeepOldRowsAndAdmitATag`, so the v0.3 → current opening path is tested. There is no schema-version row, no down-migration, no backup/restore story and no formal EF migrations. Fine while the tool is single-user and local; not fine for a stable release that promises upgrade safety. v1.2.2 adds no table or column, so this release does not deepen the gap. | blocker |
| Packaging | Two self-contained artifacts are built and published for v1.2.2 (see [Published v1.2.2 artifacts](#published-v122-artifacts)): a Windows x64 single-file `.exe` and a Debian `amd64` `.deb` with launcher, desktop entry, icon, the Linux input udev rule and the licence under `/usr/share/doc`. The two commands now live in `scripts/package.sh`, the Debian tree in `packaging/linux` (launcher, desktop entry, icon, control template) with the udev rule from `src/UAM.Input.Linux` and `LICENSE` as `copyright`, so a clone rebuilds the same layout. A rebuild from a later commit is not byte-identical to the published files, because the informational version and the resource version carry the commit. Still absent: code signing, an auto-update channel, any macOS artifact, any package for the CLI or research tools, and a CI job that runs the script. | note (partly closed) |
| Clean installation | Last verified on the pre-v1.0 tree: a fresh clone built and its committed tests passed (619/619) with no local state beyond the SDK. A fresh clone of the v1.2.1 tag was not re-run for this refresh. | pass (not re-run at v1.2.1) |
| Upgrade behaviour | An older database opens and receives additive columns (tested, see above). Downgrade is unsupported, and a future release that needs a destructive change has no defined path. The new `uam.themes.json` and `uam.tutorial.json` files are optional: a missing file means default palette and first-run tour, so an upgrade from 1.2.0 needs no migration, and a downgrade ignores them. | blocker (with migration), not deepened by 1.2.2 |
| Reproducible builds | `Deterministic=true` is set and a rebuild in a fresh clone produced a byte-identical `UAM.Core.dll`. Cross-machine reproducibility is **not** established: no lock file, no `ContinuousIntegrationBuild`/`PathMap`, no SourceLink, and no CI to compare digests. | should-fix |

## Release gates

Close these before tagging anything as a release. The `v1.2.1` tag and its two
binaries were published with **G3 and G4 still open**; v1.2.2 closes G4 in the
artifacts themselves. The remaining deviation is G3, which is what the verdict
above asks a reader to weigh.

- **G1 — clean tree. CLOSED.** The tracked tree equals `211aa00`, so the README
  states 925 tests, the release notes state the same count and this review
  states the same artifacts.
- **G2 — one version, everywhere. CLOSED for `v1.2.2`.** `Directory.Build.props`
  holds `1.2.2`, both the `UAM.Cli` and the `UAM.Research` banner print it
  from the assembly through `UAM.Core.AppVersion`, the `.deb` metadata carries
  `Version: 1.2.2`, and the release notes have a `v1.2.2` section and the tag
  exists. Remaining cosmetic gap: `<InformationalVersion>` is not set by hand
  (it comes from the build), so a local build reads `1.2.2+<commit>`.
- **G3 — migration decision. OPEN.** Either adopt EF migrations, or write down
  the additive-upgrade contract with its supported-and-tested range plus a
  backup step before first launch of a new version. Do not leave it implicit.
- **G4 — licence. CLOSED on 2026-12-13, shipped in `v1.2.2`.** A `LICENSE` file
  (MIT) and a README section state the terms for the source and the binaries,
  and the `.deb` installs the text as `/usr/share/doc/uam/copyright`. The
  Windows `.exe` has no copy of the text inside it; a user gets the terms from
  the repository and the release page.
- **G5 — CI. CLOSED for `v1.2.0`, unconfirmed for `v1.2.2`.** The workflow still
  builds and tests `UAM.slnx` on Ubuntu and Windows, but its run for this tree
  was not watched. A tagged release job that runs the publish and packaging
  commands above is still absent.
- **G6 — data hygiene at tag time. CLOSED for `v1.2.2`.** `uam.db`,
  `uam.db-shm`, `uam.db-wal`, `uam-experimental.json`, `uam.tray.json`,
  `uam.themes.json`, `uam.tutorial.json`, `docs/research/v0.4-pilot-gains.json`,
  `imports/*.json` and the `artifacts/` tree are git-ignored and untracked, and
  the tagged tree contains no participant-level data. Re-check at every later
  tag.

Recommended but not blocking a pre-1.0 tag:

- pin the dependency graph (`RestorePackagesWithLockFile`), then update the test
  stack and the Avalonia patch release in one reviewed change;
- put an upper bound on imported document size and raw-capture payloads before
  accepting third-party documents;
- add a coverage gate so the measured 76% line / 48% branch cannot drift;
- add `docs/security.md` as an index of the properties listed above.

The earlier suggestion to keep the theme editor open across a save is done in
`v1.2.2`.

## Decisions the maintainer must make

1. **Which version this is. DECIDED: `1.2.2`.** `Directory.Build.props` sets it
   and the CLI and research banners read it from the assembly. The v0.4 study
   remains an unregistered draft inside that release.
2. **Whether binaries ship at all. DECIDED: they ship, unsigned.** A Windows
   x64 `.exe` and a Debian `amd64` `.deb` are published on the v1.2.2 release,
   built from the tag and checksum-matched after download. Code signing, macOS
   packaging and auto-update remain out of scope; G3 was still open when they
   were published.
3. **Whether research tooling ships in the same artifact.** It is a separate
   executable with enforced architecture isolation, which makes splitting it a
   packaging decision rather than a code change.
4. **Licence. DECIDED: MIT.** `LICENSE` landed on 2026-12-13 and both v1.2.2
   artifacts ship under it (G4).
5. **Migration approach** — formal EF migrations versus a documented additive
   contract (G3).

## What this review did not verify

- The desktop UI was driven on Linux under Xvfb only. It was **not** opened on
  Windows or under a real desktop session, so window management, the tray, the
  icon, the file picker dialog and DPI scaling are visually unverified. The
  Windows `.exe` was never executed.
- Windows and macOS were not built or run; the X11/Wayland pointer-confinement
  paths were not exercised.
- `simulate.py` was not run to completion (documented at roughly 33 hours for
  the full pre-registration grid).
- No study data exists, no registration marker is present, and no freeze was
  produced; research claims were not and cannot be validated here.
- Performance was not measured at all.
- Coverage, dependency vulnerabilities, outdated packages, determinism and the
  analysis script were not re-run for v1.2.2; their last recorded results are
  carried over and marked as such.
- CI was not watched for this tree, so the Ubuntu and Windows runner result for
  `211aa00` is unknown here.
- The published artifacts were checksum-verified and smoke-run, but the `.deb`
  was not installed with `dpkg` over an existing version, and the Linux
  transformation path was not run against real devices.

## Changes made during this review

- Fixed the single clean-build warning (`xUnit2000` argument order in
  `tests/UAM.Desktop.Tests/V04RegistrationTests.cs`).
- Added a superseded banner to the stale `docs/v0.4-protocol.md`.
- Made the README test counts match the measured tree while keeping the
  committed-HEAD number visible.
- Recorded the pending dashboard directional-bias-map change in
  `docs/release-notes.md`.
- Added this document and linked it from the README.
- (Refresh after the v1.0 merge) Fast-forwarded `main` to `0544752`, committed
  the directional-bias-map change, reconciled the README/release-notes
  conflicts, and updated this review's scope, verdict, counts, gates and
  decisions for the merged release.
- (Packaging and publication pass, 2026-12-06) Published
  `UAM-1.0.0-win-x64.exe` and `uam_1.0.0_amd64.deb` on the `v1.0.0` release,
  recorded their sizes and SHA-256 digests, added the
  published-artifact section with its
  verification and non-verification lists, re-scored the Packaging row, closed
  G6 for this tag, moved G2 to *partly closed*, and restated G3-G5 as the open
  gates. The README's "installers are out of scope" claim was replaced with
  download and install instructions.
- (v1.1.0 packaging and publication pass, 2026-12-10) Built the Windows x64
  single-file `.exe` and the Debian `amd64` `.deb` from `7e1e085`, moved the
  `v1.1.0` tag to that commit, created the release with both files and
  `SHA256SUMS.txt`, and replaced this document's scope, verdict, artifact table,
  verification table and counts with the v1.1.0 ones. Rows that were not re-run
  for this tag now say so. The README download section was pointed at v1.1.0 in
  the same pass.
- (v1.2.0 packaging and publication pass, 2026-12-12) Bumped the version to
  `1.2.0`, built the Windows x64 single-file `.exe` and the Debian `amd64`
  `.deb`, and replaced this document's scope, verdict, artifact table,
  verification table and counts with the v1.2.0 ones. The Linux smoke run found
  that the named-event single-instance guard aborts on Linux; it was replaced
  with a named mutex plus a file activation marker before the artifacts were
  rebuilt. The first CI run then found that a host without libX11 threw from the
  foreground-probe constructor; that load failure is now reported as an
  unavailable probe, the full suite was re-run, and both artifacts were rebuilt
  and republished. The README download section was pointed at v1.2.0 in the
  same pass.
- (v1.2.1 theming, tutorial and publication pass, 2026-12-13) Added the custom
  theme editor with `uam.themes.json` persistence, the seven-step first-run tour
  with `uam.tutorial.json`, and the remaining interface-audit fixes (empty
  Analysis and Profiles, the Integrations import card with its absolute path,
  the "No recommendations yet" hint, disabled primary buttons, the compact
  sidebar and the Lab Abort button). Bumped the version to `1.2.1`, built both
  artifacts from `bf0ade1`, and replaced this document's scope, verdict,
  artifact table, verification table and counts with the v1.2.1 ones. The Xvfb
  pass drove the tour, the theme editor and pickers, restart persistence,
  deletion, import, the approval flow and the empty states; it found the stale
  sidebar theme-picker label, which is now bound to the palette name instead of
  copied once. The README download section was pointed at v1.2.1.

- (Licence and theme-editor fix, 2026-12-13) Added `LICENSE` (MIT), a README
  licence section, and the post-tag fix that keeps the Settings theme editor
  and its "Saved …" status in place when a palette is saved. Closed G4 and
  re-scored the Licensing and Theming ergonomics rows.
- (v1.2.2 packaging and publication pass, 2026-12-13) Bumped the version to
  `1.2.2`, added the licence to the Debian package as
  `/usr/share/doc/uam/copyright`, built the Windows x64 single-file `.exe` and
  the Debian `amd64` `.deb` from `211aa00`, and published them with
  `SHA256SUMS.txt`. Replaced this document's scope, verdict, artifact table,
  verification table and counts with the v1.2.2 ones, closed G4 in the gates,
  and pointed the README download section at v1.2.2. The packaged `.deb` binary
  was started under Xvfb and the theme save was driven again to see the expander
  and its "Saved …" message stay.
- (Packaging script, 2026-12-13) Moved the ad-hoc publish and `dpkg-deb`
  commands into `scripts/package.sh` and the Debian files into `packaging/linux`,
  and documented the script in the README. Its output has the same 272 entries,
  file modes, file sizes and control file as the published v1.2.2 `.deb`; the
  only differences are the group-write bit on its 16 directories (755 here, 775
  in the published file, which came from the ad-hoc run's umask) and the 12 UAM
  assemblies, whose informational version names the commit they were built from.

A tag and two binaries are published. G4 closed after the tag.
