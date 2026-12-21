# Game feedback capture (experimental design draft)

Status: **experimental implementation**. The separately gated feature is
implemented on the **Game Feedback** page under **Game feedback (experimental)** and the
per-run **Capture inferred feedback for this run** checkbox. Capture prefers
per-process audio: Windows process-tree loopback (`VAD\\Process_Loopback` on
Windows 10 build 20348 and later) and Linux per-application PipeWire streams
(`pw-dump` matches the target process tree and `pw-record --target` records that
stream). The system-wide loopback or default-output monitor source is only an
explicitly acknowledged fallback. Calibration records physical trigger pulls,
keeps only derived feature frames from each click window in memory, and lets
the user label finished pulls in batches as hitmarker or non-hitmarker pulls;
the validation gate counts labelled trigger pulls. The inferred feedback
record is separate from the Transformation runs summary and never feeds profile
adjustment; the Transformation runs detail only displays the descriptive record.

## Decision summary

- **What it could measure:** trigger pulls, trigger pulls with at least one
  detected hitmarker, inferred hit rate, and capture-quality counters.
- **How:** pair mouse-button events with a locally calibrated hitmarker sound
  detected from the game's audio output.
- **What it cannot measure:** true game outcomes, aim error, target distance,
  damage, kills, score, 3D sensitivity or whether a gain setting helped.
- **What it must not do:** run always-on, store raw audio, capture system audio
  silently, use the network, read game memory, inject into a game, capture the
  screen, or affect analysis, optimization or profile approval.
- **What it must never claim:** that a detected sound proves an enemy was hit,
  that a hit-rate change proves the gains worked, or that one run is evidence
  for changing a profile.

This is an **inferred hit-confirmation proxy**, not game telemetry.

## Why the proxy is limited

A click is a trigger pull, not necessarily one shot. Automatic fire, burst
weapons, shotguns and multi-pellet weapons break the one-click/one-shot model.
One trigger pull can also produce several hitmarker sounds. The honest unit is
therefore:

> trigger pulls with at least one detected hit confirmation / trigger pulls

The detector also depends on the game:

- the hitmarker may be audible, visual-only, mutable or changed by an update;
- other sounds can look like a hitmarker;
- audio latency and device changes affect pairing;
- exclusive fullscreen or a platform audio stack may prevent capture;
- the sound may confirm damage, not a kill, and may occur for abilities or
  objects rather than an enemy;
- a game's terms or anti-cheat policy may forbid this kind of observation even
  though UAM does not touch game memory.

If a game has no reliable hitmarker, the profile must stay unavailable. A
missing profile is an acceptable result; fabricating an outcome is not.

## Scope

### In scope for a first prototype

- One explicit global opt-in for the experimental feature, off by default.
- One explicit opt-in per game profile and per run.
- Semi-automatic trigger pulls only.
- Windows process-loopback audio capture where the OS and game support it.
- Linux PipeWire per-application capture where available, with a monitor
  fallback only after the explicit warning.
- Local, in-memory audio processing with a user-created hitmarker profile.
- Aggregate counts and a validated inferred hit rate.
- A separate run record and a clearly labelled detail section.

### Out of scope

- Automatic-fire, burst-fire or shotgun accuracy claims.
- Screen capture, OCR, computer vision, process memory, game files, game APIs
  or network integrations.
- Aim error, 3D sensitivity, cm/360, FOV or target-distance estimation.
- Kill, win, score, damage or match-outcome claims.
- Profile recommendation, optimization, approval or "apply this" actions.
- Always-on listening or background capture outside a started run.
- Shipping game audio assets or a pre-trained game-specific model.

## Architecture

Keep the feature removable and outside the current transformation summary path.

```text
Settings: game feedback opt-in + calibrated game profile
        │
        ▼
GameFeedbackRunService (application orchestration)
        ├── click source: physical button events from the active input session
        ├── audio source: per-process loopback or monitor source
        ├── detector: calibration profile + transient/template match
        ├── collector: aggregate counters only
        └── store: GameFeedbackRuns + GameFeedbackProfiles
        │
        ▼
Transformation runs detail:
    "Inferred game feedback (experimental)"
```

Suggested project placement, to be confirmed during implementation:

- `UAM.GameFeedback`: platform-neutral interfaces, detector, collector and
  validation rules.
- `UAM.GameFeedback.Windows`: WASAPI default-device loopback and
  process-tree loopback.
- `UAM.GameFeedback.Linux`: PipeWire per-application stream capture and
  default-output monitor fallback.
- `UAM.Input`: the optional physical trigger source used during calibration
  and the trigger observer used during a run.
- `UAM.Application`: orchestration behind an optional module interface.
- `UAM.Data`: a dedicated table and store methods.
- `UAM.Desktop.ViewModels`: calibration and review view models.
- `UAM.Desktop`: composition and views.

The optional module must be replaceable with a disabled implementation, in the
same spirit as the Aimlabs experimental module. Removing it must not break the
transformation, the existing run summary or the training pipeline.

## Capture pipeline

