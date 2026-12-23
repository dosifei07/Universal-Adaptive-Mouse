# UAM Assistant Voice Line Bank

Status: implemented specification for pre-recorded voice lines (v2).
Source of truth for the recordings (the embedded manifest in
`UAM.Desktop.ViewModels/Assistant/voice-lines.json` holds the same lines for
code, tests and `scripts/generate-assistant-voice-bank.py`). Every line below is recorded **once**,
offline, from the user's local Piper + RVC voice model, and saved as its own
WAV file. The desktop app never runs the voice model at runtime; it only plays
the matching file.

## Recording settings

| Setting | Value |
| --- | --- |
| Pipeline | Piper base voice -> RVC conversion (`infer_rvc_python`, CPU) |
| Pitch (`pitch_lvl`) | **-4** |
| Pitch algorithm | `rmvpe` |
| Index influence | 0.66 |
| Output sample rate | 48000 Hz |
| Output format | WAV, PCM 16-bit, mono |
| Model source | The `.pth` (and optional `.index`) in the user's voice folder |
| Runtime | Offline, `CUDA_VISIBLE_DEVICES=""`, `HF_HUB_OFFLINE=1`, `TRANSFORMERS_OFFLINE=1` |
| Bank folder | `<voiceFolder>/lines/` beside a `bank.json` manifest |

All lines in one bank MUST be recorded with the same model, the same runtime
and pitch `-4`. Mixing pitches or models inside one bank is not supported.

## Tone

Warm, playful, cheerful "ASMR mommy" encouragement: gentle, affectionate pet
names (sweetie, honey, darling), soft enthusiasm and little celebratory beats,
while the aim advice stays clear and the honesty wording stays intact. Never
mocking, never pushy, and never adding claims beyond the stored facts.

## Text rules

1. **No dynamic values.** No counts, percentages, durations, dates or game
   names. Every line is a fixed sentence that can be replayed unchanged.
   Spoken text and on-screen text are always identical.
2. **Only applicable lines are eligible.** A line with an "Applies when"
   condition enters the pool only when that condition matches the user's
   stored data. The screen never shows a line that does not apply, and never
   shows a line whose recording is missing (it shows the text with a
   "recording missing" notice instead of falling back to synthesis).
3. **Honesty rules stay in force.** Game comments never claim an enemy was
   hit, that aim improved or that gains helped. Hitmarker lines are always
   labelled as an inferred proxy from audio and click timing, not game
   telemetry. A comparison line is descriptive only and always says it is not
   proof or evidence that a gain setting helped.
4. **Comparisons are like-for-like only.** The assistant compares the latest
   capture's inferred share with an earlier capture only when both runs can
   show an inferred rate, each recorded at least 50 trigger pulls, and both
   share the game id, calibration profile id and version, and audio source
   kind. Otherwise it describes the latest capture alone and says it cannot
   compare it yet. The 50-pull comparison minimum is a comment rule; the
   calibration gate is still 50 labelled validation pulls, 95% precision and
   80% recall.
5. **Rotation.** For the active kind, the pool is every eligible line, in the
   order listed below; each press of the button picks
   `pool[turn % pool.Count]` with `turn` starting at 0 and increasing by 1 per
   spoken line of that kind. Identical context + turn always gives the same
   line.

## Line counts

| Kind | Lines |
| --- | --- |
| Tips | 15 |
| Game comments | 24 |
| Compliments | 4 |
| **Total** | **43** |

At roughly 6-9 seconds per line this is about 4.3 to 6.5 minutes of audio,
about 13-19 MB as 24 kHz WAV or 26-37 MB as 48 kHz WAV. The bank is generated
on the user's machine and is not shipped with the installer.

## Tips (`kind: Tip`)

