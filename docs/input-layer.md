# Input layer

The input layer (`src/UAM.Input`) is a small, platform-neutral boundary between
a physical mouse adapter and UAM's research/adaptive consumers. The
platform-neutral project holds no OS hook, driver or virtual HID device.
Separate platform projects provide opt-in transformation adapters: a low-level
mouse hook on Windows (`src/UAM.Input.Windows`) and an evdev/uinput device
adapter on Linux (`src/UAM.Input.Linux`), both only behind Experimental Mode.
The same projects also provide read-only passive monitoring sources. They
observe movement without blocking or changing it and need no Experimental
Mode.

## Flow

```text
Physical mouse
      │
      ▼
Platform source (read-only passive or transformation adapter)
      │  PhysicalMouseSample: UTC time, deltas, device metadata
      ▼
InputNormalizer
      │  pixels, Y-up convention, direction 0..360 CCW, px/s
      ▼
InputTelemetryProcessor
      │  velocity, smoothness, direction, path efficiency, consistency
      ▼
IInputObservationSink  ──►  research / adaptive consumer (future)
```

The input layer never references `UAM.AdaptiveEngine`, `UAM.Analytics`,
`UAM.Data`, `UAM.Application` or a UI framework. A consumer reads normalized
observations from the sink; the input layer cannot modify a player model or an
approved profile directly.

## The three operating modes

### 1. Passive monitoring (recommended first)

- Observe and record movement telemetry.
- Never alter mouse behavior.
- Collection can be enabled and disabled by the user on the Input page.
- Produces normalized observations and an aggregate telemetry snapshot.
- `IPassiveMouseSourceFactory` selects the read-only Windows hook or Linux
  evdev source; no Experimental Mode, boundary or transformation is needed,
  and nothing is written to the database.

### 2. Controlled calibration

- Run dedicated UAM Lab exercises.
- Compare physical mouse movement with target movement.
- Evaluate sensitivity settings.
- Produce controlled experimental observations.
- Never alter mouse behavior.

### 3. Input transformation (Windows and Linux)

- Investigate optional sensitivity transformations.
- Requires an explicit user activation, recorded in the request.
- Requires a named application boundary; a transformation that applies
  everywhere is refused.
- Requires a loaded platform adapter and Experimental Mode; on any other
  platform the mode is refused rather than simulated.
- No silent or automatic input modification exists.

## Transformation adapters

`UAM.Desktop` and `UAM.Cli` choose the adapter for the host: the Windows hook
on Windows, the evdev/uinput adapter on Linux, and an unavailable adapter with
an explicit reason everywhere else.

### Windows adapter

`UAM.Input.Windows` implements `IInputTransformationAdapter` with a low-level
mouse hook (`WH_MOUSE_LL`) on its own message-loop thread.

```text
physical WM_MOUSEMOVE
        │  MSLLHOOKSTRUCT.pt
        ▼
WindowsMouseTransformationSession
        ├── foreground process != boundary  → pass through untouched
        ├── injected by us                  → pass through untouched
        └── boundary matches                → swallow and SendInput
                                              (delta × gain, fractional
                                              remainder carried to the next
                                              event)
```

- Only `WH_MOUSE_LL` is installed, and only for the lifetime of a session;
  `DisposeAsync` unhooks it and stops the thread.
- Movement outside the boundary is never suppressed, and the last physical
  position is refreshed there so re-entering the boundary does not produce a
  jump. The cursor position and the sub-pixel remainder also reset whenever the
  foreground window changes.
- **Instant restore (panic).** `Panic()` passes physical movement through at
  1.0x in every direction without unhooking, so the pointer keeps moving and one
  press of `Resume()` brings the gains back. The Windows session also registers a
  global hotkey, `Ctrl+Shift+X`, on the hook thread; the session reports whether
  Windows accepted it, and the Input page button works either way. The Input
  page shows the boundary match (yes/no), the gain model, the replaced count and
  the panic state while a session runs.
- **Gain guardrail.** The Input page and `UAM.Cli transform` treat a gain
  above 2.0 or below 0.5 as a possible typo (11.0 for 1.10). The desktop page
  needs the "Use these gains anyway" tick; the CLI needs
  `--allow-extreme-gains`. A value above 10 or below 0.1 is clamped and said so
  before the hook starts.
- **Two gain models.** `Simple X/Y` applies one gain to the horizontal axis and
  one to the vertical axis. `8-Sector` applies one gain per 45° direction
  (0° right, counter-clockwise) and blends the two nearest sectors with a cosine
  curve, so the gain has no corner at a sector boundary and left can differ from
  right, or upper left from lower right. Both parts of a movement are scaled by
  the same gain, so the movement angle is unchanged.
