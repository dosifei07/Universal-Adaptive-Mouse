# Aimlabs replay research

Status: **research only**. Aimlabs remains `Research` /
`PermissionRequested` in the provider registry, and its independent
authorization record grants **no** scope by default. In particular, the
`CanonicalTrainingImport` scope is not granted, so replay data cannot enter
canonical training. This is separate from participant consent and from every
other provider's authorization. The tooling below decodes files the user
already has and writes reports or a research document for inspection.

The v1.0 stable release adds an explicit local **Experimental Mode** in
Settings. While enabled and acknowledged, it admits a canonical Aimlabs
document through `ImportService`; it does **not** turn this replay research
document into a canonical one, because shot events, hit flags and signed
endpoint error are still undecoded. See
[`../experimental-mode.md`](../experimental-mode.md).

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
- **scalar series**: `(time[], float[])` pairs of unknown meaning;
- **unknown ranges**: bytes not owned by any recognised array. They are
  reported rather than guessed at.

The camera rule is still a heuristic. The report records every competing
`(time[], vec3[])` candidate, the winner, and why it won, and always keeps a
warning that the identity has not been independently validated. When two
candidates have the same length, the fallback order (earliest time offset) is
used and reported. Inspection of the observed replay found no additional
structural marker (value ranges, monotonicity or column count) that reliably
separated camera orientation from target tracks, so length remains the
fallback rather than a proof of identity.

Scalar series are reported as *unidentified*. Their packed-array layout and
time arrays are described, but no gameplay meaning is assigned from their
numeric ranges. In the observed real replay the two series have ranges
`8-3598` (integer-valued) and `0.1429-0.8000`; neither is proven to be score,
accuracy, progress or anything else.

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

- `--report` writes the full structural report: every detected array, every
  time/value pair, camera/target/scalar classification, camera selection
  diagnostics, scalar ranges, unknown byte ranges, movement samples, warnings,
  and the track-fit result.
- `--document` writes an **Aimlabs research document**, not a canonical
  `TrainingDocument`. It is provider `aimlabs` with capture method
  `aimlabs-replay-camera`. It is written to disk but **not** imported: it is
  research data, not a canonical `TrainingDocument`. Experimental Mode can
  admit a canonical Aimlabs document, but it does not make this research
  document canonical because outcomes and signed error remain undecoded.
- `--metadata` reads the companion JSON and reports known session fields
  without merging statistics that may have different definitions.

## Companion metadata

Statistics may be top-level, nested under `metadata.raw.performanceData`, or
expressed as named entries such as:

```json
{ "name": "Shots", "value": 5999 }
```

The reader handles direct properties, scalar wrappers (`{"value": 5999}`) and
name/value arrays. It preserves all source values separately. Missing metrics
stay unavailable (`null` / `?`) and are never replaced with zero.

Known metrics are `shots`, `hits`, `misses`, `accuracy`, `kills`, `targets`,
`damage`, `timePerKill`, `bodyshots` and `headshots`. The CLI reports `?` for
any metric the companion file does not provide.

If the source statistics disagree, both values are kept and a consistency
warning is emitted. For example, a real replay reports `hits = 1480`,
`bodyshots = 1487` and `headshots = 0`. The tooling does not reconcile those
numbers: the fields may use different definitions, so the apparent
inconsistency is documented instead of silently corrected.

## Movement observations

Each movement sample is a decoded camera-stream delta, not a verified gameplay
trial. A sample records:

- `sampleIndex`: ordinal within the decoded movement list;
- `replayTimeSeconds`: seconds from task/replay start;
- optional `timestampUtc`: present **only** when the caller supplies
  `--start-utc`;
- `deltaSeconds`, yaw/pitch deltas, direction and angular speed;
- a provisional degrees-to-pixels speed bridge;
- movement classification (`microCorrection`, `tracking`, or `flick`).

The replay decoder does not recover shot events. Therefore a research
observation leaves `hit`, `signedErrorRatio` and `trialIndex` as `null` and
states `outcomeStatus: "unknown"` / `signedErrorStatus: "unavailable"`.
Unknown outcomes are never written as `hit = false`, and unavailable signed
error is never written as `0`. `trialIndex` is null because the samples have no
established gameplay-trial identity; `sampleIndex` does not claim to be one.

Wall-clock time is also not invented. Without `--start-utc` the document has no
`sessionStartUtc`; it carries replay-relative time only. With `--start-utc`,
that explicit start is recorded and per-sample UTC timestamps derive from it.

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

A plausible fit does not prove the camera selection or the endpoint
hypothesis; it is supporting evidence only.

## What is recovered

Recovered today:

- packed array boundaries and element types;
- camera orientation samples and per-sample view rotation;
- direction of view movement and angular speed (degrees per second, **not**
  mouse pixels per second);
- candidate target tracks and camera-selection diagnostics;
- candidate scalar series, explicitly unidentified;
- companion session statistics, including nested performance data;
- unknown byte ranges with offsets and lengths.

Not recovered yet:

- individual shot events and mouse buttons;
- hit/miss flags;
- target spawn/despawn events;
- the signed endpoint error needed by UAM's directional model;
- gameplay-trial identity;
- the meaning of the scalar progress series and their relationship to the
  companion JSON totals;
- the meaning of the 73,308 unmapped bytes in 122 ranges in the observed
  replay.

## Next experiments

1. Compare scalar-series shapes with companion JSON totals, but only as
   hypothesis generation; do not label them until evidence is conclusive.
2. Find the record shape after the camera stream that contains shot/hit events.
3. Fit target positions into screen space once camera position, FOV and target
   size are known.
4. Only then derive signed error, hit flags and trial identity for any future
   canonical import.
5. Validate reconstructed movement against the Aimlabs replay viewer.