### 1. Calibration profile

Calibration is a deliberate, separate action. It is not enabled by
Experimental Mode or by ticking the existing summary checkbox.

1. The user selects a game profile name, a game process for per-process
   capture (or accepts the system-audio warning for the fallback), and an
   audio source.
2. UAM starts capture only for this deliberate calibration session.
3. The user enters a practice range or another safe, single-player context and
   fires physical trigger pulls at targets.
4. UAM keeps a short in-memory ring buffer of derived feature frames around
   each physical trigger pull press and release.
5. The user labels finished pending trigger pulls in batches as hitmarker pulls
   or non-hitmarker pulls (for example gunshots that show no hitmarker).
6. UAM builds a compact local profile: a feature template, a click-to-hit
   window, a detector threshold and validation counts.
7. UAM evaluates the validation gate on the labelled trigger pulls. If the
   profile does not meet the acceptance gate, it is not enabled.

Calibration stores only a **derived feature vector and metadata**, never raw
audio clips. The profile is local to the user's data folder or local database.
No game audio asset is shipped or uploaded.

Proposed profile fields:

```text
ProfileId, GameId, Boundary, Platform
CreatedAtUtc, UpdatedAtUtc, ProfileVersion
TemplateVersion, FeatureVector
ClickWindowMilliseconds
DetectionThreshold
ValidationTriggerPulls, ValidationHits, ValidationFalsePositives,
ValidationFalseNegatives, ValidationPrecision, ValidationRecall
AudioSourceKind: PerProcess | SystemWide
SystemAudioAcknowledged
Status: Unvalidated | Validated | Disabled
```

### 2. Run capture

Capture exists only while all of these are true:

- the feature is enabled;
- a validated profile exists for the selected game;
- the user ticked the per-run feedback checkbox before starting;
- a transformation session is running;
- the boundary matches and the session is not in panic bypass.

The existing summary checkbox remains independent. Ticking one must not tick the
other. The feedback checkbox resets to off when the run ends and is disabled
while the run is active.

### 3. Audio path

Preferred order:

1. **Per-process loopback** on Windows, targeting the game process tree where
   supported.
2. **Per-application PipeWire capture** on Linux where the compositor and
   PipeWire graph allow it.
3. **System loopback or monitor source only after an explicit warning** that
   other audio, including voice chat or music, will pass through the detector's
   in-memory buffer. This fallback is opt-in per profile and is never silent.

A capture failure is reported as a quality state. It never stops, delays or
fails the transformation.

Audio processing:

- 48 kHz mono float input, processed in short frames (for example 10 ms);
- a cheap energy/spectral-flux gate first;
- a template or compact log-mel similarity check second;
- no speech recognition, transcription, speaker identification or content
  storage;
- no audio written to disk, logs, crash reports or diagnostic bundles;
- the ring buffer is cleared when the run stops.

### 4. Pairing and counting

For each physical trigger pull:

- ignore injected or synthetic button events;
- search a bounded window after the pull for hitmarker candidates;
- require a minimum gap so one sound cannot be counted twice;
- count a trigger pull as hit-confirmed when at least one candidate passes;
- count extra hitmarkers separately, but do not turn them into extra shots;
- mark ambiguous or overlapping events instead of guessing;
- drop the whole run from rate calculation when the audio source changed,
  packets were lost, or the profile was unvalidated.

Automatic fire is not supported in the first prototype. A held trigger or a
run with repeated fire is flagged `AutomaticFireUnsupported`; counts may still
be shown, but no inferred rate is.

## Data model

Keep this separate from `TransformationRuns`. The existing summary must continue
to state that it stores no hit/miss outcomes.

### `GameFeedbackProfiles`

Stores the calibration profile described above. A profile can be deleted
explicitly. Deleting a profile does not silently delete historical runs; those
runs retain a snapshot of the profile version and validation metrics used at the
time.

### `GameFeedbackRuns`

```text
Id, TransformationRunId (nullable link), ProfileId, GameId
StartedAtUtc, EndedAtUtc
Status: Completed | AudioUnavailable | ProfileInvalid | Interrupted |
        Truncated | CaptureFailed | AutomaticFireUnsupported
TriggerPulls
TriggerPullsWithHit
HitmarkerEvents
MultiHitTriggerPulls
AmbiguousEvents
AudioFramesProcessed
AudioGapMilliseconds
ValidationTriggerPullsSnapshot, ValidationHitsSnapshot,
ValidationFalsePositivesSnapshot, ValidationFalseNegativesSnapshot,
ValidationPrecisionSnapshot, ValidationRecallSnapshot
AudioSourceKind, AudioSourceDescription
QualityFlags
IsPartial
SchemaVersion
```

The table stores no raw audio, clips, spectrograms, cursor coordinates,
per-event timestamps, window titles, keystrokes, process lists, screenshots,
game state or network data.

Deletion rules:

- deleting a transformation summary deletes its linked feedback row in the same
  transaction;
