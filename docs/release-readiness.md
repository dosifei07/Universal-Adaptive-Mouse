# Release readiness review

Date: 2026-12-25 (refreshed for the v1.3.2 release)
Reviewer: v1.3.2 desktop patch, on top of the v1.3.1 review
Scope: the v1.3.2 tree on branch `release/v1.2.1`, the `Release` build and
tests run locally, and the artifacts built by the release workflow, on top of
the v1.3.1 review and earlier reviews below.

This document evaluates UAM for a **stable release**. It records only what was
actually executed or read; nothing here is a claim of experimentally validated
quality. The v0.4 study is still a draft and no study data exists, so no
release claim about aim improvement is possible or intended.

## Verdict for v1.3.2

**The v1.3.2 tree builds with 0 warnings and 0 errors and passes 1245 tests.**
The full suite reported **1245 passed, 0 failed, 0 skipped** (96 engine, 31 CLI,
903 desktop, 135 research, 80 input), and `UAM.Cli --version` printed
`UAM v1.3.2`. This is a patch release: on Linux the Input page reads running
applications directly from `/proc`; the sidebar, Training History table and
UAM Lab session layout are tightened for the default window; muted and
input-label colours gain contrast in Graphite, Arctic, Obsidian and Aurora;
tutorial steps are renumbered; and notices point to the Input page for
transformation settings. There is no database schema or theme-file change.

### Published v1.3.2 artifacts

Release: <https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.3.2>
(tag `v1.3.2`, draft `false`, prerelease `false`, commit `e83fa39`).

| Asset | Bytes | SHA-256 | What it is |
| --- | --- | --- | --- |
| `UAM-1.3.2-win-x64.exe` | 54,165,656 | `cc57ca6bf3ce4280520ddcf6639956bf85258c4925477610547e831da3647ff6` | Windows 10/11 x64 single-file, self-contained (.NET 10 bundled, no `.pdb`) |
| `uam_1.3.2_amd64.deb` | 64,630,132 | `76106385438f79107d6706ed2f3372bce731bbe8504100b7ec92452b8ab64b3f` | Debian `amd64` package `uam` 1.3.2: `/opt/uam`, `/usr/bin/uam`, `/usr/bin/uam-cli`, desktop entry, icon, udev rule, licence, third-party notices and icon licence under `/usr/share/doc/uam` |
| `UAM-Cli-1.3.2-win-x64.zip` | 35,759,487 | `81ee1f5a83cc99361874ef355febae6547e914340de6efb0266658406f654ed3` | Windows CLI archive (`UAM.Cli.exe`) |
| `SHA256SUMS.txt` | 266 | `1f0abaa038ef5427c5335829457c4a44545de6b4ea08ce4511fe5d78166caa17` | Checksums for the three files above |
| `LICENSE`, `THIRD-PARTY-NOTICES.md` | 1,066 / 856 | see the release | Licence and third-party notices attached beside the binaries |

`dpkg-deb -I` reports `Version: 1.3.2`, `Architecture: amd64` and
`Installed-Size: 206936`. `release-provenance.json` names commit `e83fa39`,
.NET SDK 10.0.405 and the release workflow files.

### v1.3.2 verification

| Check | Result |
| --- | --- |
| Build | `dotnet build UAM.slnx -c Release`: **0 warnings, 0 errors** |
| Tests | `dotnet test UAM.slnx -c Release --no-build --filter "Category!=Performance"`: **1245 passed, 0 failed, 0 skipped** (96 engine, 31 CLI, 903 desktop, 135 research, 80 input) |
| Version | `UAM.Cli --version` → `UAM v1.3.2` |
| Main CI | `build` workflow on `e83fa39` (main and tag): passed |
| Release workflow | `release.yml` on the `v1.3.2` tag: package and Linux smoke, Windows executable smoke, and publish jobs all passed |
| Packaged app, Linux | `xvfb-run` `--self-test` on the extracted `.deb` and packaged `uam-cli --version`: passed |
| Packaged app, Windows | `UAM-1.3.2-win-x64.exe --self-test`: passed, exit code 0 |
| Downloads | `sha256sum -c SHA256SUMS.txt` → three `OK`; `UAM_REQUIRE_PROVENANCE=1 scripts/verify-release.sh` → artifact hashes match |
| README numbers | `scripts/update-readme-artifacts.sh`: "Updated README artifact block for v1.3.2 (52 MB, 62 MB)" |

## Verdict for v1.3.1

