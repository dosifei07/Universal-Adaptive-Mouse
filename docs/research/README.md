# v0.4 study operations

The protocol lives in `v0.4-protocol.md` (revision 4, status **REGISTERED**,
tag `v0.4-registered`; the marker is `v0.4-registration.json`). This file
documents the operational commands that support it; it does not restate or
change any protocol rule. No registered study data has been collected yet.

## Provider authorization

Research commands are not a route around provider authorization. Each provider
has its own authorization record and independent scopes; see
[`../provider-authorization.md`](../provider-authorization.md). In particular:

- Aimlabs remains `Research` / `PermissionRequested` and has no granted scope
  by default. Its replay tooling writes research reports/documents for
  inspection only. The desktop Experimental Mode is a separate, explicit local
  opt-in for canonical Aimlabs data; a removable experimental module there can
  turn recorded replay outcomes and camera movement into canonical rows through
  the ordinary import path. It does not change the registry or make the CLI
  research document canonical.
- KovaaK's remains `NotEstablished`, which is neither a denial nor a request.
- Research collection, local storage, automated extraction, canonical import
  and redistribution are separate scopes. A grant for one does not grant
  another.
- Canonical training import requires a live `CanonicalTrainingImport` grant.
  Expired, revoked, missing or unknown authorization fails closed.
- Provider authorization is not participant consent. The v0.4 registration
  marker and per-session consent checks still apply independently.

## Session identity and the Lab canvas

- `droppedEchoes` and `exclusionReason` are part of each canonical document's
  content hash. Two otherwise equivalent sessions recorded before and after
  either field appears therefore have different import identities.
- The Lab canvas is fixed at 640×640 logical pixels. The protocol's pixel
  coordinates, target radius and boundaries are measured in that space; display
  scale only changes the recorded physical size.
- `droppedEchoes` sits in the capture payload and is counted per block. It is
  the number of recentre echoes dropped since the previous block's last
  completed trial: echoes before the next block is armed are flushed onto the
  finished block's last trial, and echoes after arming, including the
  block-start recentre echo, belong to the new block. Echoes after the final
  click are flushed onto the last block at session end.

## Registration marker

Every hash in the marker is the lower-case SHA-256 of the file's exact bytes.
The files it binds are stored with LF line endings (see `.gitattributes`), so
changing a file, including its line endings, after registration changes its
hash and makes the freeze or analysis refuse to run.

Freezing Lab gains requires the marker file:

```
docs/research/v0.4-registration.json
```

Format (see `v0.4-registration.example.json`):

```json
{
  "studyId": "uam-v0.4",
  "registeredAtUtc": "2026-12-01T00:00:00Z",
  "registrationCommit": "<commit that registers the protocol>",
  "protocolSha256": "<sha256 of docs/research/v0.4-protocol.md>",
  "thresholdsSha256": "<sha256 of the capture-gate thresholds file>",
  "analysisScriptSha256": "<sha256 of research/analysis/analyze.py>",
  "analysisConfigSha256": "<sha256 of research/analysis/config.example.json>",
  "fixturesSha256": {
    "research/analysis/fixtures/known_effect.json": "<sha256>"
  }
}
```

`registeredAtUtc` must carry an explicit UTC offset and every hash must be 64
hexadecimal characters. Without the marker, `LabGainFreezer` refuses to freeze.
With it, calibration rows dated before `registeredAtUtc` are excluded, the
marker's SHA-256 and registration instant are recorded in the frozen inputs,
and the protocol file beside the marker is re-hashed: any mismatch refuses the
freeze (protocol 14.10 and 16.1). The example file is not picked up; create
`v0.4-registration.json` only when registration actually happens. The
committed marker records the revision 4 registration; any later change goes
through the section 16 amendment log and needs a new marker version and
timestamp (protocol 16.1).

## Frozen and pilot gains

`LabGainFreezer.Freeze` writes its result with `LabGainFiles.SaveFrozen` to
`docs/research/v0.4-frozen-gains.json`. The file records the gain values, their
hash and the registration marker hash the freeze was computed under. The app
loads it at startup; an experimental session starts only while that recorded
marker hash still matches the marker on disk, and the refusal names the failing
check (no gain set, no marker, or a hash mismatch).

Before registration there is nothing to freeze against, so a pilot rehearsal may
use `LabGainFreezer.FreezePilot`, stored with `LabGainFiles.SavePilot` in
`docs/research/v0.4-pilot-gains.json`. Pilot gains are labelled
`pilot-unfrozen`, carry no marker hash and are a different file kind, so they can
never be loaded as study gains. Pilot mode is only reachable while no marker
exists; everything it records is tagged `isPilot` and study import refuses it
with `PilotDataImportException`.

## Freeze the gains

```bash
dotnet run --project src/UAM.Research -- \
  freeze-gains --kind frozen --db uam.db
```

Writes `docs/research/v0.4-frozen-gains.json` (or `--out <path>`) through the
audited freezer and prints the gains hash, the marker hash, the session ids that
entered the fit and the resolved output path. `--kind frozen` needs the
registration marker and refuses when it is missing, when the protocol hash no
longer matches it, or when the output file already exists: a freeze is one-time.
`--kind pilot` is refused once a marker exists and writes
`docs/research/v0.4-pilot-gains.json`, which is git-ignored because it belongs to
rehearsal only. `--db` has no default, so a pilot cannot silently read a study
database. Exit code 1 means a refusal or no eligible calibration sessions.

## Export research data

```bash
dotnet run --project src/UAM.Research -- \
  export-blocks --db uam.db --out research/export
```

Writes one canonical training document per block plus `block-metrics.csv`
(participant, session, block, condition, warm-up excluded, throughput,
movement time, hit rate, absolute error and per-sector bias). Blocks from a
session carrying an exclusion tag are kept in the database but omitted from
both the exported documents and the metrics. `analyze.py` also skips any
document whose `exclusionReason` is set.

## Validate Lab capture timing

```bash
dotnet run --project src/UAM.Research -- \
  validate-capture \
  --document research/export/session-block-2-Experimental-N.json \
  --nominal-hz 240 \
  --allow-unverified \
  --thresholds docs/research/capture-thresholds.example.json \
  --latency-ms 4.2 \
  --latency-method "external high-speed camera" \
  --out research/export/capture-validation.json
```

Without a registration marker the command refuses to run unless
`--allow-unverified` is passed, and the report then records `UNVERIFIED`.
With a marker, the thresholds hash must match before any report is written.

`--document` reads the timestamps the Lab stored in
`capture.trajectories[].points[][2]`; `--timestamps` instead reads one
millisecond timestamp per line. Exactly one source is required.

Thresholds come only from the `--thresholds` file
(`capture-thresholds.example.json` shows the keys). When a registration marker
exists (or `--marker` names one), the thresholds file's SHA-256 must match the
marker's `thresholdsSha256`; a mismatch aborts the run. The report records
`verified` or `UNVERIFIED`. Omit `--thresholds` and the report is explicitly
ungated: it reports measurements and makes no pass/fail claim.
`--latency-ms` requires `--latency-method`; the report always states the
measurement's limitation.

Exit codes: `0` passed or ungated, `2` a gate failed, `1` usage or input error.

## Offline analysis

See `research/analysis/README.md` for sections 8, 9 and 15, including the
synthetic fixtures with a known effect, zero effect and a failing negative
control.