Button: **Read a tip**.

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `tip.general.01` | always | Okay sweetie, keep your crosshair at head height while you move. You will need so much less correction when a target pops out. | `tip.general.01.wav` |
| `tip.general.02` | always | Aww, pause for just a moment before your first shot, honey. A tiny little stop gives your clever hand time to settle. | `tip.general.02.wav` |
| `tip.general.03` | always | Stick with the same sensitivity for a whole session, sweetie. Changing it all the time makes your aim so much harder to read. | `tip.general.03.wav` |
| `tip.general.04` | always | Practice short, controlled clicks, darling, and let your hand come right back to the centre. Nice and tidy! | `tip.general.04.wav` |
| `tip.general.05` | always | Eyes on the target, not on your crosshair, sweetheart. Your hand always follows those lovely eyes. | `tip.general.05.wav` |
| `tip.general.06` | always | Finish each session with one calm, cozy round. Good practice is steady, not rushed. Mommy is cheering for you! | `tip.general.06.wav` |
| `tip.general.07` | always | Keep your grip nice and loose, honey. Tension sneaks tiny little wobbles into every movement. | `tip.general.07.wav` |
| `tip.general.08` | always | Take a sweet little break after a long set, okay? Fresh hands are so much more consistent, and you deserve a breather. | `tip.general.08.wav` |
| `tip.sessions` | `SessionCount > 0` | You have training sessions stored, sweetie. Pick one direction and give it a short, cozy practice round. | `tip.sessions.wav` |
| `tip.observations` | `ObservationCount > 0` | UAM has observations from your sessions, honey. Open the Aim Analysis page and choose your next little practice goal. | `tip.observations.wav` |
| `tip.recommendation` | `PendingApprovalCount > 0` | Ooh, you have a recommendation waiting on the Optimization page, sweetie. Read the before and after values before you decide, okay? | `tip.recommendation.wav` |
| `tip.profile` | `ActiveProfileGameId` is set | You have an approved profile. Keep that same cozy setup for a full session so your notes stay easy to compare, darling. | `tip.profile.wav` |
| `tip.capture` | `LatestFeedbackRun` exists | Your last inferred capture is stored. Use the same practice range for the next capture, so the records are nice and easy to compare. | `tip.capture.wav` |
| `tip.transformation` | `LatestTransformationRun` exists | Your last transformation run is stored, honey. Open the Transformation runs page and take a peek at its descriptive summary. | `tip.transformation.wav` |
| `tip.first-step` | `SessionCount == 0 && ObservationCount == 0` | Start with a short UAM Lab session, sweetie. It records clean practice data without changing your mouse input. What a lovely first step! | `tip.first-step.wav` |

## Game comments (`kind: GameComment`)

Button: **Comment on my last game**. Only **one** branch is eligible per
evaluation; branches are checked top to bottom and the first matching branch
supplies the pool.

| Branch | Condition (checked in order) |
| --- | --- |
| `capture-incomplete` | `LatestFeedbackRun` exists and is partial, or its status is not `Completed` or `AutomaticFireUnsupported` |
| `capture-auto-fire` | `LatestFeedbackRun` exists, ended cleanly, and has held or repeated fire (`AutomaticFireUnsupported` status or flag) |
| `capture-no-pulls` | `LatestFeedbackRun` exists, ended cleanly without auto-fire, `TriggerPulls == 0` |
| `comparison-higher` | `LatestFeedbackRun` can show an inferred rate, `TriggerPulls >= 50`, and a comparable earlier run has a higher inferred share |
| `comparison-lower` | same as above, with a lower inferred share |
| `comparison-same` | same as above, with an equal inferred share |
| `capture-rate` | `LatestFeedbackRun` can show an inferred rate, `TriggerPulls > 0`, but no comparable earlier run qualifies |
| `capture-rate-hidden` | `LatestFeedbackRun` ended cleanly with `TriggerPulls > 0`, but cannot show an inferred rate |
| `transformation` | no feedback run, `LatestTransformationRun` exists |
| `sessions` | no feedback run, no transformation run, `SessionCount > 0` |
| `no-data` | otherwise |

If the feedback run store or the transformation run store cannot be read, a
branch that would claim no capture or no run is stored (sessions or no data) is
withheld. The page shows an error and plays nothing. Any capture branch still
applies when a feedback run was read, and `transformation` still applies when a
transformation run was read. If both stores cannot be read, no game comment is
played.

A run is **comparable** with the latest one only when both can show an
inferred rate, both recorded at least 50 trigger pulls, and both have the same
`GameId` (case-insensitive), `ProfileId`, `ProfileVersion` and
`AudioSourceKind`; the most recent qualifying earlier run is used. The
inferred share is `TriggerPullsWithHit / TriggerPulls`, compared exactly.
Incomplete, failed, audio-unavailable, profile-invalid, interrupted, truncated
and automatic-fire runs never supply or receive a comparison.

### Branch `capture-incomplete` - capture did not finish cleanly

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `comment.capture-incomplete.01` | branch `capture-incomplete` | Aww, your last game capture did not finish cleanly, sweetie, so I cannot give you a reliable comment on it this time. Start a fresh capture and ask me again, okay? You are doing great. | `comment.capture-incomplete.01.wav` |
| `comment.capture-incomplete.02` | branch `capture-incomplete` | Your last capture was incomplete or unavailable, honey, so there is nothing reliable for me to comment on yet. No worries! Play another capture and ask me again. | `comment.capture-incomplete.02.wav` |