**The v1.3.1 tree builds with 0 warnings and 0 errors and passes 1245 tests.**
The full suite reported **1245 passed, 0 failed, 0 skipped** (96 engine, 31 CLI,
903 desktop, 135 research, 80 input), the desktop suite passed **904** tests in
a second unfiltered run, and `UAM.Cli --version` printed `UAM v1.3.1`. This is
a small patch release: in `glass-light` and `glass-dark`, the selected sidebar
row uses a 14 px rounded rectangle instead of a full 999 px pill, so the wide,
short highlight no longer looks like a lens. Status chips keep their full pill
shape, flat themes keep their 10 px radius, and there is no database schema or
theme-file change. No other UI or behaviour changed; the v1.3.0 Xvfb UI pass
still describes the app, and `LiquidGlassHeadlessTests` asserts the 14 px
navigation radius.

### Published v1.3.1 artifacts

Release: <https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.3.1>
(tag `v1.3.1`, draft `false`, prerelease `false`, commit `738964d`).

| Asset | Bytes | SHA-256 | What it is |
| --- | --- | --- | --- |
| `UAM-1.3.1-win-x64.exe` | 54,161,552 | `b29ffb53df971bb6416213fa88addc75db8646a5caba84d1de7a09f2a3b150fd` | Windows 10/11 x64 single-file, self-contained (.NET 10 bundled, no `.pdb`) |
| `uam_1.3.1_amd64.deb` | 64,619,988 | `6898fab60987828c92637837872423025f7f4d43cbba9f415a41628d491f37c7` | Debian `amd64` package `uam` 1.3.1: `/opt/uam`, `/usr/bin/uam`, `/usr/bin/uam-cli`, desktop entry, icon, udev rule, licence, third-party notices and icon licence under `/usr/share/doc/uam` |
| `UAM-Cli-1.3.1-win-x64.zip` | 35,759,408 | `2e148fc05a165957bfa52b0c642a40ab91defd156f66b47374b195d9aac6ad4e` | Windows CLI archive (`UAM.Cli.exe`) |
| `SHA256SUMS.txt` | 266 | `6d78de4ebbc974b67349c1fdea6041b192d985c00f32d0be97ee0b467980456a` | Checksums for the three files above |
| `LICENSE`, `THIRD-PARTY-NOTICES.md` | 1,066 / 856 | see the release | Licence and third-party notices attached beside the binaries |

`dpkg-deb -I` reports `Version: 1.3.1`, `Architecture: amd64` and
`Installed-Size: 206932`. `release-provenance.json` names commit `738964d`,
.NET SDK 10.0.405 and the release workflow files.

### v1.3.1 verification

| Check | Result |
| --- | --- |
| Build | `dotnet build UAM.slnx -c Release`: **0 warnings, 0 errors** |
| Tests | `dotnet test UAM.slnx -c Release --no-build --filter "Category!=Performance"`: **1245 passed, 0 failed, 0 skipped** (96 engine, 31 CLI, 903 desktop, 135 research, 80 input); desktop suite run again: 904 passed |
| Version | `UAM.Cli --version` → `UAM v1.3.1` |
| Main CI | `build` workflow on `738964d` (main and tag): passed |
| Release workflow | `release.yml` on the `v1.3.1` tag: package and Linux smoke, Windows executable smoke, and publish jobs all passed |
| Packaged app, Linux | `xvfb-run` `--self-test` on the extracted `.deb` and packaged `uam-cli --version`: passed |
| Packaged app, Windows | `UAM-1.3.1-win-x64.exe --self-test`: passed, exit code 0 |
| Downloads | `sha256sum -c SHA256SUMS.txt` → three `OK`; `UAM_REQUIRE_PROVENANCE=1 scripts/verify-release.sh` → artifact hashes match |
| README numbers | `scripts/update-readme-artifacts.sh`: "Updated README artifact block for v1.3.1 (52 MB, 62 MB)" |

## Verdict for v1.3.0

**The v1.3.0 tree builds with 0 warnings and 0 errors and passes 1245 tests.**
The full suite reported **1245 passed, 0 failed, 0 skipped** (96 engine, 31 CLI,
903 desktop, 135 research, 80 input), and `UAM.Cli --version` printed
`UAM v1.3.0`. This is a minor release: it adds theme-tinted icons from the
MIT-licensed Infinity-Gen-Icons pack, the opt-in Liquid Glass themes with
effect switches, the 43-line assistant with post-run game comments and
like-for-like capture comparisons, and the licence/notices view in Settings.
There is no database schema change.

