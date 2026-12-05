# Input layer

The input layer (`src/UAM.Input`) is a small, platform-neutral boundary between
a physical mouse adapter and UAM's research/adaptive consumers. It ships in the
stable release as a tested library and an explicit Settings section; **it ships
no OS hook, driver or virtual HID device**.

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

### 3. Input transformation (future research)

- Investigate optional sensitivity transformations.
- Requires an explicit user activation.
- Requires a named application boundary; a transformation that applies
  everywhere is refused.
- Requires a loaded platform adapter. None ships in this build, so the mode is
  refused rather than simulated.
- No silent or automatic input modification exists.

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

- A real Windows/Linux/macOS low-level hook.
- A virtual mouse or HID driver.
- Any automatic activation of transformation.
- Any game-specific compatibility list beyond the declared application
  boundary.
- Any path from an input observation to an approved profile. That still
  requires analysis, a recommendation and explicit approval.
