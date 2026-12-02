# Aimlabs replay research

Status: **research only**. Aimlabs remains `Research` /
`PermissionRequested` in the provider registry, so replay data is **not**
imported or stored. The tooling below decodes files the user already has and
writes reports or a best-effort canonical document for inspection.

## What the decoder accepts

It does not assume the file is a complete Avro container. It scans for the
packed float32 array shape observed in the replays:

```text
[zig-zag varint record count]
[float32][float32]...          count * stride values
[00 array terminator]
```

`stride` is the number of floats per logical record:

- `1` for a timeline or scalar series,
- `3` for a vec3 stream such as camera orientation or a target position.

The decoder then groups adjacent same-length `(time[], value[])` pairs and
classifies them:

- **camera**: the longest `(time[], vec3[])` pair;
- **target tracks**: the other `(time[], vec3[])` pairs, with broad camera-like
  ranges excluded;
- **scalar series**: `(time[], float[])` pairs such as running accuracy or
  score;
- **unknown ranges**: bytes not owned by any recognised array. They are
  reported rather than guessed at.

## Command

```bash
UAM.Research aimlabs-replay <replay.avro> \
  [--metadata <session.json>] \
  [--report <report.json>] \
  [--document <training-document.json>] \
  [--session <id>] [--scenario <name>] \
  [--start-utc <iso8601>] [--pixels-per-degree <n>] \
  [--no-track-fit]
```

- `--report` writes the full structural report: every detected array, every
  time/value pair, camera/target/scalar classification, scalar ranges, unknown
  byte ranges, movement samples, warnings, and the track-fit result.
- `--document` writes a canonical `TrainingDocument` from the recovered camera
  stream. It is provider `aimlabs` and capture method
  `aimlabs-replay-camera`. The document is written to disk but **not**
  imported, because the provider terms gate still refuses Aimlabs.
- `--metadata` reads the companion JSON and reports known session fields
  without merging statistics that have different definitions (for example
  `hitsTotal` and `bodyshots` are preserved separately).

## Track fit

Camera orientation is a time series of yaw/pitch/roll-like values. The fit
tests the hypothesis that the last sample of each target track is a kill or
end-of-track aim point:

1. take every target track's last position;
2. interpolate the camera yaw/pitch at that time;
3. try both yaw columns and both pitch signs;
4. search a coarse camera-position grid;
5. report median angular error and the fraction of tracks under 3° and 6°.

Read the result as the research notes describe:

- median under about 3° and most tracks within 6°: the target tracks and axis
  reading are consistent with the endpoint hypothesis;
- under about 10°: weak fit, one convention is probably wrong;
- over about 10°: the last target sample is probably not a kill/end aim point.

## What is recovered

Recovered today:

- packed array boundaries and element types;
- camera orientation samples and per-sample view rotation;
- direction of view movement and angular speed (degrees per second, **not**
  mouse pixels per second);
- candidate target tracks and scalar progress series;
- companion session statistics.

Not recovered yet:

- individual shot events and mouse buttons;
- hit/miss flags;
- target spawn/despawn events;
- the signed endpoint error needed by UAM's directional model;
- the relationship between the scalar progress series and the companion JSON
  totals.

The converted observations therefore set `signedErrorRatio` to `0`, `hit` to
`false`, and record in the document's capture payload that shot events, hit
flags and signed endpoint error are still undecoded. The speed field is a
provisional degrees-per-second-to-pixel bridge controlled by
`--pixels-per-degree` (default `1`); it is not a measured mouse speed until
FOV, resolution and DPI are known.

## Next experiments

1. Compare the scalar series minima with the companion JSON accuracy and score.
2. Find the record shape after the camera stream that contains shot/hit events.
3. Fit target positions into screen space once camera position, FOV and target
   size are known.
4. Only then derive `signedErrorRatio` and hit flags for canonical import.
5. Validate reconstructed movement against the Aimlabs replay viewer.