- The sub-pixel remainder is kept per axis in both models: 1 px at 1.006x
  becomes 1 px and carries 0.006, so a small gain is not rounded to zero.
- The Input page offers the mode switch and `Load approved profile`, which
  copies the directional gains of an approved profile into the 8-sector model.
  Only an approved profile is readable there; a pending recommendation has no
  route to it. A sector the profile does not carry stays at 1.0.
- `UAM.Cli transform --sector-gains g0,g1,...,g7` runs the 8-sector model from
  a terminal, in the order right, upper right, up, upper left, left, lower
  left, down, lower right.
- If `SendInput` fails the physical event is passed through unscaled: the
  pointer still moves, and nothing is lost.
- Gains are validated to `0 < gain <= 10` in both models; a request whose
  every gain is `1.0` is refused because there is nothing to transform.
- The foreground process name is cached for 250 ms to keep the hook cheap at
  high polling rates.

### Linux adapter

`UAM.Input.Linux` implements `IInputTransformationAdapter` with evdev and
uinput. It opens each physical mouse under `/dev/input/event*`, grabs it with
`EVIOCGRAB`, and writes the scaled movement to a temporary virtual mouse named
`UAM Virtual Mouse`.

```text
physical evdev frame (REL_X/REL_Y + SYN_REPORT)
        │
        ▼
EvdevFrameBatcher
        ├── non-movement events (buttons, wheel) → passed through untouched
        └── movement → Δ × gain, fractional remainder carried to the next
                       frame, written to the uinput virtual mouse
```

- Because the virtual mouse is read through the same kernel interface as a
  physical device, libinput, X11, Wayland and Flatpak applications all see the
  transformed movement, including games that read raw device input. This is the
  main behavioural difference from the Windows cursor-level hook.
- Starting a session needs permission to read `/dev/input/event*` and write
  `/dev/uinput`. The project ships `99-uam-input.rules`; install it in
  `/etc/udev/rules.d/`, add the user to the `input` group, reload udev, then log
  out and back in. The adapter reports the exact missing step when either
  permission is absent.
- The boundary matches a process name, a full desktop app id (for example
  `org.vinegarhq.Sober`) or a process id. X11 reads `WM_CLASS` and the process
  id. Hyprland (`hyprctl`), Sway (`swaymsg`) and KDE Plasma (`kdotool`) expose
  the active window on Wayland.
- GNOME Shell and compositors with no foreground query cannot report the active
  window. In that case the adapter says so and treats the boundary as matched
  for every application; the status line calls this global mode.
- **Instant restore (panic).** `Panic()` keeps the grabs in place and passes
  physical movement through at 1.0x until `Resume()`. A session also watches
  physical keyboards for `Ctrl+Shift+X` without grabbing them, and registers
  SIGINT, SIGTERM and SIGHUP so a terminal stop releases the devices.
- `DisposeAsync` ends the reader thread, releases every grabbed device, removes
  the virtual mouse and unregisters the signal handlers. A crash or an
  unplugged device must not leave a grabbed mouse behind.
- Gains, gain models, the sub-pixel remainder, extreme-gain confirmation and
  the study/Lab lease are shared with the Windows path; only the OS boundary
  differs.

## Opt-in run capture

The input layer has a small aggregate collector behind
`ITransformationRunObserver` (`TransformationRunCapture.cs`). It is passed on
`InputTransformationRequest.RunObserver` only when the user ticked
`Save a private summary of this run` on the Input page before starting. With no
observer the Windows hook and Linux reader skip every call site: no extra
work, no allocation, no I/O and no stored row.

- The collector keeps fixed counters and arrays only: boundary matched and
  waiting time, match transitions, transformed and passed-through counts,
  panic/resume events, bypass time, injection failures, the global-mode probe
  flag and, for transformed movement only, eight 45° direction sectors and six
  coarse magnitude bands (`<1`, `1–4`, `5–15`, `16–50`, `51–150`, `>150` px).
- Per-event updates use interlocked counters only; state changes and
  finalization use a short lock. Motion outside the matched boundary, during
  panic bypass, or while waiting does not add a sector or magnitude sample.
- `Complete(status)` runs once on stop/quit/disable and returns a
  `TransformationRunSummary` with an explicit lifecycle status (`Completed`,
  `ExperimentalModeDisabled`, `ApplicationQuit`, `Interrupted`, `Truncated`,
  `CaptureFailed`). Panic/resume stays inside one run. A documented cap turns a
  normally stopped run into `Truncated` with `CapReached` and `IsPartial`.