The UI was checked under Xvfb with a seeded database (150 sessions, 400
observations). Training History, Aim Analysis and Settings were viewed in
`glass-dark`, `glass-light` and Graphite at 1240×800; Training History and Aim
Analysis were also viewed at the 980×640 minimum window size in `glass-dark`,
and the Dashboard was viewed at 150% scale (`AVALONIA_GLOBAL_SCALE_FACTOR=1.5`)
in `glass-dark`. Sidebar icons and labels stayed visible, History tables and
Analysis sector tiles stayed flat, and the Settings **Licence and third-party
notices** card expanded to show the embedded MIT licence text.

What is **not** verified: the Windows `.exe` and CLI zip at runtime, the native
Windows hook, X11/Windows overlay and audio paths, an install of 1.3.0 over
1.2.9, and keyboard focus rings by eye (the accessibility headless tests cover
the focus order and names). At 980 px width the Training History table headers
crowd together; that table layout is unchanged since v1.2.9.

### Published v1.3.0 artifacts

Release: <https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.3.0>
(tag `v1.3.0`, draft `false`, prerelease `false`, commit `6f38c9f`).

| Asset | Bytes | SHA-256 | What it is |
| --- | --- | --- | --- |
| `UAM-1.3.0-win-x64.exe` | 54,161,535 | `fd2751f82658dd666a5fdf4fabefbebbc4bbfdf70327fd1549f07a63c324fe70` | Windows 10/11 x64 single-file, self-contained (.NET 10 bundled, no `.pdb`) |
| `uam_1.3.0_amd64.deb` | 64,626,908 | `50bf9d13cb9c88f4640b74d022185b8e236b6543453a7a8715eba46588cf1749` | Debian `amd64` package `uam` 1.3.0: `/opt/uam`, `/usr/bin/uam`, `/usr/bin/uam-cli`, desktop entry, icon, udev rule, licence, third-party notices and icon licence under `/usr/share/doc/uam` |
| `UAM-Cli-1.3.0-win-x64.zip` | 35,759,430 | `8bdc5a0c83f0790291a208fa348641bef7efdeeabd1a83eb847b85f5540efa66` | Windows CLI archive (`UAM.Cli.exe`) |
| `SHA256SUMS.txt` | 266 | `015a932cae56d86c505125289b0038e11a8e6cce248b16adafe9ec0fa7d62ddf` | Checksums for the three files above |
| `LICENSE`, `THIRD-PARTY-NOTICES.md` | 1,066 / 856 | see the release | Licence and third-party notices attached beside the binaries |

`dpkg-deb -I` reports `Version: 1.3.0`, `Architecture: amd64` and
`Installed-Size: 206932`. `release-provenance.json` names commit `6f38c9f`,
.NET SDK 10.0.405 and the release workflow files.

### v1.3.0 verification

| Check | Result |
| --- | --- |
| Build | `dotnet build UAM.slnx -c Release`: **0 warnings, 0 errors** |
| Tests | `dotnet test UAM.slnx -c Release --no-build --filter "Category!=Performance"`: **1245 passed, 0 failed, 0 skipped** (96 engine, 31 CLI, 903 desktop, 135 research, 80 input); desktop suite run twice more with 904 passed each time without the filter |
| Version | `UAM.Cli --version` → `UAM v1.3.0` |
| Main CI | `build` workflow on `6f38c9f`: Ubuntu build/test, Windows build/test and performance harness all passed |
| Release workflow | `release.yml` on the `v1.3.0` tag: package and Linux smoke, Windows executable smoke, and publish jobs all passed |
| Packaged app, Linux | `xvfb-run` `--self-test` on the extracted `.deb`: passed; packaged `uam-cli` printed its version |
| Packaged app, Windows | `Start-Process -Wait` `UAM-1.3.0-win-x64.exe --self-test`: passed, exit code 0 |
| Downloads | `sha256sum -c SHA256SUMS.txt` → three `OK`; `scripts/verify-release.sh artifacts` → artifact hashes match |
| README numbers | `scripts/update-readme-artifacts.sh`: "Updated README artifact block for v1.3.0 (52 MB, 62 MB)" |
| UI pass | Under Xvfb with seeded data: History, Analysis and Settings in `glass-dark`, `glass-light` and Graphite; minimum 980×640 size; 150% scale; notices card expanded |

## Verdict

