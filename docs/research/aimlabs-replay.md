# Aimlabs replay research

Status: **experimental**. Aimlabs remains `Research` / `PermissionRequested`
in the provider registry, and its independent authorization record grants
**no** scope by default. The `UAM.Research aimlabs-replay` command decodes files
the user already has and writes reports or a research document. Turning a replay
into canonical training rows is a separate, removable experimental module that
runs only while **Experimental Mode** is enabled and the Aimlabs warning is
acknowledged. See [`../experimental-mode.md`](../experimental-mode.md).

## What the decoder accepts

Current Aimlabs replays are a single raw Avro record, not an Avro container.
The decoder reads the record against the schema the client uses:

| Schema | Layout |
| --- | --- |
| 2.0 | player, targets[], events[], stats, pauses, custom |
| 2.1 | player, players[], targets[], events[], stats, pauses, custom, rsPing |

Both are accepted. Key records:

- `KeyVector3 { key: float[], value: Vector3[] }` for position, rotation and
  scaling tracks;
- `TargetData { id, type, spawnTime, destroyTime, timeToLive, position,
  rotation, scaling, color, health, visible }`;
- `EventData { time, type, senderID, receiverID, customData }`;
- `StatsData { score, accuracy }`.

When the schema decode does not consume the file exactly, the decoder falls
back to the older structural scan (packed float32 arrays) and emits a warning.
The structural scan still cannot assign gameplay meaning, so its result is
reported as a research-only view.

### Event types

| Value | Event |
| --- | --- |
| 0 | `TASK_START` |
| 1 | `TASK_END` |
| 2 | `TARGET_KILL` |
| 3 | `TARGET_MISS` |
| 4 | `TARGET_OUT_OF_TIME` |
| 5 | `TARGET_SPAWN` |
| 6 | `ON_TARGET` |
| 7 | `OFF_TARGET` |
| 8 | `TARGET_HIT` |
| 9 | `TARGET_RESPAWN` |
| 10 | `TARGET_START_MOTION` |
| 11 | `TARGET_STOP_MOTION` |
| 12 | `SOUND_START` |
| 13 | `PLAYER_SHOT` |
| 14 | `TARGET_SHOT` |

`TARGET_KILL` appears twice per kill; count only events whose `receiverID` is a
known target id.

## How training trials are derived

The experimental module builds one trial per recorded **hit or miss outcome
event** (`TARGET_HIT` or `TARGET_MISS`), not per `PLAYER_SHOT`. Real replays
often contain only a handful of player-shot events (sometimes none) while the
outcome events are complete. Player-shot events are kept as a cross-check and a
warning is emitted when their count disagrees with the outcomes.

- **Hit** trials keep the decoded target id.
- **Miss** events carry no target id. The error is measured against the nearest
  target alive at the outcome time. If no target was alive (for example a shot
  fired just after one expired), it falls back to the nearest target that had
  already spawned. The trial source records which rule applied, so the
  attribution is visible rather than implied.
- **Tracking tasks** (for example Quaketrack, Strafeswitch, SmoothWrist) emit
  outcome events at roughly 100 Hz: each sample is a frame of on/off target
  contact, not a click. The trial count therefore tracks `shotsTotal` for those
  modes. Discrete tasks emit one outcome per shot.
- Outcomes are never invented. If the client omits an event, the trial list is
  simply shorter; the difference is reported.

### Target centre, size and angular radius

A target's decoded `position` is its pivot, not its visible centre. The
decoder reproduces the rule used by Aimlabs' own replay viewer:

```text
a = max(scaling.x, scaling.z)
capsule if type == 11 or scaling.y > 1.3 * a:
    halfHeight = scaling.y
    radius     = a / 2
sphere otherwise:
    radius     = max(scaling.x, scaling.y, scaling.z) / 2
    halfHeight = radius

centre.y = position.y + halfHeight
angularRadius = atan(max(radius, halfHeight) / distance)
```

The trial records the endpoint angle to that centre and the target's angular
radius. `hit` and `miss` still come from the decoded event; the radius is
reported so a reader can judge the geometry and is never used to overrule the
event.

