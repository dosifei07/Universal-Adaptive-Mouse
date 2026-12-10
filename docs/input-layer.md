# Input layer

The input layer (`src/UAM.Input`) is a small, platform-neutral boundary between
a physical mouse adapter and UAM's research/adaptive consumers. The
platform-neutral project holds no OS hook, driver or virtual HID device. A
separate Windows project (`src/UAM.Input.Windows`) provides one opt-in
low-level mouse hook for input transformation, and only behind Experimental
Mode.

## Flow

```text
Physical mouse
      │
      ▼
Platform adapter (outside this build)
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
- Collection can be enabled and disabled by the user.
- Produces normalized observations and an aggregate telemetry snapshot.

### 2. Controlled calibration

- Run dedicated UAM Lab exercises.
- Compare physical mouse movement with target movement.
- Evaluate sensitivity settings.
- Produce controlled experimental observations.
- Never alter mouse behavior.

### 3. Input transformation (Windows only)

- Investigate optional sensitivity transformations.
- Requires an explicit user activation, recorded in the request.
- Requires a named application boundary; a transformation that applies
  everywhere is refused.
- Requires a loaded platform adapter and Experimental Mode; on any other
  platform the mode is refused rather than simulated.
- No silent or automatic input modification exists.

## Windows transformation adapter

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
  Windows accepted it, and the Settings button works either way. The Settings
  page shows the boundary match (yes/no), the gain model, the replaced count and
  the panic state while a session runs.
- **Gain guardrail.** The Settings page and `UAM.Cli transform` treat a gain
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
- The Settings page offers the mode switch and `Load approved profile`, which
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

## Starting a session

- **Settings → Input transformation** is the in-app start and stop. It takes
  the boundary, both gains, and reports the adapter's own detail text; the
  status line shows the replaced and passed-through counts when the page
  reloads, and stopping unhooks immediately. Disabling Experimental Mode stops
  a running session in the same action.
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
  the hook, boundary matching and clean unhooking.

### Honest limits of the Windows adapter

- It is a **cursor-level** transformation. Games and applications that read the
  cursor or `WM_MOUSEMOVE` are transformed; a game reading raw device input
  through Raw Input or DirectInput keeps seeing the physical movement and is
  not transformed. UAM does not ship a virtual HID driver.
- It adds one hook round trip of latency, and the game's own pointer
  acceleration applies to the injected movement, so a gain is approximate, not
  a calibrated sensitivity.
- Anti-cheat software may detect injected movement. Test in an offline or
  single-player application first, and check the application's terms.
- The platform-neutral code has no test coverage of the hook itself; the hook
  runs only on Windows, and the decisions below it (policy, request validation,
  gains) are covered by the desktop and input test projects.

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

- A Linux or macOS low-level hook; only Windows has an adapter.
- A virtual mouse or HID driver.
- Any automatic activation of transformation.
- Any game-specific compatibility list beyond the declared application
  boundary.
- Any path from an input observation to an approved profile. That still
  requires analysis, a recommendation and explicit approval.