**v1.2.2 is tagged, both desktop binaries are published, and no release gate
stays open for the next build.** A self-contained Windows x64 `.exe` and
a Debian `amd64` `.deb` are attached to the
[v1.2.2 release](https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.2.2),
built from the tag and checksum-matched after download. v1.2.2 is a small
follow-up to v1.2.1: it ships the MIT licence and the theme-editor save fix, and
no engine, data or profile behaviour changed. The full UI pass for this line of
work was done for v1.2.1 under Xvfb; for v1.2.2 the binary from the published
`.deb` was started and the theme save was driven again, so the packaged build is
the one that was seen working.

The migration gate (G3) closed on 2026-12-13, after the release. The app now
copies the database before a build with a different version opens it, Settings
can export a copy to any path and restore one while keeping the file it
replaces, and the additive-upgrade contract is written down in
[`docs/architecture.md`](architecture.md) under *Data compatibility contract*.
The published v1.2.2 files were built before that change and do not contain it;
the next build does. What remains unchecked is process, not code: the CI run for
the tagged tree was not watched (G5), so the local build and test run recorded
below is the check.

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

## Verdict for v1.2.5

**The v1.2.5 tree builds, passes 981 tests, and both packaged binaries run
their own `--self-test`.** The `Release` build reported **0 warnings and 0
errors** and the full suite reported **981 passed, 0 failed, 0 skipped**
(89 engine, 27 CLI, 660 desktop, 135 research, 70 input). Both artifacts were
built by `.github/workflows/release.yml` from the `v1.2.5` tag: a Windows x64
single-file `.exe` of 53,795,195 bytes and a Debian `amd64` `.deb` of 35,887,376
bytes, with `SHA256SUMS.txt` beside them. The files downloaded again from the
release pass `sha256sum -c`.

This release makes the packaged app check itself. The workflow now runs
`--self-test` on the extracted `.deb` under Xvfb and on the packaged `.exe` on a
Windows runner, and publishes only if both pass. Both did: each printed every
page check and `UAM self-test passed.`, and the Windows run reported exit code
0. The first tag push failed the Windows step because PowerShell does not wait
for a GUI process started with `&`, so it read an empty exit code while the app
was still running; the step now uses `Start-Process -Wait`, and the tag was
re-pushed before anything was published.

v1.2.5 also changes the data and page paths: every write runs in one
transaction that bumps an explicit write revision, the cache fingerprint
includes that revision, and a busy or locked database is retried and then
reported with a clear message. Page reads run on worker threads with the
cached results reused until the database changes.

What is **not** verified: the Windows UI beyond the self-test output, the Linux
transformation against real evdev devices, and an install of 1.2.5 over an
earlier package. Both binaries remain unsigned and there is no auto-update.

## Published v1.2.5 artifacts

Release: <https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v1.2.5>
(tag `v1.2.5`, draft `false`, prerelease `false`).

| Asset | Bytes | SHA-256 | What it is |
| --- | --- | --- | --- |
| `UAM-1.2.5-win-x64.exe` | 53,795,195 | `b57dfff33dfee8c1a84936cfccc78ac9b7b27713648977deb028c7351cd452e2` | Windows 10/11 x64 single-file, self-contained (.NET 10 bundled, no `.pdb`) |
| `uam_1.2.5_amd64.deb` | 35,887,376 | `945dbb86d502283d0e0b10c8e49447f6d6a6f6d203c7cb748842ac87dbfd4999` | Debian `amd64` package `uam` 1.2.5: `/opt/uam`, `/usr/bin/uam`, desktop entry, icon, udev rule, MIT licence as `/usr/share/doc/uam/copyright` |
| `SHA256SUMS.txt` | 174 | see the release | Checksums for the two files above |

`dpkg-deb -I` reports `Version: 1.2.5`, `Architecture: amd64` and
`Installed-Size: 115756`.

### v1.2.5 verification

| Check | Result |
| --- | --- |
| Build | `dotnet build UAM.slnx -c Release`: **0 warnings, 0 errors** |
| Tests | `dotnet test UAM.slnx -c Release --no-build`: **981 passed, 0 failed, 0 skipped** (89 engine, 27 CLI, 660 desktop, 135 research, 70 input) |
| Packaging | `release.yml` on the `v1.2.5` tag: both files built, `sha256sum -c` on the downloaded files → both `OK` |
| Packaged app, Linux | `xvfb-run -a .../opt/uam/UAM.Desktop --self-test` on the extracted `.deb`: all seven pages, `UAM self-test passed.` |
| Packaged app, Windows | `Start-Process -Wait` on `UAM-1.2.5-win-x64.exe --self-test`: all seven pages, `UAM self-test passed.`, exit code 0 |
| README numbers | `scripts/update-readme-artifacts.sh`: "Updated README artifact block for v1.2.5 (51 MB, 34 MB)" |
| Concurrency | `ConcurrencyStressTests`: concurrent CLI import and read, retry after a held lock, and the busy message after a permanent lock |

