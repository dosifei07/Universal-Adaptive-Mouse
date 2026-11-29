#!/usr/bin/env python3
"""Pre-registration simulation for the UAM v0.4 primary comparison.

Runs the committed 9.2 analysis on synthetic data for many seeds. For each
candidate participant count and trials per block it plants effects at 0, 0.5,
1, 1.5 and 2 times the smallest effect of interest and reports, per planted
effect:

- ``p95ExcludesZero``: share whose 95% interval excludes zero,
- ``pPositive``: share meeting the 9.5 positive primary criterion (effect at
  least the smallest effect and the 95% lower bound above zero; the instrument
  and negative controls are not simulated),
- ``pEquivalence``: share whose 90% interval lies entirely within +/-
  the smallest effect of interest.

The participant, session and trial noise standard deviations are required
config values; there are no defaults here. Data are generated in this file and
analysed by ``analyze.py`` itself, so the simulation cannot drift from the
registered script.

Usage:
    python3 research/analysis/simulate.py \\
        --config research/analysis/config.example.json \\
        --participants 1,3,6,9,12 --trials-per-block 48,96,192 \\
        --seeds 200 --bootstrap-iterations 500 \\
        --output /tmp/v0.4-simulation.json
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import math
import multiprocessing
import os
import random
import statistics
import sys

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import analyze  # noqa: E402

EFFECT_MULTIPLIERS = (0.0, 0.5, 1.0, 1.5, 2.0)

NOISE_KEYS = (
    "simulationParticipantNoiseSd",
    "simulationSessionNoiseSd",
    "simulationTrialNoiseSd",
    "participantEffectSd",
    "sessionConditionNoiseSd",
    "blockNoiseSd",
)

DRIFT_KEY = "driftAprimeRelativeChange"


def parse_counts(value, label):
    try:
        counts = [int(item) for item in value.split(",") if item.strip()]
    except ValueError:
        raise SystemExit(f"{label} must be a comma-separated list of integers")

    if not counts or any(count <= 0 for count in counts):
        raise SystemExit(f"{label} values must be positive")

    return counts


def mean(values):
    return statistics.fmean(values) if values else 0.0


def generate(
    seed,
    participants,
    trials_per_block,
    effect,
    warm_up,
    noise,
    participant_effect_sd,
    session_condition_noise_sd,
    block_noise_sd,
    drift,
):
    """Synthetic sessions: paired A/D blocks sharing participant/session noise.

    ``trials_per_block`` is the number of analysed trials. The generator also
    writes the protocol's first-16 adaptation trials, which the analysis
    excludes, so the analysed block has exactly that many trials.

    ``effect`` is the planted relative throughput change. Each participant's
    true effect is ``effect + N(0, participant_effect_sd)`` and may be negative.
    Session-condition and block multipliers add noise at those levels. A′ is
    copied from A with its movement time multiplied by ``1 + drift``, so a
    positive drift is slower A′ (fatigue) and a negative one is faster (learning).
    """
    (
        participant_noise,
        session_noise,
        trial_noise,
    ) = noise[:3]

    rng = random.Random(seed)
    start = dt.datetime(2026, 1, 1, 9, 0, 0, tzinfo=dt.timezone.utc)
    distances = (100, 200, 300)
    observations = []

    for participant_index in range(participants):
        participant = f"p{participant_index + 1}"
        participant_factor = rng.lognormvariate(0, participant_noise)
        participant_effect = (
            rng.gauss(0, participant_effect_sd)
            if participant_effect_sd > 0
            else 0.0
        )
        true_effect = max(effect + participant_effect, -0.9)

        for session_index in range(4):
            session = f"{participant}-s{session_index + 1}"
            session_factor = rng.lognormvariate(0, session_noise)
            baseline_rows = []

            for condition, block_index in (("a", 1), ("d", 2)):
                factor = (
                    1.0 if condition == "a" else 1.0 / (1.0 + true_effect)
                )
                condition_noise = (
                    rng.lognormvariate(0, session_condition_noise_sd)
                    if session_condition_noise_sd > 0
                    else 1.0
                )
                block_noise = (
                    rng.lognormvariate(0, block_noise_sd)
                    if block_noise_sd > 0
                    else 1.0
                )
                block_rows = []

                for trial in range(warm_up + trials_per_block):
                    sector = trial % 8
                    distance = distances[(trial // 8) % len(distances)]
                    movement = (
                        400.0
                        * participant_factor
                        * session_factor
                        * factor
                        * condition_noise
                        * block_noise
                        * rng.lognormvariate(0, trial_noise)
                    )
                    error = (
                        0.02 * math.sin((sector + 1) * math.pi / 4)
                        + rng.gauss(0, 0.004)
                    )
                    timestamp = start + dt.timedelta(
                        days=session_index,
                        minutes=participant_index * 300,
                        seconds=block_index * 120 + trial,
                    )

                    row = {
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
                        "hit": True,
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
                        "appliedGains": analyze_gains(condition),
                    }
                    observations.append(row)
                    block_rows.append(row)

                if condition == "a":
                    baseline_rows = block_rows

            for row in baseline_rows:
                drifted = dict(row)
                drifted["isReturnToBaseline"] = True
                drifted["blockIndex"] = 5
                drifted["acquisitionTimeMs"] = row["acquisitionTimeMs"] * (
                    1.0 + drift
                )
                drifted["speedPixelsPerSecond"] = row[
                    "targetDistancePixels"
                ] / (drifted["acquisitionTimeMs"] / 1000.0)
                observations.append(drifted)

    return observations


def analyze_gains(condition):
    if condition == "a":
        return None

    return {
        "globalGain": 1.0,
        "directionalGains": {str(index): 1.0 for index in range(8)},
        "speedGains": {"slow": 1.0, "medium": 1.0, "fast": 1.0},
    }


def run_once(raw, warm_up, iterations, seed):
    rows, _excluded = analyze.normalise(raw, warm_up)
    metrics = analyze.block_metrics(rows)
    pairs = analyze.condition_effect(metrics, "a", "d")

    if not pairs:
        raise SystemExit("simulation produced no paired A/D sessions")

    primary = analyze.describe_effect(pairs, iterations, seed)

    return {
        "relative": primary["meanRelativeChange"],
        "ci95": primary["relativeConfidenceInterval95"],
        "ci90": primary["relativeConfidenceInterval90"],
    }


def excludes_zero(run):
    return run["ci95"][0] > 0 or run["ci95"][1] < 0


def is_positive(run, smallest):
    return run["relative"] >= smallest and run["ci95"][0] > 0


def is_equivalent(run, smallest):
    return (
        abs(run["ci90"][0]) <= smallest
        and abs(run["ci90"][1]) <= smallest
    )


def run_task(task):
    """One seed and planted effect. Top-level so multiprocessing can pickle it."""
    (
        participant_count,
        trials_per_block,
        planted,
        warm_up,
        noise,
        iterations,
        seed,
        participant_effect_sd,
        session_condition_noise_sd,
        block_noise_sd,
        drift,
    ) = task

    raw = generate(
        seed,
        participant_count,
        trials_per_block,
        planted,
        warm_up,
        noise,
        participant_effect_sd,
        session_condition_noise_sd,
        block_noise_sd,
        drift,
    )

    return run_once(raw, warm_up, iterations, seed)


def summarize(multiplier, planted, runs, smallest):
    return {
        "effectMultiple": multiplier,
        "plantedEffect": planted,
        "runs": len(runs),
        "p95ExcludesZero": mean(
            [1.0 if excludes_zero(run) else 0.0 for run in runs]
        ),
        "pPositive": mean(
            [1.0 if is_positive(run, smallest) else 0.0 for run in runs]
        ),
        "pEquivalence": mean(
            [1.0 if is_equivalent(run, smallest) else 0.0 for run in runs]
        ),
        "meanRelativeChange": mean([run["relative"] for run in runs]),
        "meanCi95Low": mean([run["ci95"][0] for run in runs]),
    }


def run_tasks(tasks, jobs):
    """Run tasks in canonical order; imap preserves it for any job count."""
    if jobs <= 1:
        return [run_task(task) for task in tasks]

    with multiprocessing.Pool(processes=jobs) as pool:
        return list(pool.imap(run_task, tasks))


def read_simulation_terms(config):
    missing = [key for key in NOISE_KEYS if key not in config]

    if missing:
        raise SystemExit("config is missing: " + ", ".join(missing))

    if DRIFT_KEY not in config:
        raise SystemExit(f"config is missing: {DRIFT_KEY}")

    noise = tuple(float(config[key]) for key in NOISE_KEYS)

    if any(not math.isfinite(value) or value < 0 for value in noise):
        raise SystemExit(
            "simulation noise and participant-effect SDs must be finite and "
            "non-negative"
        )

    drift = float(config[DRIFT_KEY])

    if not math.isfinite(drift):
        raise SystemExit("the A′ drift term must be finite")

    return noise, drift


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--config", required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument(
        "--participants",
        default="1,3,6,9,12",
        help="Comma-separated candidate participant counts.",
    )
    parser.add_argument(
        "--trials-per-block",
        default="48,96,192",
        help="Comma-separated analysed trials per block.",
    )
    parser.add_argument("--seeds", type=int, default=200)
    parser.add_argument("--bootstrap-iterations", type=int, default=500)
    parser.add_argument(
        "--jobs",
        type=int,
        default=1,
        help="Worker processes; results are merged in seed order.",
    )
    parser.add_argument(
        "--bootstrap-seed",
        type=int,
        default=None,
        help="Base seed; defaults to the config's bootstrapSeed.",
    )
    parser.add_argument(
        "--smallest-effect",
        type=float,
        default=None,
        help="Defaults to the config's smallestEffectOfInterestThroughput.",
    )

    args = parser.parse_args(argv)

    if args.seeds <= 0 or args.bootstrap_iterations <= 0 or args.jobs <= 0:
        raise SystemExit(
            "--seeds, --bootstrap-iterations and --jobs must be positive"
        )

    with open(args.config, "r", encoding="utf-8") as handle:
        config = json.load(handle)

    for key in ("warmUpTrialsPerBlock", "bootstrapSeed"):
        if key not in config:
            raise SystemExit(f"config is missing: {key}")

    noise, drift = read_simulation_terms(config)
    smallest = (
        args.smallest_effect
        if args.smallest_effect is not None
        else float(config["smallestEffectOfInterestThroughput"])
    )
    base_seed = (
        args.bootstrap_seed
        if args.bootstrap_seed is not None
        else int(config["bootstrapSeed"])
    )
    warm_up = int(config["warmUpTrialsPerBlock"])

    if not math.isfinite(smallest) or smallest <= 0:
        raise SystemExit("the smallest effect of interest must be positive")

    participant_counts = parse_counts(args.participants, "--participants")
    trial_counts = parse_counts(
        args.trials_per_block, "--trials-per-block"
    )

    tasks = []

    for participant_count in participant_counts:
        for trials_per_block in trial_counts:
            for multiplier in EFFECT_MULTIPLIERS:
                for index in range(args.seeds):
                    tasks.append(
                        (
                            participant_count,
                            trials_per_block,
                            smallest * multiplier,
                            warm_up,
                            noise,
                            args.bootstrap_iterations,
                            base_seed + index,
                            noise[3],
                            noise[4],
                            noise[5],
                            drift,
                        )
                    )

    runs = run_tasks(tasks, args.jobs)
    position = 0
    results = []

    for participant_count in participant_counts:
        for trials_per_block in trial_counts:
            by_effect = []

            for multiplier in EFFECT_MULTIPLIERS:
                seed_runs = runs[position : position + args.seeds]
                position += args.seeds
                by_effect.append(
                    summarize(
                        multiplier,
                        smallest * multiplier,
                        seed_runs,
                        smallest,
                    )
                )

            cell = {
                "participantCount": participant_count,
                "trialsPerBlock": trials_per_block,
                "seedCount": args.seeds,
                "byEffectMultiple": by_effect,
            }
            results.append(cell)

            summary = " ".join(
                f"{entry['effectMultiple']}x:"
                f"p95={entry['p95ExcludesZero']:.3f}"
                f"/pos={entry['pPositive']:.3f}"
                f"/eq={entry['pEquivalence']:.3f}"
                for entry in cell["byEffectMultiple"]
            )
            print(
                f"participants={participant_count} "
                f"trials={trials_per_block} {summary}"
            )

    report = {
        "command": "simulate",
        "generatedAtUtc": dt.datetime.now(dt.timezone.utc)
        .replace(microsecond=0)
        .isoformat()
        .replace("+00:00", "Z"),
        "configFile": os.path.abspath(args.config),
        "seeds": args.seeds,
        "bootstrapIterations": args.bootstrap_iterations,
        "bootstrapSeedBase": base_seed,
        "smallestEffectOfInterestThroughput": smallest,
        "effectMultipliers": list(EFFECT_MULTIPLIERS),
        "noiseStandardDeviations": {
            "participant": noise[0],
            "session": noise[1],
            "trial": noise[2],
            "participantEffect": noise[3],
            "sessionCondition": noise[4],
            "block": noise[5],
        },
        "driftAprimeRelativeChange": drift,
        "criteria": {
            "p95ExcludesZero": "95% interval of the hierarchical bootstrap "
            "excludes zero",
            "pPositive": "relative effect at least the smallest effect and "
            "the 95% interval's lower bound above zero",
            "pEquivalence": "the 90% interval lies entirely within +/- the "
            "smallest effect of interest",
        },
        "results": results,
    }

    directory = os.path.dirname(os.path.abspath(args.output))
    os.makedirs(directory, exist_ok=True)

    with open(args.output, "w", encoding="utf-8") as handle:
        json.dump(report, handle, indent=2, sort_keys=True)

    return 0


if __name__ == "__main__":
    sys.exit(main())
