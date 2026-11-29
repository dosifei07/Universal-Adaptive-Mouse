#!/usr/bin/env python3
"""Generate the synthetic v0.4 analysis fixtures.

The fixtures are committed, so the analysis tests never depend on regeneration.
Run this script to rebuild them; the output is deterministic.

    python3 research/analysis/fixtures/generate_fixtures.py
"""

from __future__ import annotations

import datetime as dt
import json
import math
import os
import random

SECTORS = 8
DISTANCES = [100, 200, 300]
TRIALS_PER_BLOCK = 48
PARTICIPANTS = 3
SESSIONS_PER_PARTICIPANT = 4
START = dt.datetime(2026, 11, 2, 9, 0, 0, tzinfo=dt.timezone.utc)


def gains(directional, speed):
    return {
        "globalGain": 1.0,
        "directionalGains": {str(i): directional for i in range(8)},
        "speedGains": {"slow": speed, "medium": speed, "fast": speed},
    }


def build(name, d_time_factor, n_time_factor, n_error_shift, seed):
    rng = random.Random(seed)
    observations = []

    for participant_index in range(PARTICIPANTS):
        participant = f"p{participant_index + 1}"

        for session_index in range(SESSIONS_PER_PARTICIPANT):
            session = f"{participant}-s{session_index + 1}"

            for block_index, condition in enumerate(["a", "d", "n"], start=1):
                factor = 1.0
                error_shift = 0.0

                if condition == "d":
                    factor = d_time_factor
                elif condition == "n":
                    factor = n_time_factor
                    error_shift = n_error_shift

                for trial in range(TRIALS_PER_BLOCK):
                    sector = trial % SECTORS
                    distance = DISTANCES[(trial // SECTORS) % len(DISTANCES)]
                    base_error = (
                        0.05 * math.sin((sector + 1) * math.pi / 4) + 0.02
                    )
                    movement = 400.0 * factor + rng.gauss(0, 2)
                    movement = max(movement, 50)
                    error = base_error + error_shift + rng.gauss(0, 0.002)
                    timestamp = START + dt.timedelta(
                        days=session_index,
                        minutes=participant_index * 200,
                        seconds=block_index * 60 + trial,
                    )

                    observation = {
                        "sessionId": session,
                        "participantId": participant,
                        "gameId": "uam-lab",
                        "scenarioId": "2d-flick-grid",
                        "timestampUtc": timestamp.isoformat().replace(
                            "+00:00", "Z"
                        ),
                        "directionDegrees": sector * 45.0,
                        "speedPixelsPerSecond": distance / (movement / 1000.0),
                        "signedErrorRatio": error,
                        "acquisitionTimeMs": movement,
                        "hit": trial % 20 != 0,
                        "movementKind": "flick",
                        "condition": condition,
                        "studyPhase": "experimental",
                        "isReturnToBaseline": False,
                        "isWarmUp": False,
                        "blockIndex": block_index,
                        "trialIndex": trial,
                        "studyId": "uam-v0.4",
                        "gainWindowMilliseconds": 40,
                        "targetDistancePixels": distance,
                        "targetDiameterPixels": 20,
                        "appliedGains": (
                            gains(1.01, 0.99)
                            if condition != "a"
                            else None
                        ),
                    }

                    observations.append(observation)

    return {"scenario": name, "observations": observations}


def main():
    directory = os.path.dirname(os.path.abspath(__file__))

    fixtures = {
        "known_effect.json": build(
            "known effect: D 4% faster than A, N 8% slower",
            d_time_factor=0.96,
            n_time_factor=1.08,
            n_error_shift=0.03,
            seed=20261101,
        ),
        "zero_effect.json": build(
            "zero effect: D equals A, N 8% slower",
            d_time_factor=1.0,
            n_time_factor=1.08,
            n_error_shift=0.03,
            seed=20261102,
        ),
        "negative_control.json": build(
            "negative control fails: N is faster than A",
            d_time_factor=1.0,
            n_time_factor=0.92,
            n_error_shift=0.0,
            seed=20261103,
        ),
    }

    for name, payload in fixtures.items():
        path = os.path.join(directory, name)

        with open(path, "w", encoding="utf-8") as handle:
            json.dump(payload, handle, indent=1, sort_keys=True)
            handle.write("\n")

        print(f"wrote {path} ({len(payload['observations'])} observations)")


if __name__ == "__main__":
    main()
