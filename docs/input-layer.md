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
  jump.
- If `SendInput` fails the physical event is passed through unscaled: the
  pointer still moves, and nothing is lost.
- Gains are per axis, validated to `0 < gain <= 10`, and both `1.0` is refused
  because there is nothing to transform.
- The foreground process name is cached for 250 ms to keep the hook cheap at
  high polling rates.

## Starting a session

- **Settings → Input transformation** is the in-app start and stop. It takes
  the boundary, both gains, and reports the adapter's own detail text; the
  status line shows the replaced and passed-through counts when the page
  reloads, and stopping unhooks immediately. Disabling Experimental Mode stops
  a running session in the same action.
- `UAM.Cli transform --boundary <process> [--x-gain n] [--y-gain n]` runs the
  same session from a terminal, with `--seconds` for a bounded test.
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