## Verdict for v1.2.3

**The v1.2.3 tree builds, passes 961 tests and its packaged Linux binary runs.**
The `Release` build reported **0 warnings and 0 errors**. Both artifacts were
built from this tree by `scripts/package.sh`: a Windows x64 single-file `.exe`
of 53,761,603 bytes and a Debian `amd64` `.deb` of 35,836,664 bytes, with
`SHA256SUMS.txt` generated beside them. The UI was driven under Xvfb with
`xdotool` and screenshotted, and the packaged Linux binary from the extracted
`.deb` was started and reached its first-run tour.

The three feature areas of this release were seen working in that run:
the colour picker and theme save, the profile-mixing card and the import limits
(by test). What is **not** verified: the Windows `.exe` at runtime (no Windows
host here), the Linux transformation against real evdev devices, any file-picker
dialog (the headless session has no desktop portal, so Export JSON and Import
JSON did not open a dialog), and the `.github/workflows/release.yml` run (it was
not triggered or watched from here). Both binaries remain unsigned and there is
no auto-update.

## Verdict for v1.2.4

**The v1.2.4 tree builds, passes 968 tests and its packaged Linux binary runs.**
The `Release` build reported **0 warnings and 0 errors**. Both artifacts were
built by the release workflow from the `v1.2.4` tag: a Windows x64 single-file
`.exe` of 53,777,736 bytes and a Debian `amd64` `.deb` of 35,872,944 bytes, with
`SHA256SUMS.txt` generated beside them. The same script run here produced files
with the same behaviour but different bytes, so the tables below record the
published files, not the local ones. The Linux binary from the extracted
`.deb` was started under Xvfb at 1280×800 with a fresh `UAM_DATA_DIR`, and it
showed the dashboard and the seven-step first-run tour.

v1.2.4 changes the data layer and the optimizer input, not the UI. A new file is
created by `MigrateAsync`, an old file is repaired and stamped at the baseline,
and a file from a newer build is refused. The optimizer now blends against a
prior built from the player's other games only. The tests cover all four paths;
the packaged run above shows the app still starts with the new schema code.

What is **not** verified: the Windows `.exe` at runtime (no Windows host here),
the Linux transformation against real evdev devices, and the
`.github/workflows/release.yml` run, which starts when the `v1.2.4` tag is
pushed. Both binaries remain unsigned and there is no auto-update.

## Published v1.2.4 artifacts

| Asset | Bytes | SHA-256 | What it is |
| --- | --- | --- | --- |
| `UAM-1.2.4-win-x64.exe` | 53,777,736 | `2fdb932ec5388c2d8bfb002fc0f4d695d9902ba137cf9dc1647b5704142ccdd7` | Windows 10/11 x64 single-file, self-contained (.NET 10 bundled, no `.pdb`) |
| `uam_1.2.4_amd64.deb` | 35,872,944 | `769c2849ea3ec7c378994a5bb9fb1102ffe815eb7188acc9f00abc96906ed6f6` | Debian `amd64` package `uam` 1.2.4: `/opt/uam`, `/usr/bin/uam`, desktop entry, icon, udev rule, MIT licence as `/usr/share/doc/uam/copyright` |
| `SHA256SUMS.txt` | 174 | see the release | Checksums for the two files above |

`dpkg-deb -I` reports `Version: 1.2.4`, `Architecture: amd64` and
`Installed-Size: 115712`.

### v1.2.4 verification

| Check | Result |
| --- | --- |
| Build | `dotnet build UAM.slnx -c Release`: **0 warnings, 0 errors** |
| Tests | `dotnet test UAM.slnx -c Release`: **968 passed, 0 failed, 0 skipped** (89 engine, 24 CLI, 650 desktop, 135 research, 70 input) |
| Packaging | `scripts/package.sh artifacts`: exit 0; the release run built the tag; `sha256sum -c` on the downloaded files → both `OK` |
| README numbers | `scripts/update-readme-artifacts.sh`: "Updated README artifact block for v1.2.4 (51 MB, 34 MB)" |
| Packaged app launches | The extracted `.deb` `opt/uam/UAM.Desktop` started under Xvfb and showed the Dashboard with the first-run tour |
| Migrations | `DatabaseMigrationTests`: a new file is built by the baseline, a pre-migration file is adopted with its rows, old duplicate imports still collapse, a half-repaired file stops before the stamp, a newer file is refused |
| Leave-one-game prior | `LeaveOneGamePriorTests`: the prior excludes the selected game's rows, and a single game gives an empty prior |