### Branch `capture-auto-fire` - held or repeated fire not supported

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `comment.capture-auto-fire.01` | branch `capture-auto-fire` | Your last capture had held or repeated fire, sweetie, and this early version cannot pair that reliably with hit sounds. So I will not show a rate for it. This is an inferred signal, not game telemetry. | `comment.capture-auto-fire.01.wav` |
| `comment.capture-auto-fire.02` | branch `capture-auto-fire` | That last capture included automatic or sustained fire, honey, which this early version does not read reliably, so no rate is shown for it. Remember, this is an inferred signal, not game telemetry. | `comment.capture-auto-fire.02.wav` |

### Branch `capture-no-pulls` - capture with no trigger pulls

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `comment.capture-no-pulls.01` | branch `capture-no-pulls` | Nice work, sweetie! Your last game capture is stored, but it recorded no trigger pulls. Let us aim for lots more pulls next time, okay? You have got this! | `comment.capture-no-pulls.01.wav` |
| `comment.capture-no-pulls.02` | branch `capture-no-pulls` | Good effort, honey! Your last game capture is stored, but it recorded no trigger pulls. Let us aim for lots more pulls next time, okay? You have got this! | `comment.capture-no-pulls.02.wav` |
| `comment.capture-no-pulls.03` | branch `capture-no-pulls` | That was a solid session, darling! Your last game capture is stored, but it recorded no trigger pulls. Let us aim for lots more pulls next time, okay? You have got this! | `comment.capture-no-pulls.03.wav` |

### Branch `comparison-higher` - comparable capture with a higher inferred share

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `comment.comparison-higher.01` | branch `comparison-higher` | Nice work, sweetie! Your latest capture's inferred share of trigger pulls with a detected hitmarker is higher than your previous comparable capture. That is an inferred proxy from audio and click timing, not game telemetry. It describes only those two captures and is not evidence that any gain setting helped. | `comment.comparison-higher.01.wav` |
| `comment.comparison-higher.02` | branch `comparison-higher` | Good effort, honey! Compared with your previous comparable capture, a larger share of trigger pulls had a detected hitmarker. Remember, that is an inferred proxy from audio and click timing, not game telemetry, and it is not proof that a gain setting helped. | `comment.comparison-higher.02.wav` |

### Branch `comparison-lower` - comparable capture with a lower inferred share

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `comment.comparison-lower.01` | branch `comparison-lower` | Thanks for checking in, sweetie! Your latest capture's inferred share of trigger pulls with a detected hitmarker is lower than your previous comparable capture. That is an inferred proxy from audio and click timing, not game telemetry. One capture is only a snapshot, and it is not evidence that a gain setting helped or hurt, so be kind to yourself and keep practicing. | `comment.comparison-lower.01.wav` |
| `comment.comparison-lower.02` | branch `comparison-lower` | Good effort, honey! Compared with your previous comparable capture, a smaller share of trigger pulls had a detected hitmarker. That is an inferred proxy from audio and click timing, not game telemetry, and it does not prove that a gain setting helped or hurt. | `comment.comparison-lower.02.wav` |

### Branch `comparison-same` - comparable capture with the same inferred share

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `comment.comparison-same.01` | branch `comparison-same` | Nice consistency, sweetie! Your latest capture's inferred share of trigger pulls with a detected hitmarker is the same as your previous comparable capture. That is an inferred proxy from audio and click timing, not game telemetry. It describes only those two captures and is not evidence that any gain setting helped. | `comment.comparison-same.01.wav` |
| `comment.comparison-same.02` | branch `comparison-same` | Good effort, honey! Compared with your previous comparable capture, about the same share of trigger pulls had a detected hitmarker. Remember, that is an inferred proxy from audio and click timing, not game telemetry, and it is not proof that a gain setting helped. | `comment.comparison-same.02.wav` |

### Branch `capture-rate` - inferred rate, no comparable capture yet

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `comment.capture-rate.01` | branch `capture-rate` | Nice work, sweetie! Your last capture shows the share of trigger pulls with a detected hitmarker. That is an inferred proxy from audio and click timing, not game telemetry. I cannot compare it with an earlier capture yet. Keep up that lovely practice! | `comment.capture-rate.01.wav` |
| `comment.capture-rate.02` | branch `capture-rate` | Good effort, honey! Your last capture shows the share of trigger pulls with a detected hitmarker. That is an inferred proxy from audio and click timing, not game telemetry. I cannot compare it with an earlier capture yet. Keep up that lovely practice! | `comment.capture-rate.02.wav` |
| `comment.capture-rate.03` | branch `capture-rate` | That was a solid session, darling! Your last capture shows the share of trigger pulls with a detected hitmarker. That is an inferred proxy from audio and click timing, not game telemetry. I cannot compare it with an earlier capture yet. Keep up that lovely practice! | `comment.capture-rate.03.wav` |

