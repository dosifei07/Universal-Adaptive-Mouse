# UAM Build Plans

**Status: implemented.** All three changes are built and tested: Crosshair
PNG export, the pre-recorded voice line bank, and the Input / Game Feedback /
Data & Backup pages with sidebar section headings. The sections below remain as
the agreed specification:

1. [Pre-recorded voice assistant lines](#1-pre-recorded-voice-assistant-lines)
2. [Crosshair PNG export](#2-crosshair-png-export)
3. [Menu and Settings reorganization](#3-menu-and-settings-reorganization)

Recommended order: **2 (smallest, independent) → 1 (self-contained) → 3
(largest refactor)**. Each change lands with its tests and docs before the
next starts. All three keep UAM local-only and offline, add no network client,
change no input behaviour, and leave the database schema untouched.

---

## 1. Pre-recorded voice assistant lines

### Goal

Stop loading the heavy Piper + RVC model when the user presses a speak button.
Use the model **once, offline** to record a built-in bank of fixed lines at
pitch `-4`, and have the app only validate and play the matching WAV.

### Current state

- `AssistantViewModel` calls `IAssistantVoiceService.SpeakAsync(text, folder)`.
- `AssistantVoiceService` starts the embedded `voice_worker.py` process, which
  loads Piper + RVC (`pitch_lvl=0`), synthesizes the text, converts it on the
  CPU, writes a temp WAV, plays it and deletes it. Every line pays process
  start-up, model load and synthesis cost.
- `AssistantMessages` builds dynamic sentences with counts, percentages,
  durations and game names, so lines cannot be pre-recorded as-is.

### Line bank specification

The complete inventory is in [`docs/assistant-voice-lines.md`](assistant-voice-lines.md):
**33 fixed lines** — 15 tips, 14 game comments, 4 compliments.

- Static text only: no numbers, percentages, durations, dates or game names.
  On-screen text and spoken text are always identical.
- Each line has an ID, kind, "applies when" condition and `<id>.wav` file.
- Game-comment branches are checked in order (inferred-rate capture, capture
  with pulls, capture with no pulls, transformation run, sessions without
  capture, no data); only the first matching branch enters the pool.
- Tips and compliments use every eligible line in documented order.
- Rotation is deterministic: `pool[turn % pool.Count]`, same context and turn
  give the same line.
- Honesty rules are unchanged: hitmarker figures are "an inferred proxy from
  audio and click timing, not game telemetry"; comments never claim an enemy
  was hit, that aim improved or that gains helped.

### Recording settings

- Piper base voice → RVC conversion on CPU with the user's `.pth` (and optional
  `.index`), offline (`HF_HUB_OFFLINE=1`, `TRANSFORMERS_OFFLINE=1`,
  `CUDA_VISIBLE_DEVICES=""`).
- **Pitch (`pitch_lvl`) = -4**, pitch algorithm `rmvpe`, index influence 0.66.
- Output: 48 kHz mono WAV, PCM 16-bit.
- Bank location: `<voiceFolder>/lines/<id>.wav` plus `bank.json` (bank version,
  pitch, sample rate, model name/SHA-256, generation time, per-line durations).
- Generated on the user's machine from their own voice model; **not shipped**
  in the installer.

### Planned changes

1. **Shared manifest** — embed a machine-readable manifest (ID, kind,
   condition/branch, text, file) as a `UAM.Desktop` resource so code, tests and
   the recorder read one source of truth. `docs/assistant-voice-lines.md` is
   the readable copy and must be updated with it.
2. **Offline recorder** — add a generator under `scripts/` (or a `--bank`
   mode of the existing worker) that reads the manifest, runs the existing
   Piper + RVC pipeline at `pitch_lvl=-4`, writes each `<id>.wav` and
   `bank.json`. The runtime app never starts this path.
3. **Selector rewrite** — replace the dynamic builders in `AssistantMessages`
   with a selector returning an `AssistantLine { Id, Kind, Text, File }` from
   the manifest using the existing `AssistantContext` conditions and turn
   counters. Retire the old count/percentage/duration/game-name templates.
4. **Playback-only runtime** — simplify `IAssistantVoiceService` /
   `AssistantVoiceService`:
   - `CheckStatus(folder)` validates `lines/bank.json` (version, pitch -4,
     every line has a readable WAV, IDs match the manifest).
   - `PlayLine(id, folder, cancellation)` plays `lines/<id>.wav` with the
     existing local player (`winmm PlaySound` on Windows; `pw-play`,
     `paplay`, `aplay` or `ffplay` on Linux). No Python process, no model
     load, no synthesis, no temp files.
   - Missing/outdated bank: the page shows the text with
     "Voice bank incomplete — missing …" and does not synthesize.
   - Keep stop playback support.
5. **Assistant page** — status becomes "Voice bank ready: N of 33 lines" or
   incomplete with missing IDs; add a short "how to generate the bank" note;
   remove first-line model-loading hints. `uam.assistant.json` stays
   compatible (still stores `enabled` and `voiceFolder`).
6. **Worker cleanup** — the embedded `voice_worker.py` is only needed by the
   recorder; move it out of the runtime assembly if the generator is a
   standalone script. No change to privacy statements other than describing
   the offline recording step.

### Tests

- Manifest validation: unique IDs, every ID has text and file, no digits or
  placeholder tokens, no game names, forbidden-claim scan (`enemy was hit`,
  `aim improved`, `gains helped`, `you hit `).
- Selection tests: each context/branch returns only applicable lines;
  deterministic rotation; displayed text equals manifest text; tips with no
  data, capture branches A–D, no-capture, no-data, all compliment paths.
- Bank validation: ready bank, wrong pitch/version, missing file, extra/missing
  ID.
- View-model tests with a fake voice service: plays by line ID, missing bank
  shows error and does not call synthesis, stop works, recent lines list still
  capped at five.
- Rewrite `AssistantTests` expectations that currently assert dynamic counts,
  percentages and game names.
- Recorder dry-run test over the manifest (no model load required).

### Docs and release notes

- Add `docs/assistant-voice-lines.md` (already drafted).
- Update the assistant sections of `docs/security.md` and
  `docs/architecture.md` (no Python at runtime; bank is local generated
  audio; no recording or network), `README.md` feature notes and
  `docs/release-notes.md`.

### Defaults taken

- Bank under `<voiceFolder>/lines/`, 48 kHz PCM16 WAV, three opener variants
  per capture/transformation branch as listed in the line document.
- Trade-off accepted: exact stats and game names are no longer read aloud.

---

## 2. Crosshair PNG export

### Goal

Let the user use the crosshair they designed in UAM inside a game through an
external overlay or crosshair tool, by exporting it as a transparent PNG.

**Overlay delivered after v1.2.8.** The Crosshair page now has an optional
full-screen, transparent, click-through crosshair overlay over the primary
screen on Windows and X11 Linux (off by default, centre with offsets, stops
when UAM quits). Follow-cursor mode is not included. Exclusive full-screen
games may cover the overlay, and anti-cheat software may detect overlays.

### Current state

- `CrosshairSettings` holds shape (cross, dot, circle, cross+dot), colour,
  outline colour, length, gap, thickness, dot size, outline thickness,
  opacity, offset X/Y, all clamped by `Normalize()`.
- `CrosshairRenderer` draws into any Avalonia `DrawingContext`; used by the
  Crosshair page preview (`CrosshairPreviewControl`) and the UAM Lab grid
  (`LabCanvasControl`).
- `CrosshairViewModel` edits and saves presets to `uam.crosshair.json`. Page
  copy states UAM draws the crosshair only inside UAM.

### Planned changes

1. **Exporter** — add `CrosshairImageExporter` in `UAM.Desktop`:
   - Renders the normalized settings via `CrosshairRenderer` into a
     `RenderTargetBitmap` with transparent background.
   - 1 crosshair unit = 1 output pixel; optional scale factor (default 1×,
     e.g. 2× option for HiDPI/external scaling).
   - Square canvas **centred on the crosshair origin**, large enough to hold
     the shape including outline thickness and `OffsetX`/`OffsetY`, plus a
     small transparent margin. Offsets are preserved so an external overlay
     that places the image at screen centre reproduces the user's offset.
   - Saves PNG (encoder from Avalonia/SkiaSharp already available).
   - Pure function from `CrosshairSettings` to pixel output so it is testable.
2. **Crosshair page** — add a card/controls next to the preview:
   - **"Export PNG…"** button with the platform save-file picker; default
     filename from the active preset name or `crosshair`; sanitize name.
   - Shows success (path) or error text through the view model, consistent
     with existing status handling.
   - Update copy: crosshair is shown in the preview and Lab grid and can be
     exported as a PNG for use with external overlay tools; UAM itself does
     not overlay games or change the OS pointer.
3. **No settings changes** — `uam.crosshair.json` format and presets are
   unchanged.

### Tests

- Exporter outputs a decodable PNG with transparent corners.
- Fill pixels appear at the expected arm positions for a cross and dot; outline
  pixels use the outline colour; opacity affects alpha.
- Offset moves the drawing; scale multiplies the canvas and drawing correctly;
  circle and cross+dot shapes render.
- `Normalize()` boundary values still export safely (extreme offsets, zero
  outline, 0% opacity).
- View-model command/status tests with a writer abstraction or temp path (picker
  itself behind a small injectable interface or tested at code-behind level).

### Docs

- Crosshair section in `README.md`, `docs/architecture.md` and
  `docs/security.md` (PNG export is local; no overlay, no screen capture, no
  input changes).

---

## 3. Menu and Settings reorganization

### Goal

Move non-app settings out of Settings into their own pages so Settings holds
app preferences only. Sidebar navigation grows from 10 to 13 pages, so it gets
small section headings.

### Target navigation

New `PageKey` entries: `Input`, `GameFeedback`, `Data`. `NavigationItem` gains
a `Section` (for example `Analyze`, `Practice`, `Input`, `App`) rendered as
small captions between items; sidebar keeps its `ScrollViewer`, compact rows
and selected highlight.

| Section | Page | Contents |
| --- | --- | --- |
| **Analyze** | Dashboard | unchanged |
| | Aim Analysis | unchanged |
| | Optimization | unchanged |
| | Game Profiles | unchanged |
| | Training History | unchanged |
| | Transformation runs | unchanged |
| **Practice** | Integrations | unchanged |
| | Crosshair | includes new PNG export |
| | Assistant | includes pre-recorded bank status |
| **Input** | **Input** | Input Operating Modes, Input transformation (boundary picker, search running apps/recent boundaries, gain mode, approved profile loader, start/stop/panic/resume, live hook status) |
| | **Game Feedback** | Game feedback (experimental): calibration controls, saved feedback profiles, per-run capture checkbox |
| **App** | **Data & Backup** | Local database path/status/counts, backup, export, restore, health & maintenance (PRAGMA check, WAL checkpoint, ANALYZE, VACUUM, optimize), data management (import history, exclusions, delete import/session, archive old data) |
| | **Settings** | Getting started (tour), Appearance (theme selector + custom colours), Window & system tray, Experimental Mode opt-in gate, Updates, Diagnostics, Identity |

Confirmed decisions:

- Page names: **Input**, **Game Feedback**, **Data & Backup**, **Settings**.
- **Data & Backup stays one page** (no separate storage/data-management split).
- **Experimental Mode stays in Settings** as the app-wide opt-in gate. Input
  and Game Feedback show a "turn on Experimental Mode in Settings" message
  with a link when the gate is off.

### Unchanged behaviour and state

- No database schema change; same preference files (`uam.*.json`), same
  restart/upgrade behaviour.
- Transformation safety semantics unchanged: lease exclusivity, panic hotkey,
  no transformation outside the opt-in, run summaries, game feedback capture
  rules.
- Quit, close-to-tray and transformation shutdown behave exactly as today.
- Theme changes still repaint without rebuilding the page hosting the theme
  editor (now Settings still hosts it).

### Planned changes

1. **Navigation** — extend `PageKey` and `NavigationCatalog` with the three
   pages and section labels; add section-header rendering in
   `MainWindow.axaml`; ensure `NavigateCommand` and selected state still work.
2. **Extract page files** — follow the existing `PageViewModelBase` /
   `PageKey` / `ViewLocator` convention:
   - `InputViewModel` + `Views/Pages/InputView.axaml` (+ code-behind)
   - `GameFeedbackViewModel` + `GameFeedbackView.axaml`
   - `DataViewModel` + `DataView.axaml`
   - Move the corresponding cards, bindings, commands, fields and scroll/focus
     handling out of `SettingsView.axaml(.cs)` and `SettingsViewModel.cs`.
   - Move data dialog code-behind (copy/open database folder, backup, restore)
     to `DataView.axaml.cs`; file pickers used by Game Feedback calibration
     stay with its view.
   - Register all three in `AppComposition.cs` with the services they already
     receive; remove unused constructor dependencies from `SettingsViewModel`.
3. **Shared transformation lifecycle (key risk)** — `SettingsViewModel`
   currently owns the transformation session and `App.axaml.cs` uses it for
   `StopTransformationAsync` on quit, `IsTransforming` and
   `KeepRunningInTray` in `ShouldStayInTray()`. Extract the session and
   lifecycle operations into a shared coordinator owned by `AppComposition`,
   injected into `InputViewModel` and consumed by `App.axaml.cs`
   (`ShouldStayInTray`, quit/exit cleanup, panic/restore). `KeepRunningInTray`
   remains a tray preference exposed to the app shell. This must be verified
   before any card removal.
4. **Cross-page navigation** — Input/GameFeedback → Settings link for the
   experimental gate; Game Feedback "open Lab" still requests
   `PageKey.Integrations`; any existing Settings references in
   `TutorialContent` and comments are updated to the new page names.
5. **Update tests** — split existing `SettingsViewModel` tests by feature:
   - `SettingsTransformationTests` → `InputViewModel`
   - `TransformationRunCaptureTests` game-feedback parts →
     `GameFeedbackViewModel`
   - `DatabaseBackupTests`, `DataManagementAndMaintenanceTests` →
     `DataViewModel`
   - `AccessibilityHeadlessTests`, `JourneyTests`, `MainViewModelTests`,
     `ThemeAndTutorialPreferencesTests` → new views/pages as needed
   - `ArchitectureTests.EverySectionIsBackedByAPageViewModel` must continue to
     pass (catalog count == page VM count); add catalog order/section tests
     and headless tests that open every new page and check key controls exist.
6. **Verification**
   - `dotnet test` (all projects), headless UI tests, `--self-test` on Linux
     and Windows packages.
   - Manual smoke: transformation start/stop/panic/quit, close-to-tray while
     transforming, lease conflict message, run-summary capture, game feedback
     calibration → Lab navigation and profile save/delete, backup/export/
     restore dialogs, database maintenance actions, theme editor stays open,
     Experimental Mode enable/disable and gate messages, tutorial replay.

### Docs and copy

- Update `docs/architecture.md` page list and composition notes,
  `docs/security.md` where it refers to Settings cards (experimental mode,
  local database, transformation opt-in, game feedback), `README.md` feature
  walkthrough and `TutorialContent` wording ("Settings → Getting started").
- Update `docs/next-release.md` only if it tracks these items.