- **Delete all summaries** deletes linked feedback rows too;
- profile deletion is a separate, explicit action;
- nothing rotates or expires silently;
- backups include the aggregate rows and local profiles, but diagnostics and
  crash reports exclude them by default.

## Validation plan

### Unit and integration tests

- Synthetic, project-owned audio fixtures for hitmarker and confuser sounds.
- Pairing: one click/one hit, one click/no hit, one click/multiple hits,
  overlapping sounds, out-of-window sounds and duplicate detection.
- Automatic fire, held trigger, shotgun and burst scenarios are rejected or
  flagged, never silently counted.
- Device change, muted output, missing permission, lost packets, clock drift and
  profile invalidation.
- A failed audio or feedback capture never fails the transformation.
- Architecture tests: no network, no raw-audio model fields, no file writes for
  audio, no feedback references in analytics, optimization, profile approval or
  history code.
- Deletion and clear-all tests cover both tables.

### Calibration and field validation

Before any inferred rate is shown:

- at least 50 labelled trigger pulls in the user's calibration/validation pass;
- measured precision of at least 0.95 and recall of at least 0.80 on that
  labelled set (proposed gate; to be confirmed after a pilot);
- no known confuser that produces repeated false positives;
- the audio source remains stable for the run;
- the result is reproducible after an app restart.

If the gate is not met, the profile stays disabled or the run shows counts only,
with a visible explanation.

### Separate evidence study

This feature cannot prove that gains help. A future controlled study would
still need:

- a pre-registered protocol;
- randomised or counterbalanced gain conditions;
- repeat sessions over days;
- enough participants and sessions for the planned analysis;
- an outcome measure that is independent of the feature being tested.

Until then, inferred hit rate is at most a descriptive outcome proxy.

## User interface

**Game Feedback** page:

- **Game feedback (experimental)** section, off by default.
- Calibration wizard with audio-source choice and privacy warning.
- Per-game profile status: uncalibrated, validating, validated, disabled.
- **Capture inferred feedback for this run** checkbox, unchecked at every
  launch, disabled while a run is active, reset when the run ends.
- Inline status such as "Inferred feedback capture is on for this run
  (profile v3, 96% precision / 84% recall in calibration)".

Transformation runs detail:

- a separate **Inferred game feedback (experimental)** section;
- trigger pulls, hit-confirmed pulls, hitmarker events and quality flags;
- a rate only when the validation gate passed and the run is complete;
- the exact provenance: profile version, calibration metrics, audio source and
  whether the source was per-process or system-wide;
- a plain statement: "This is inferred from audio and click timing. It is not
  game telemetry, does not prove an enemy was hit, and is not evidence that the
  gains helped."

No apply, optimize, approve, recommend or send-to-analysis action appears in
this section.

## Allowed and forbidden claims

Allowed, with the inferred label:

> 431 of 1,204 trigger pulls had at least one detected hitmarker with profile
> v3. Calibration precision was 96% and recall 84%. This is an inferred proxy,
> not game telemetry.

Forbidden:

- "You hit 36% of your shots."
- "Your aim improved."
- "These gains helped."
- "Your sensitivity is X."
- "The enemy was hit."
- Any recommendation to change a profile based on this feature.

## Failure behaviour

- Feature off: no audio source is opened, no observer is created.
- No profile: the per-run checkbox is disabled with the reason.
- Permission denied: feedback unavailable; transformation still starts.
- Audio device changed or muted: run marked partial; no rate.
- Profile invalid after a game update: profile disabled; no capture.
- Unsupported fire mode: counts may be kept, rate is hidden.
- Store failure: shown as a non-blocking error; the transformation continues.
- App quit or crash: a normal stop finalizes counts; a crash may lose the
  in-memory aggregate and leaves no invented feedback.

## Open decisions

1. Is feedback attached to transformation runs only, or can it run in a
   standalone practice mode?
2. Is Windows per-process loopback reliable across supported Windows builds,
   exclusive-fullscreen modes and games? It needs Windows 10 build 20348 or
   later and this host can only build, not run, that path.
3. Can Linux capture per application reliably inside Flatpak or other sandboxed
   launchers? Direct PipeWire per-stream capture works where `pw-dump` and
   `pw-record` can see the target's stream.
4. Are the proposed precision/recall gates realistic after a pilot?
5. Should the calibration template be a compact feature vector, or should users
   recalibrate each session instead?
6. Does capturing game audio conflict with the terms of any target game or
   anti-cheat policy? If so, the feature must not be offered for that game.
7. Should inferred feedback ever be allowed into a study bundle? Default: no.

## Acceptance criteria

The feature is not ready for a release until:

- it is separately opt-in and absent from all default paths;
- no raw audio is written or logged;
- a failed capture cannot affect transformation;
- the inferred rate is hidden until the validation gate passes;
- the run detail cannot be read as evidence for profile adjustment;
- deletion and clear-all cover linked feedback;
- architecture tests enforce the privacy and separation rules;
- the documentation and UI say "inferred" everywhere the rate appears.

If those criteria cannot be met for a game, the right answer is to leave that
game unsupported.