### Branch `capture-rate-hidden` - trigger pulls recorded, rate hidden

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `comment.capture-pulls.01` | branch `capture-rate-hidden` | Nice work, sweetie! UAM recorded trigger pulls during your last capture, but I cannot show a rate for it yet because the capture did not pass every check. Remember, this is an inferred signal, not game telemetry. | `comment.capture-pulls.01.wav` |
| `comment.capture-pulls.02` | branch `capture-rate-hidden` | Good effort, honey! UAM recorded trigger pulls during your last capture. No rate is shown for this one, because the capture did not pass every check. It is an inferred signal, not game telemetry. | `comment.capture-pulls.02.wav` |
| `comment.capture-pulls.03` | branch `capture-rate-hidden` | That was a solid session, darling! UAM recorded trigger pulls during your last capture. No rate is shown for this one, because the capture did not pass every check. Remember, this is an inferred signal, not game telemetry. | `comment.capture-pulls.03.wav` |

### Branch `transformation` - transformation run only

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `comment.transformation.01` | branch `transformation` | Nice work, sweetie! Your last transformation run is stored. That record describes the run only. It does not measure game outcomes. Keep it up, honey! | `comment.transformation.01.wav` |
| `comment.transformation.02` | branch `transformation` | Good effort, honey! Your last transformation run is stored. That record describes the run only. It does not measure game outcomes. Keep it up! | `comment.transformation.02.wav` |
| `comment.transformation.03` | branch `transformation` | That was a solid session, darling! Your last transformation run is stored. That record describes the run only. It does not measure game outcomes. Keep it up! | `comment.transformation.03.wav` |

### Branch `sessions` - sessions, no capture

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `comment.no-capture` | branch `sessions` | Hey sweetie, you have training sessions stored, but no game capture to comment on yet. Play a session, then ask me to comment on your game, okay? | `comment.no-capture.wav` |

### Branch `no-data` - no data

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `comment.no-data` | branch `no-data` | Aww, I do not have a game session to comment on yet, honey. Try a short UAM Lab session or a game capture, then ask me again. Starting practice is a win by itself, and I am proud of you for being here! | `comment.no-data.wav` |

## Compliments (`kind: Compliment`)

Button: **Compliment me**. Pool is every eligible line in the order listed.

| ID | Applies when | Spoken text | File |
| --- | --- | --- | --- |
| `compliment.sessions` | `SessionCount > 0 && ObservationCount > 0` | Look at you, sweetie! You have recorded training sessions and observations, and that is real practice. Well done, I am so proud of you! | `compliment.sessions.wav` |
| `compliment.games` | `GameCount > 0` | You have worked on games in UAM, honey. Curiosity and steady practice are exactly how aim gets better. Great job showing up, darling! | `compliment.games.wav` |
| `compliment.profile` | `ActiveProfileGameId` is set | You approved a profile after a full review instead of rushing. That is so responsible of you. Nice work, sweetie! | `compliment.profile.wav` |
| `compliment.first-step` | none of the above apply | You opened UAM and asked for feedback, and that is a wonderful first step. Keep going, honey. I am cheering for you! | `compliment.first-step.wav` |

## Bank manifest (`bank.json`)

Written by the generator next to the WAV files so the app can validate the
bank without loading the model:

```json
{
  "bankVersion": 2,
  "pitch": -4,
  "sampleRate": 48000,
  "model": "model.pth",
  "modelSha256": "...",
  "generatedAtUtc": "2026-12-21T00:00:00Z",
  "lines": [
    { "id": "tip.general.01", "file": "tip.general.01.wav", "seconds": 7.4 }
  ]
}
```

The app treats the bank as ready only when `bankVersion` is 2, `pitch` is -4,
`sampleRate` is 48000, every line in the manifest has a readable PCM16, mono,
48 kHz WAV with a complete `fmt ` and `data` chunk, and the manifest IDs match
this specification. If any line is missing, truncated or differently encoded,
or the text changed, the page shows "voice bank incomplete" and lists the
missing IDs; it does not start the model. A version 1 bank from the earlier
33-line set is refused with a bank version notice and must be recorded again
with `scripts/generate-assistant-voice-bank.py`.

## Change control

- Any edit to a line's text requires re-recording that line and bumping
  `bankVersion`.
- Adding or removing a line updates this document, the embedded manifest in
  `UAM.Desktop.ViewModels`, the selector logic and its tests in the same change,
  and bumps `bankVersion` when the required bank file set changes.
- These lines replace the earlier dynamic templates in `AssistantMessages`.
  The previous exact-count, percentage, duration and game-name sentences are
  intentionally retired; they cannot be pre-recorded.