### Movement features

Each trial also carries decoded camera-movement features:

- `directionDegrees`: direction of view movement, counter-clockwise from +X;
- `angularSpeedDegreesPerSecond`: view rotation speed, not mouse pixels;
- `signedEndpointErrorDegrees`: camera-to-target angle at the outcome, signed by
  the direction of camera motion (positive overshoot);
- `acquisitionTimeMs`: outcome time minus target spawn time;
- `initialAngularDistanceDegrees`: target angular distance at spawn.

Yaw and pitch are Euler degrees stored in `[0, 360)`. Both are interpolated
circularly and pitch is normalised to signed degrees; interpolating them
linearly produces spurious ~180° jumps when a value crosses the wrap.

## Command

```bash
UAM.Research aimlabs-replay <replay.avro> \
  [--metadata <session.json>] \
  [--report <report.json>] \
  [--document <research-document.json>] \
  [--session <id>] [--scenario <name>] \
  [--start-utc <iso8601>] [--pixels-per-degree <n>] \
  [--no-track-fit]
```

- `--report` writes the full report: decoded schema summary, every detected
  array, camera/target/scalar classification, decoded gameplay (when the
  schema decode succeeded), movement samples, derived trials, warnings and the
  track-fit result.
- `--document` writes an **Aimlabs research document**, not a canonical
  `TrainingDocument`. It is written to disk but **not** imported by the CLI.
- `--metadata` reads the companion JSON and reports known session fields
  without merging statistics that may use different definitions.

The experimental desktop module is the only path that writes canonical rows.
It reads the replay and companion JSON, converts the derived trials into
`TrainingObservation`s, and calls the normal `ImportService` validation,
provenance and idempotency path.

## Companion metadata

Statistics may be top-level, nested under `metadata.raw.performanceData`, or
expressed as named entries such as `{ "name": "Shots", "value": 5999 }`. The
reader handles direct properties, scalar wrappers and name/value arrays, and
preserves every source value separately. Missing metrics stay unavailable and
are never replaced with zero.

Known aliases include `shotsTotal`, `hitsTotal`, `missesTotal`, `targetsTotal`,
`accuracy`/`acctotal`, `kills`, `damage`, `timePerKill`, `bodyshots` and
`headshots`. The writer also reads `startedAt` (epoch milliseconds) as the
default session start when no explicit start is supplied.

If the source statistics disagree, both values are kept and a consistency
warning is emitted. The tooling does not reconcile them.

## Validation against real replays

The derivation was checked against 50 replay/manifest pairs on a real account:

- schema decode succeeded for all 50;
- decoded hit counts matched the companion `hitsTotal` for every replay except
  three that contain hit events naming target ids absent from `targets[]`
  (orphan hits). Those hits are skipped with a warning;
- trial counts matched hit + miss events; the remaining shortfall against
  `shotsTotal` was at most 20 in one replay and is attributed to outcome events
  the client did not record;
- with the visual-centre and angular-radius rule, recorded hits had a median
  endpoint error of about 0.6°, a 99th percentile of about 3.6° and a maximum of
  about 6.4°. Misses are unbounded by design: a shot into empty space can be far
  from every target.

## Track fit

The structural fallback still reports the target-endpoint/camera-position track
fit from the earlier research notes: take each target track's last position,
interpolate camera yaw/pitch, try the axis conventions and report median angular
error. A plausible fit (>75% of tracks within 6° and median under 3°) is
supporting evidence only; it does not prove camera selection.

## Removal

The Aimlabs behaviour is isolated in `src/UAM.AimlabsExperimental` plus a stable
seam in `UAM.Application`:

1. Change `AimlabsExperimentalComposition.Create` to return
   `new DisabledAimlabsExperimentalModule(storeFactory)`.
2. Remove the project reference and delete `src/UAM.AimlabsExperimental`.
3. Remove the Aimlabs command registration and the corresponding tests.

The training pipeline, `ImportService` and the desktop shell need no other
change.