## What changed in v1.2.3

| Area | Change |
| --- | --- |
| Theme editor | Hand-built `ColorPickerControl` (saturation/value square plus hue strip, both draggable) in the colour-field flyout. The square and strip now have transparent hit-test backgrounds; without them the pointer events never reached the control. Adds an input-label colour token, `.inputLabel` style and a WCAG contrast warning. |
| Theme transfer | `ThemeTransfer` writes and reads an `uam-theme` version 1 envelope. Export writes the draft; import loads it as an unsaved copy that needs **Save and apply**. Files over 64 KiB or with a bad palette are refused. |
| Profile mixing | `IProfileService.MixProfilesAsync` blends two approved profiles by weight into a new target game id. Gains, DPI and sensitivity are weighted, missing gains count as 1.0, and the result is stored as a manually edited approved profile. The target id must differ from both sources. |
| Import limits | `ImportService.MaxFileBytes` = 50 MiB and `MaxObservations` = 1,000,000 are enforced before parsing and storing. `ImportLimitExceededException` derives from `IOException` because `InvalidDataException` is sealed. |
| Linux uinput | The `UI_SET_*BIT` ioctls take a raw bit value, unlike the pointer-taking `EVIOCGRAB`. The old call passed a pointer and the kernel answered `EINVAL`, which surfaced as *Cannot describe the virtual mouse: Invalid argument (errno 22)*. |
| Data folder | `UamDataPaths` keeps a fresh install in `%LOCALAPPDATA%\UAM` or `~/.local/share/UAM`, honours `UAM_DATA_DIR`, and leaves an existing working-directory install in place when it holds a marker file or `imports/`. |
| Release automation | `.github/workflows/release.yml` packages on a tag or by hand and publishes the three assets. `scripts/update-readme-artifacts.sh` fills the README download block from the built files, so its sizes and checksums are generated, not typed. |
| Package icon | `packaging/linux/uam.png` is now a square 256×256 image. The previous file was not square and the desktop squashed it. |
| Safety and tests | Per-project `packages.lock.json` files pin the dependency graph. New architecture tests reject a network client reference, a missing lock file and any deletion call outside the state-file owners. |

## Published v1.2.3 artifacts

| Asset | Bytes | SHA-256 | What it is |
| --- | --- | --- | --- |
| `UAM-1.2.3-win-x64.exe` | 53,761,603 | `36f09ab676e94ac16355d270b53345b52715e006502f499d289d175d3d0dec08` | Windows 10/11 x64 single-file, self-contained (.NET 10 bundled, no `.pdb`) |
| `uam_1.2.3_amd64.deb` | 35,836,664 | `6fa1656d2b7efe2cd482c7bd200c442be1ae9b3b6660c008a17db96181f96aa3` | Debian `amd64` package `uam` 1.2.3: `/opt/uam`, `/usr/bin/uam`, desktop entry, square 256×256 icon, udev rule, MIT licence as `/usr/share/doc/uam/copyright` |
| `SHA256SUMS.txt` | 174 | see the release | Checksums for the two files above |

`dpkg-deb -I` reports `Version: 1.2.3`, `Architecture: amd64` and
`Installed-Size: 115644`. `dpkg-deb -x` gives a tree whose icon is 256×256 and
whose `/opt/uam` holds the udev rule and the app assemblies.

### v1.2.3 verification