- No raw deltas, coordinates, per-event timestamps, window titles, keystrokes
  or game outcomes are captured, and the collector never writes to disk. The
  coordinator saves the finalized summary through the application service and
  the Input page reports a failed save without stopping the transformation.

## Physical trigger capture for game feedback

The optional `IGameFeedbackTriggerObserver` (`GameFeedbackTriggerCapture.cs`)
is passed on `InputTransformationRequest.GameFeedbackObserver` only when the
user ticked the experimental per-run feedback checkbox with a validated
profile. It is separate from `RunObserver`: either can be present without the
other. The Windows hook and Linux evdev path forward boundary/panic state and
physical left-button press/release events to it; injected or synthetic button
events are ignored, and with no observer every call site is skipped. The
observer only updates aggregate counters from the in-memory detector and never
blocks, changes or fails the transformed input.

Calibration uses the separate `IPhysicalTriggerSource` (`PhysicalTriggerSource`
in `UAM.Input`, with platform implementations in `UAM.Input.Linux` and
`UAM.Input.Windows`) without starting a transformation. It reads the first
physical left button only so the user can label recorded trigger pulls as
hitmarkers or misses. On Linux it reads evdev without grabbing the device; on
Windows it uses a temporary low-level hook that lets every event pass through
and ignores injected buttons. It never injects input, changes movement or
writes raw audio.

## Starting a session

- **Input → Input transformation** is the in-app start and stop. It takes
  the boundary, both gains, and reports the adapter's own detail text; the
  status line shows the replaced and passed-through counts while the page is
  open, and stopping unhooks or releases the devices immediately.
  Disabling Experimental Mode in Settings stops a running session in the same action.
- `UAM.Cli transform --boundary <process> [--x-gain n] [--y-gain n]` runs the
  same session from a terminal, with `--seconds` for a bounded test. It prints
  the gain model and the panic hotkey, and `--allow-extreme-gains` is required
  for a value above 2.0 or below 0.5.
- **Diagnostic bundle.** Settings offers "Copy / export diagnostic bundle" and
  `UAM.Cli diagnostics [--out dir] [--redact]` writes the same text file. It
  holds the version, the OS and runtime, the settings state, the names of recent
  crash reports and the tail of the trace log. It never holds pointer samples,
  training rows or gains history. `--redact` (or the Settings tick) reduces the
  home folder and full paths to file names.
- [`windows-smoke-test.md`](windows-smoke-test.md) is the manual checklist for
  the Windows hook, boundary matching and clean unhooking. On Linux, check the
  same start/stop and boundary behaviour after installing the udev rule; the
  adapter's status line reports missing device permissions before a session can
  start.

### Honest limits of the adapters

- The Windows adapter is a **cursor-level** transformation. Games and
  applications that read the cursor or `WM_MOUSEMOVE` are transformed; a game
  reading raw device input through Raw Input or DirectInput keeps seeing the
  physical movement and is not transformed.
- The Linux adapter is a **device-level** transformation, but it needs access
  to `/dev/input` and `/dev/uinput` and grabs the physical mice for the life of
  the session. Another tool cannot read those devices at the same time, and a
  compositor that hides the active window makes the boundary global.
- Both adapters add latency, and the game's own pointer acceleration applies to
  the injected or virtual movement, so a gain is approximate, not a calibrated
  sensitivity.
- Anti-cheat software may detect injected or virtual movement. Test in an
  offline or single-player application first, and check the application's
  terms.
- The platform-neutral code has no test coverage of either OS adapter itself;
  the hooks and device plumbing run only on their own host, while the decisions
  below them (policy, request validation, gains) are covered by the desktop and
  input test projects.

`InputModePolicy` is the only decision point. It returns an explicit
`InputModeEvaluation` with the reason for refusal. A caller that ignores it still
cannot obtain modified movement, because `InputSessionRunner` asks the policy
before running.

## Coordinate and timing rules

- Timestamps must be explicit UTC or local time; an unspecified-kind timestamp
  is rejected.
- `ScreenDown` adapters are inverted so normalized direction is 0 = right,
  90 = up.
- The first sample has `DeltaSeconds = 0` and speed 0; no interval is invented.
- A non-positive interval yields speed 0 rather than infinity.
- Telemetry is derived only from normalized samples. It is not a claim about
  game sensitivity, FOV, hit rate or a validated aiming model.

## What is deliberately absent

- A macOS adapter; only Windows and Linux have one.
- A kernel driver or an always-on virtual device. A Linux session creates a
  uinput virtual mouse only while it runs and removes it on stop.
- Any automatic activation of transformation.
- Any game-specific compatibility list beyond the declared application
  boundary.
- Any path from an input observation to an approved profile. That still
  requires analysis, a recommendation and explicit approval.
