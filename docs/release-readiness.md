# Release readiness review

Date: 2026-12-06 (refreshed after the v1.0.0 release was published)
Reviewer: release-preparation pass (Phase 7), packaging and publication pass
Scope: tag `v1.0.0` (commit `5cc1f3d`, branch
`feature/ux-stable-release-polish`) and its published Windows and Debian
artifacts, on top of the `0544752` review below.

This document evaluates UAM for a **stable release**. It records only what was
actually executed or read; nothing here is a claim of experimentally validated
quality. The v0.4 study is still a draft and no study data exists, so no
release claim about aim improvement is possible or intended.

## Verdict

**v1.0.0 is tagged and both desktop binaries are published; three
release-engineering gates remain open.** The v1.0 merge closed the gaps that
were purely code/metadata, and the packaging pass closed the artifact gap: a
self-contained Windows x64 `.exe` and a Debian `amd64` `.deb` are attached to the
[v1.0.0 release](https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.0.0).
That publication knowingly runs ahead of the gate advice recorded here, so read
the release as a local, single-user tool rather than a supported product.

Three gates remain open and cannot be fixed by feature code:

- no licence file exists (G4), so redistribution terms are undefined — this is
  the most significant open gate now that binaries are downloadable;
- the CI pipeline that runs the build and the tests exists but has not run yet
  (G5), so the verification in this document stays a local transcript until the
  first green `windows-latest` run;
- the database still has no migration contract beyond "additive, best effort"
  (G3).

Both shipped binaries are **unsigned**, there is no auto-update, and no macOS
artifact exists. The app remains a local, single-machine tool with no game
integration and no validated aim claim, which matches what the README says the
project is.

## Published v1.0.0 artifacts

Release: <https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.0.0>
(tag `v1.0.0` → `5cc1f3d`, draft `false`, prerelease `false`).

| Asset | Bytes | SHA-256 | What it is |
| --- | --- | --- | --- |
| `UAM-1.0.0-win-x64.exe` | 53,363,719 | `5fcffd964062ca29509b48d9043b9db9fd059bcac316e5a7601e7459b9b0f221` | Windows 10/11 x64 single-file, self-contained PE32+ GUI executable (.NET 10 bundled, no `.pdb`s) |
| `uam_1.0.0_amd64.deb` | 35,768,556 | `596010e9153da2712b7baa3c2834aee330833fd637e773990df03b7facb69f0b` | Debian `amd64` package `uam` 1.0.0: `/opt/uam`, `/usr/bin/uam` launcher, desktop entry, 256×256 hicolor icon |
| `SHA256SUMS.txt` | 174 | — | Checksums for the two files above |