| Check | Result |
| --- | --- |
| Build | `dotnet build UAM.slnx -c Release`: **0 warnings, 0 errors** |
| Tests | `dotnet test UAM.slnx -c Release --no-build`: **961 passed, 0 failed, 0 skipped** (89 engine, 24 CLI, 643 desktop, 135 research, 70 input) |
| Packaging | `scripts/package.sh artifacts`: exit 0; `sha256sum -c` → both files `OK` |
| README numbers | `scripts/update-readme-artifacts.sh`: "Updated README artifact block for v1.2.3 (51 MB, 34 MB)" |
| Packaged app launches | The extracted `.deb` `opt/uam/UAM.Desktop` started under Xvfb and showed the seven-step first-run tour |
| Colour picker | Settings → Appearance → Custom theme colours → accent swatch. Dragging in the square moved the marker and changed the hex field from `#5F5645` to a new value, and the hue strip changed the hue; the preview's *Primary action* button followed the new accent |
| Theme save | A custom input-label colour (`#0E7490`) was typed, **Save and apply** wrote `uam.themes.json` with the new token and repainted the field labels teal; a restart restored the palette as the selected theme |
| Contrast warning | With the teal label colour the editor showed "Low contrast (still allowed): Input labels on cards: 4.2:1 (needs 4.5:1); Input labels on background: 3.9:1 (needs 4.5:1)" |
| Profile mixing | Two profiles were approved through the UI (valorant, apex-legends), then Game Profiles mixed them 71% / 29% into `valorant-mixed`; the app reported the mix and the database row carries `IsManuallyEdited = 1` |
| Data folder | Settings showed `/tmp/opencode/uam-ui/uam.db` under `UAM_DATA_DIR`; **Back up database** wrote `uam-backup-20261214-192116.db` beside it |
| Linux transformation | Settings reported the input layer as *Ready (uinput available)* and *Not running*, so the uinput probe no longer fails with `EINVAL` |
| Packaged data folder | The packaged binary started from the extracted tree with a minimal environment, found no home directory and used its working-directory fallback (`<cwd>/UAM/uam.db`), which is the documented behaviour |

### v1.2.3, not verified

- The Windows `.exe` was cross-published on Linux and not run; no Windows host
  was available.
- No evdev device was read and no virtual mouse was created: the *Ready*
  status is the capability probe, not a transformation.
- The headless session has no desktop portal, so **Export JSON…** and
  **Import JSON…** did not open a file dialog. The envelope itself is covered by
  tests and by `docs/theming.md`.
- `.github/workflows/release.yml` was triggered by the tag push and then
  cancelled before it uploaded anything, so the published assets are the local
  `scripts/package.sh` build whose checksums the README names. The workflow's own
  package-and-publish run is therefore still unwatched.
- No accessibility audit tool was run. `AutomationProperties.Name` was added to
  the Settings transformation inputs, the profile mix controls, the theme name
  and dark checkbox, and the colour swatch, but a screen-reader pass was not
  made.
- Headless Avalonia UI tests were not added: the `Avalonia.Headless` package is
  not in the local NuGet cache and adding it needs a restore, which this
  offline pass avoided. The Xvfb run remains the UI check.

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

- The Windows `.exe` is **cross-published on Linux**. The maintainer ran it on a
  Windows machine before and after the v1.2.2 changes, and the tour and the theme
  save were part of that run. This review did not watch that run and holds no
  screenshot or log from it, so the entry is the maintainer's report, not a
  measurement recorded here.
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
| Migration strategy | `EnsureCreated` plus additive `CREATE TABLE IF NOT EXISTS`/column statements, covered by `VersionThreeDatabase_OpensAndReceivesAdditiveColumns` and `LegacyObservationsWithoutExclusionColumn_KeepOldRowsAndAdmitATag`. The contract is now written down in `docs/architecture.md` (*Data compatibility contract*): the supported range, the rule that a destructive change needs a migration, and no down-migration. `uam.db.version` records the last build that opened the file; a different version gets `uam-backup-before-<version>-<UTC>.db` before anything opens it, and Settings can export a chosen path and restore a file while keeping the one it replaces. Covered by the 13 tests in `DatabaseBackupTests`. No schema-version row and no formal EF migrations; a future destructive change still needs its own migration. | pass |
| Packaging | Two self-contained artifacts are built and published for v1.2.2 (see [Published v1.2.2 artifacts](#published-v122-artifacts)): a Windows x64 single-file `.exe` and a Debian `amd64` `.deb` with launcher, desktop entry, icon, the Linux input udev rule and the licence under `/usr/share/doc`. The two commands now live in `scripts/package.sh`, the Debian tree in `packaging/linux` (launcher, desktop entry, icon, control template) with the udev rule from `src/UAM.Input.Linux` and `LICENSE` as `copyright`, so a clone rebuilds the same layout. A rebuild from a later commit is not byte-identical to the published files, because the informational version and the resource version carry the commit. Still absent: code signing, an auto-update channel, any macOS artifact, any package for the CLI or research tools, and a CI job that runs the script. | note (partly closed) |
| Clean installation | Last verified on the pre-v1.0 tree: a fresh clone built and its committed tests passed (619/619) with no local state beyond the SDK. A fresh clone of the v1.2.1 tag was not re-run for this refresh. | pass (not re-run at v1.2.1) |
| Upgrade behaviour | An older database opens and receives additive columns (tested, see above), and the file is copied before a new version opens it (tested). Downgrade is unsupported: an older build reads only the columns it knows, and the stale `uam.db.version` value makes the next start of a new build take a fresh copy. The `uam.themes.json` and `uam.tutorial.json` files are optional: a missing file means default palette and first-run tour. | pass |
| Reproducible builds | `Deterministic=true` is set and a rebuild in a fresh clone produced a byte-identical `UAM.Core.dll`. Cross-machine reproducibility is **not** established: no lock file, no `ContinuousIntegrationBuild`/`PathMap`, no SourceLink, and no CI to compare digests. | should-fix |

## Release gates

Close these before tagging anything as a release. The `v1.2.1` tag and its two
binaries were published with **G3 and G4 still open**; v1.2.2 closed G4 in the
artifacts themselves, and G3 closed after that release, so the next tagged build
carries it. Only G5 rests on a run this review did not watch.

- **G1 — clean tree. CLOSED.** The tracked tree equals `211aa00`, so the README
  states 925 tests, the release notes state the same count and this review
  states the same artifacts.
- **G2 — one version, everywhere. CLOSED for `v1.2.2`.** `Directory.Build.props`
  holds `1.2.2`, both the `UAM.Cli` and the `UAM.Research` banner print it
  from the assembly through `UAM.Core.AppVersion`, the `.deb` metadata carries
  `Version: 1.2.2`, and the release notes have a `v1.2.2` section and the tag
  exists. Remaining cosmetic gap: `<InformationalVersion>` is not set by hand
  (it comes from the build), so a local build reads `1.2.2+<commit>`.
- **G3 — migration decision. CLOSED on 2026-12-13, after the v1.2.2 release.**
  The additive-upgrade contract is written down with its supported range in
  `docs/architecture.md`, a copy is written before a new version opens the
  database, and Settings exports and restores copies while keeping the file a
  restore replaces. The published v1.2.2 files predate this; the next build
  carries it.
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
   packaging and auto-update remain out of scope. G3 was still open when they
   were published; the next build also copies the database before an upgrade.
3. **Whether research tooling ships in the same artifact.** It is a separate
   executable with enforced architecture isolation, which makes splitting it a
   packaging decision rather than a code change.
4. **Licence. DECIDED: MIT.** `LICENSE` landed on 2026-12-13 and both v1.2.2
   artifacts ship under it (G4).
5. **Migration approach. DECIDED: documented additive contract, plus a backup
   before a new version opens the file and export/restore in Settings (G3).**
   Formal EF migrations are not adopted: a change that needs one must ship its own
   migration and a version bump, as the contract in `docs/architecture.md` says.

## What this review did not verify

- The desktop UI was driven here on Linux under Xvfb only. The maintainer ran the
  Windows `.exe` on Windows before and after these changes, but this review did
  not watch that run, so window management, the tray, the icon, the file picker
  dialog and DPI scaling have no evidence recorded in this document.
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
- (Data safety, 2026-12-13) Closed G3. `DatabaseMaintenanceService` now writes
  `uam-backup-before-<version>-<date>.db` on the first start of a build whose
  version differs from `uam.db.version`, can export a copy to a chosen path and
  restore one after an integrity and table check that keeps the replaced file,
  and Settings shows the upgrade copy beside *Export my data* and *Restore from
  a file*. The contract is written in `docs/architecture.md`, and
  `DatabaseBackupTests` adds 13 tests (938 total). The Linux build was run under
  Xvfb: the two buttons and the upgrade-copy line were on screen, but the file
  dialog did not open in that headless session (no desktop portal), so export and
  restore through the dialog were not driven there. The Windows `.exe` was run on
  Windows by the maintainer before and after these changes.
- (Packaging script, 2026-12-13) Moved the ad-hoc publish and `dpkg-deb`
  commands into `scripts/package.sh` and the Debian files into `packaging/linux`,
  and documented the script in the README. Its output has the same 272 entries,
  file modes, file sizes and control file as the published v1.2.2 `.deb`; the
  only differences are the group-write bit on its 16 directories (755 here, 775
  in the published file, which came from the ad-hoc run's umask) and the 12 UAM
  assemblies, whose informational version names the commit they were built from.

A tag and two binaries are published. G4 closed after the tag.