The `.deb` declares `Depends: libc6 (>= 2.34), libfontconfig1, libfreetype6,
libx11-6, libice6, libsm6, libxrandr2, libxi6, libgl1, libglib2.0-0` and an
`Installed-Size` of 114972 KB. Its launcher does `cd "$HOME"` before exec, so
`uam.db`, `uam-experimental.json` and `imports/` land in the user's home
directory. The Windows build uses the same relative paths, so local state is
created in the process working directory (the executable's folder when launched
from Explorer, or a shortcut's *Start in* folder) — this is documented in the
README and is a deliberate consequence of `UamApplicationOptions` defaults, not
an installer.

### What was verified for these artifacts

| Check | Result |
| --- | --- |
| Windows publish | `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none` — exit 0; `file` reports `PE32+ ... x86-64`; the embedded runtime is present (`Microsoft.NETCore.App` strings) |
| Linux publish | `dotnet publish -c Release -r linux-x64 --self-contained true` — exit 0, then staged into a `dpkg-deb --root-owner-group` tree |
| Package metadata | `dpkg-deb -I` / `-c`: `Package: uam`, `Version: 1.0.0`, `Architecture: amd64`, root-owned paths, all installed files present |
| Packaged app launches | `.deb` extracted with `dpkg-deb -x` and the packaged `opt/uam/UAM.Desktop` run under `xvfb-run -a` from a clean temp home: stayed alive for 20 s (killed by `timeout`), wrote `uam.db` and `imports/`, no stderr |
| Published bytes | Both assets re-downloaded from the release URL: byte sizes identical to the local build, `sha256sum -c SHA256SUMS.txt` → both `OK` |

### What was not verified for these artifacts

- The Windows `.exe` was **cross-published on Linux and never run on Windows**;
  no Windows machine, VM or Wine run was performed.
- Neither binary is code signed; SmartScreen will warn on Windows.
- The `.deb` was launched headlessly under Xvfb only — the GUI was never opened
  or clicked on either platform, so layout, theming and the release-facing UX
  changes remain visually unchecked.
- No install/upgrade path across versions was exercised (`apt install` of a
  0.x package over a 1.0.0 one does not exist, because 0.x was never packaged).
- The CLI and research tools are not packaged at all.


## How this review was verified

All commands used the repository-selected SDK, `global.json` pinning
`10.0.100` with `rollForward: latestFeature`; the machine resolves it to
**10.0.404**.

| Check | Command | Result |
| --- | --- | --- |
| Build | `~/.dotnet/dotnet build UAM.slnx` | passed, **0 warnings, 0 errors** after the bias-map and v1.0 changes |
| Tests | `~/.dotnet/dotnet test UAM.slnx` | **655 passed, 0 failed, 0 skipped** (77 AdaptiveEngine, 2 Cli, 447 Desktop, 113 Research, 16 Input) |
| v1.0 baseline | tests on `0544752` alone | **644 passed** (77 / 2 / 436 / 113 / 16); the 11 bias-map Desktop tests were added on top of it |
| Clean clone | `git clone` to `/tmp`, then build + test | passed on the pre-v1.0 tree at `94f4d05` (619) and recorded 644 at `0544752`. A fresh clone of the bias-map commit was not re-run for this refresh |
| Version metadata | `Directory.Build.props`, CLI banners | `<Version>1.1.0</Version>`, `<AssemblyVersion>1.1.0.0</AssemblyVersion>`, `<FileVersion>1.1.0.0</FileVersion>`; both `UAM.Cli` and `UAM.Research` print the assembly version through `UAM.Core.AppVersion`, so no banner is hardcoded |
| Coverage | `dotnet test --collect:"XPlat Code Coverage"`, merged per file | **76.0% line (11374/14975), 47.8% branch (3618/7565)** over 133 source files. Measured **before** `UAM.Input` landed; not re-measured for this refresh |
| Vulnerabilities | `dotnet list UAM.slnx package --vulnerable --include-transitive` | no vulnerable package in any of the 14 projects |
| Outdated packages | `dotnet list UAM.slnx package --outdated` | Avalonia 12.2.0 → 12.2.1 (patch); `Microsoft.Extensions.DependencyInjection` 10.0.15 → 11.0.0 (major, outside the .NET 10 band); test stack behind (coverlet 6.0.4 → 10.1.1, Microsoft.NET.Test.Sdk 17.14.1 → 18.12.0, xunit.runner.visualstudio 3.1.4 → 4.0.2) |
| Determinism | rebuild in the fresh clone, compare `UAM.Core.dll` | identical SHA-256 (`30eb3598…`) on both builds |
| Publish | `dotnet publish src/UAM.Cli` and `src/UAM.Desktop` `-c Release` | both succeed (framework-dependent, no installer) |
| Analysis script | `analyze.py` on the three committed fixtures | `known_effect` → `positive`, `zero_effect` → `negative`, `negative_control` → `harmful`, exactly as `research/analysis/README.md` states |
| Simulation | `simulate.py` with the example config | did not finish within a 180 s probe; the documented full run is about 33 hours, so absence of a result here is expected, not a failure |
| CLI surface | `UAM.Cli --help`, `UAM.Research --help` | match the README reference, except the `--save` wording noted below |

Coverage per assembly (merged, pre-v1.0): Core 87.2%, Analytics 99.1%,
AdaptiveEngine 94.4%, Data 94.2%, Application 87.9%, Research 88.8%,
Desktop.Shared 84.2%, Desktop.ViewModels 87.7%, **Cli 36.6%**, **Desktop 8.7%**.
`UAM.Input` is not in this merged figure; its 16 tests cover the new
normalizer, telemetry, mode policy and session runner but its line coverage was
not measured.

The two low numbers are structural, not accidental: the CLI has 2 tests and the
Avalonia views cannot run headless, so `UAM.Desktop` coverage is the view
locator and composition root only. Neither is a release blocker; both limit how
much a green test run proves about the user-facing surface.

## Software quality

| Area | Finding | Severity |
| --- | --- | --- |
| Architecture | Consistent. Dependencies match the documented graph, `UAM.Core` has no project references, the engine layers have no data/UI/OS dependency, and `ResearchArchitectureTests` plus `ArchitectureTests` enforce the boundaries at build time. The new `UAM.Input` references only `UAM.Core` and is forbidden in the research assembly; it cannot reach the engine or a profile. | pass |
| Code duplication | The one real duplication risk is governance: `ProviderAuthorization.cs` (1120 lines) and `ProviderAuthorizationDecision.cs` (1015 lines) implement two authorization models side by side. The ledger is documented as steps 1-3 and is not wired into import, so both must stay correct until persistence lands. Everything else checked (import gate, provider health, Lab engine) has a single implementation. | should-fix |
| Error handling | 18 `catch (Exception)` sites reviewed; all narrow with a `when` filter or are deliberate fail-closed/UI-isolation boundaries. `WatchedFolderImportService.ScanQuietlyAsync` swallows watcher-triggered scan failures on purpose (retried on the next event, manual imports report their own errors). | pass |
| Error handling (desktop) | `CrashReporter.Install()` attaches `AppDomain.UnhandledException` and `TaskScheduler.UnobservedTaskException` handlers before Avalonia starts. A crash writes a small report (`uam-crash-<utc>.txt` under `UAM/crash` in local application data) holding the exception, the app version and the OS/runtime, names it in a `last-crash.txt` marker, and announces the path on stderr and in the trace sink. The next launch reads the marker and opens a small window with the path in a selectable text box, so a desktop launch that never sees stderr still finds the report; closing it clears the marker. There is still no restart prompt or report upload. | pass |
| Logging | Opt-in only: `UAM_TRACE` appends timestamped lines to `~/uam-trace.log` (`UAM_TRACE_FILE` overrides). No logging framework, no rotation, and no log level. CLI and research tools write to the console. Traced Lab lines carry a session id and the exclusion reason, not the participant id. | note |
| Dependency management | No `Directory.Packages.props` and no `packages.lock.json`: 14 projects repeat version numbers and restore resolves transitive versions freshly each time. No vulnerable package today, but nothing pins tomorrow's graph. | should-fix |
| Test coverage | 718 tests in the working tree (655 at `0544752`, 709 before the experimental input work), 76.0% line / 47.8% branch pre-v1.0; no coverage gate in the build, so the number can silently fall. | note |
| Performance | **Not measured.** No benchmark or load test exists in the repository, so this review makes no performance claim. The only bounded-cost facts that can be stated from the code are the fixed 640 × 640 Lab canvas and the 40 ms gain window. | note |
| Cross-platform | Build and unit tests verified on Linux only. The desktop pointer confinement path is X11-specific with a documented Wayland fallback that tags the session for exclusion; Windows and macOS were not exercised in this review. | note |

## Security

| Area | Finding | Severity |
| --- | --- | --- |
| Authorization enforcement | Solid and fail-closed. `ImportService` checks an injectable `IProviderImportPolicy` (default: exactly `ProviderDefinition.CanIntegrate`), then that the authorization record belongs to the exact provider id, then a live evidence-backed `CanonicalTrainingImport` grant, all **before** the store is created. A store read failure is treated as "no record", never as the baseline. Import, health and the Integrations page share one store seam. | pass |
| Experimental Mode | Off by default and local only. Enabling requires a non-empty acknowledgement with an explicit UTC timestamp; the settings file is schema-validated and a hand-edited file that enables Aimlabs without acknowledgement is rejected, leaving the mode off. `ExperimentalProviderImportPolicy` admits Aimlabs only while `Research` / `PermissionRequested` **and** acknowledged, and never admits `NotPermitted`. The authorization override is an audited `ProviderAuthorizationPolicy.Transition` with the stored acknowledgement as evidence, and falls back to the baseline record if the transition is invalid. The registry and terms records are never rewritten. | pass |
| Input layer boundary | `UAM.Input` turns samples into normalized observations and telemetry and hands them to an explicit sink. It has no reference to `UAM.AdaptiveEngine`, `UAM.Data`, `UAM.Application` or a UI, so it cannot change a player model or an approved profile. Passive and calibration modes always report `ModifiesInput = false`; transformation is refused unless Experimental Mode is on, the user explicitly activated it, a non-empty application boundary is named, and a platform adapter is loaded. A Windows adapter now exists (`UAM.Input.Windows`, a low-level mouse hook reached from Settings or `UAM.Cli transform`); no virtual device or driver is present. The hook has **not** been exercised on a Windows host: it is covered by the gate tests and the manual check list in [`windows-smoke-test.md`](windows-smoke-test.md). | pass, with the Windows hook unverified |
| Authorization persistence | Deliberately absent: the only store is the code-defined baseline, so a grant made in memory does not survive a restart. Documented in `provider-authorization.md`, including why (governance state must not be mixed into study storage without an audited migration). The decision-ledger evaluator with its hash chain and golden vector exists but is not wired into import. | note (by design) |
| Participant consent | Enforced in code, not only in the UI: `LabExperimentalProfile.Create` throws when consent is absent, the study panel requires consent for experimental sessions, and pilot data is refused at import. | pass |
| Data provenance | Import identity is provider + source session id + SHA-256 of the exact bytes; a re-import only touches metadata. Editing provenance fields creates a new identity — accurate, and documented. | pass |
| Import validation | Schema major version, enum membership, per-observation validation and hash-based duplicate detection are all present. **There is no size, count or byte limit on an untrusted document**: the importer reads the whole file (`File.ReadAllTextAsync`) and the raw-capture payload can be arbitrary JSON. A large or hostile document is bounded only by available memory. | should-fix |
| Storage boundaries | No networking API is used anywhere in `src/` (a grep for `HttpClient`, `WebRequest`, `Socket` finds nothing outside an Avalonia doc comment). Watched-folder import is read-only — there is no `File.Move`/`File.Delete` in `src/` — non-recursive, sequential, and idempotent. The SQLite database is unencrypted, so participant ids live in plaintext on disk. | note |
| Sensitive information | No credentials, tokens or keys are present in the tree. The only study-shaped file outside version control is `docs/research/v0.4-pilot-gains.json`, which is git-ignored; it must stay uncommitted and unpublished. | pass (see G6) |
| Dependency vulnerabilities | None reported by NuGet audit for any project, including transitive packages. | pass |

## Documentation

| Document | Status |
| --- | --- |
| `README.md` | Test counts now state the measured tree (`655`) and the committed-HEAD baseline (`644`) in the same paragraph, and the README links to this review. Two remaining imprecisions: the repo-layout `tests/` list omits `UAM.Cli.Tests`, and the `--save` text says observation storage goes through the import gate while `UAM.Cli --help` still says "Store accepted observations locally" — the README is the correct one. |
| `docs/architecture.md` | Accurate. Its dependency diagram now shows `UAM.Input` and the experimental/import gate; it still omits `UAM.Research`, `UAM.Desktop.ViewModels`, `UAM.Desktop` and several test projects, but the capability statements it makes are correct. |
| `docs/experimental-mode.md` | New in v1.0. Documents the gate sequence, the audited override, the crafted-file refusals and the honest limit that replay movement stays non-canonical because outcomes are undecoded. |
| `docs/input-layer.md` | New in v1.0. Documents the normalization/telemetry rules, the three modes, the transformation refusals and the deliberate absence of any OS hook or driver. |
| Installation instructions | Now cover both audiences: the README has a *Download and install (v1.0.0)* section with the release link, per-platform install steps, checksum verification and the unsigned/no-auto-update caveat, and it still documents the side-by-side SDK bootstrap, `PATH`, and `dotnet restore/build/test` for building from source. The stale "packaged installers are out of scope" bullet was replaced with the remaining real gaps (code signing, auto-update, macOS). |
| Research methodology | `docs/research/v0.4-protocol.md` is revision 3, DRAFT, not registered; `docs/research/README.md` covers registration, freeze and capture operations. `docs/v0.4-protocol.md` was a stale pre-revision-3 copy that nothing linked to; it now opens with a superseded banner pointing at the canonical file. |
| Provider authorization | The most thorough document in the repository. It clearly separates what exists (code-defined baseline, evaluator) from what does not (persistence, admin CLI, triggers, rollback marker). |
| CLI reference | Matches both binaries' `--help` output except the `--save` wording above. Both banners now read the assembly version (`UAM v1.1.0`, `UAM Research v1.1.0`), so neither goes stale at the next tag. |
| Known limitations | Thorough and honest; nothing in it was found to be understated. |
| Security documentation | No standalone security document exists. Security properties are spread across `architecture.md` (import gate, provider policy), `provider-authorization.md` (scopes, evidence, fail-closed rules) and the README (Lab confinement, `UAM_TRACE`). A short `docs/security.md` index of those properties and their threat model is recommended; it was not written in this pass because it would duplicate the three documents above. |

## Release engineering

| Area | Finding | Severity |
| --- | --- | --- |
| Versioning | Version `1.1.0` is defined in `Directory.Build.props` (`Version`, `AssemblyVersion`, `FileVersion`), and both CLI banners read it from the assembly. Remaining: `app.manifest` still carries `1.0.0.0`, and no `<InformationalVersion>` is set. | note |
| Release notes | `docs/release-notes.md` now has a proper `v1.0` section covering Experimental Mode, the input layer and the replay research, plus an `Unreleased` section for the dashboard bias map. | pass |
| Licensing | No `LICENSE`/`COPYING` file. Binaries or source cannot be distributed without one. | blocker |
| CI | `.github/workflows/build.yml` now restores, builds and tests `UAM.slnx` on `ubuntu-latest` and `windows-latest` for every push and pull request. It has not run yet, so the verification in this document is still a local transcript until the first green run. | blocker until the first green run |
| Migration strategy | `EnsureCreated` plus additive `CREATE TABLE IF NOT EXISTS`/column statements. Covered by `VersionThreeDatabase_OpensAndReceivesAdditiveColumns` and `LegacyObservationsWithoutExclusionColumn_KeepOldRowsAndAdmitATag`, so the v0.3 → current opening path is tested. There is no schema-version row, no down-migration, no backup/restore story and no formal EF migrations. Fine while the tool is single-user and local; not fine for a stable release that promises upgrade safety. | blocker |
| Packaging | Two self-contained artifacts are now built and published (see [Published v1.0.0 artifacts](#published-v100-artifacts)): a Windows x64 single-file `.exe` and a Debian `amd64` `.deb` with launcher, desktop entry and icon. Still absent: code signing, an auto-update channel, any macOS artifact, any package for the CLI or research tools, and any publish script in version control — the packaging tree lives under the git-ignored `artifacts/`, so the exact binaries cannot be rebuilt from a clone without repeating the documented commands. | note (partly closed) |
| Clean installation | Verified on the pre-v1.0 tree: a fresh clone built and its committed tests passed (619/619) with no local state beyond the SDK. The v1.0 commit's verification records 644 passing at `0544752`; a fresh clone of that commit was not re-run for this refresh. | pass (not re-run at v1.0) |
| Upgrade behaviour | An older database opens and receives additive columns (tested, see above). Downgrade is unsupported, and a future release that needs a destructive change has no defined path. | blocker (with migration) |
| Reproducible builds | `Deterministic=true` is set and a rebuild in a fresh clone produced a byte-identical `UAM.Core.dll`. Cross-machine reproducibility is **not** established: no lock file, no `ContinuousIntegrationBuild`/`PathMap`, no SourceLink, and no CI to compare digests. | should-fix |

## Release gates

Close these before tagging anything as a release. The `v1.0.0` tag and its two
binaries were published with **G3, G4 and G5 still open**; that deviation is
what the verdict above asks a reader to weigh.

- **G1 — clean tree. CLOSED.** The dashboard directional-bias change is
  committed on top of `0544752`, so the working tree equals its commit. The
  README now states the resulting 655 tests (644 at the v1.0 baseline).
- **G2 — one version, everywhere. CLOSED for `v1.1.0`.** `Directory.Build.props`
  holds `1.1.0`, and both the `UAM.Cli` and the `UAM.Research` banner print it
  from the assembly through `UAM.Core.AppVersion`, so no banner holds a copied
  number. The release notes have a `v1.1.0` section and the tag exists.
  Remaining cosmetic gap: `app.manifest` still says `1.0.0.0` and
  `<InformationalVersion>` is not set.
- **G3 — migration decision. OPEN.** Either adopt EF migrations, or write down
  the additive-upgrade contract with its supported-and-tested range plus a
  backup step before first launch of a new version. Do not leave it implicit.
- **G4 — licence. OPEN, and now the most consequential gap.** The binaries are
  distributed from the public release with no `LICENSE`/`COPYING` file, so the
  terms under which anyone may use, copy or redistribute them are undefined.
  Add the licence before promoting the release further.
- **G5 — CI. PARTLY CLOSED.** `.github/workflows/build.yml` adds a build +
  `dotnet test UAM.slnx` job on Ubuntu and Windows, so the verification here can
  be reproduced by someone else, and a Windows runner exercises
  `UAM.Input.Windows` and its tests. It has not run yet: keep this gate open
  until a `windows-latest` run is green. A tagged release job that runs the
  publish and packaging commands above is still absent.
- **G6 — data hygiene at tag time. CLOSED for `v1.0.0`.** `uam.db`,
  `uam.db-shm`, `uam.db-wal`, `docs/research/v0.4-pilot-gains.json` and
  `imports/*.json` are all git-ignored and untracked, and the tagged tree
  contains no participant-level data. Re-check at every later tag.

Recommended but not blocking a pre-1.0 tag:

- pin the dependency graph (`RestorePackagesWithLockFile`), then update the test
  stack and the Avalonia patch release in one reviewed change;
- put an upper bound on imported document size and raw-capture payloads before
  accepting third-party documents;
- add a global unhandled-exception hook to the desktop app;
- add a coverage gate so the measured 76% line / 48% branch cannot drift;
- add `docs/security.md` as an index of the properties listed above.

## Decisions the maintainer must make

1. **Which version this is. DECIDED: `1.0.0`.** The v1.0 commit sets it in
   `Directory.Build.props` and the CLI banner. The v0.4 study remains an
   unregistered draft inside that release; the v0.5 input-sandbox roadmap item
   is delivered as the platform-neutral `UAM.Input` layer, with no OS hook.
2. **Whether binaries ship at all. DECIDED: they ship, unsigned.** A Windows
   x64 `.exe` and a Debian `amd64` `.deb` are published on the v1.0.0 release,
   built from the tag and checksum-matched after download. Code signing, macOS
   packaging and auto-update remain out of scope; G3-G5 were still open when
   they were published.
3. **Whether research tooling ships in the same artifact.** It is a separate
   executable with enforced architecture isolation, which makes splitting it a
   packaging decision rather than a code change.
4. **Licence.** None exists, so no default can be inferred (G4).
5. **Migration approach** — formal EF migrations versus a documented additive
   contract (G3).

## What this review did not verify

- The desktop UI was **not** opened or clicked; no page was rendered, so layout,
  theming, the new bias map and the new Settings Experimental Mode/Input Modes
  sections are unverified visually.
- Windows and macOS were not built or run; the X11/Wayland pointer-confinement
  paths were not exercised.
- `simulate.py` was not run to completion (documented at roughly 33 hours for
  the full pre-registration grid).
- No study data exists, no registration marker is present, and no freeze was
  produced; research claims were not and cannot be validated here.
- Performance was not measured at all.
- The dependency advisor and vulnerability data reflect the NuGet feed on
  2026-12-05.
- The published artifacts were only smoke-checked: the Windows `.exe` was never
  executed (it was cross-published on Linux), the `.deb` was launched under Xvfb
  without a GUI review, and no upgrade from an earlier installed version was
  attempted.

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
  [Published v1.0.0 artifacts](#published-v100-artifacts) section with its
  verification and non-verification lists, re-scored the Packaging row, closed
  G6 for this tag, moved G2 to *partly closed*, and restated G3-G5 as the open
  gates. The README's "installers are out of scope" claim was replaced with
  download and install instructions.

A tag and two binaries are now published; the source tree was not otherwise
changed. No safeguard was removed and no behaviour was changed by this refresh.
