#!/usr/bin/env python3
"""Pre-registration simulation for the UAM v0.4 primary comparison.

Runs the committed 9.2 analysis on synthetic data for many seeds and reports,
for candidate participant counts and trials per block:

- the false-positive rate on zero-effect data (95% interval excludes zero),
- the power at the configured smallest effect of interest (effect at least the
  smallest effect and the 95% lower bound above zero),
- the equivalence rate on zero-effect data (the 90% interval lies entirely
  within +/- the smallest effect of interest, protocol 9.5).

Everything is generated in this file and analysed by ``analyze.py`` itself, so
the simulation cannot drift from the registered script.

Usage:
    python3 research/analysis/simulate.py \\
        --config research/analysis/config.example.json \\
        --participants 3,6,9 --trials-per-block 48,96 \\
        --seeds 100 --bootstrap-iterations 500 \\
        --output /tmp/v0.4-simulation.json
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import math
import os
import random
import statistics
import sys

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import analyze  # noqa: E402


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


def generate(seed, participants, trials_per_block, effect, warm_up):
    """Synthetic sessions: paired A/D blocks sharing participant/session noise.

    ``trials_per_block`` is the number of analysed trials. The generator also
    writes the protocol's first-16 adaptation trials, which the analysis
    excludes, so the analysed block has exactly that many trials.
    """
    rng = random.Random(seed)
    start = dt.datetime(2026, 1, 1, 9, 0, 0, tzinfo=dt.timezone.utc)
    distances = (100, 200, 300)
    observations = []

    for participant_index in range(participants):
        participant = f"p{participant_index + 1}"
        participant_factor = rng.lognormvariate(0, 0.05)

        for session_index in range(4):
            session = f"{participant}-s{session_index + 1}"
            session_factor = rng.lognormvariate(0, 0.03)

            for condition, block_index in (("a", 1), ("d", 2)):
                factor = (
                    1.0 if condition == "a" else 1.0 / (1.0 + effect)
                )

                for trial in range(warm_up + trials_per_block):
                    sector = trial % 8
                    distance = distances[(trial // 8) % len(distances)]
                    movement = (
                        400.0
                        * participant_factor
                        * session_factor
                        * factor
                        * rng.lognormvariate(0, 0.10)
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

                    observations.append(
                        {
                            "sessionId": session,
                            "participantId": participant,
                            "gameId": "uam-lab",
                            "scenarioId": "2d-flick-grid",
                            "timestampUtc": timestamp.isoformat().replace(
                                "+00:00", "Z"
                            ),
                            "directionDegrees": sector * 45.0,
                            "speedPixelsPerSecond": distance
                            / (movement / 1000.0),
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
                    )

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


def simulate_cell(
    participant_count,
    trials_per_block,
    seeds,
    iterations,
    base_seed,
    smallest,
    warm_up,
):
    zero_runs = []
    effect_runs = []

    for index in range(seeds):
        seed = base_seed + index

        for effect, target in ((0.0, zero_runs), (smallest, effect_runs)):
            raw = generate(
                seed,
                participant_count,
                trials_per_block,
                effect,
                warm_up,
            )
            target.append(run_once(raw, warm_up, iterations, seed))

    def excludes_zero(run):
        return run["ci95"][0] > 0 or run["ci95"][1] < 0

    def equivalent(run):
        return (
            abs(run["ci90"][0]) <= smallest
            and abs(run["ci90"][1]) <= smallest
        )

    def positive(run):
        return run["relative"] >= smallest and run["ci95"][0] > 0

    return {
        "participantCount": participant_count,
        "trialsPerBlock": trials_per_block,
        "seedCount": seeds,
        "zeroEffectFalsePositiveRate": mean(
            [1.0 if excludes_zero(run) else 0.0 for run in zero_runs]
        ),
        "zeroEffectEquivalenceRate": mean(
            [1.0 if equivalent(run) else 0.0 for run in zero_runs]
        ),
        "powerAtSmallestEffect": mean(
            [1.0 if positive(run) else 0.0 for run in effect_runs]
        ),
        "zeroEffect": {
            "meanRelativeChange": mean(
                [run["relative"] for run in zero_runs]
            ),
            "meanCi95Low": mean([run["ci95"][0] for run in zero_runs]),
        },
        "smallestEffect": {
            "meanRelativeChange": mean(
                [run["relative"] for run in effect_runs]
            ),
            "meanCi95Low": mean([run["ci95"][0] for run in effect_runs]),
        },
    }


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--config", required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument(
        "--participants",
        default="3,6,9",
        help="Comma-separated candidate participant counts.",
    )
    parser.add_argument(
        "--trials-per-block",
        default="48,96",
        help="Comma-separated analysed trials per block.",
    )
    parser.add_argument("--seeds", type=int, default=100)
    parser.add_argument("--bootstrap-iterations", type=int, default=500)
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

    if args.seeds <= 0 or args.bootstrap_iterations <= 0:
        raise SystemExit("--seeds and --bootstrap-iterations must be positive")

    with open(args.config, "r", encoding="utf-8") as handle:
        config = json.load(handle)

    for key in ("warmUpTrialsPerBlock", "bootstrapSeed"):
        if key not in config:
            raise SystemExit(f"config is missing: {key}")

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

    results = []

    for participant_count in parse_counts(args.participants, "--participants"):
        for trials_per_block in parse_counts(
            args.trials_per_block, "--trials-per-block"
        ):
            cell = simulate_cell(
                participant_count,
                trials_per_block,
                args.seeds,
                args.bootstrap_iterations,
                base_seed,
                smallest,
                warm_up,
            )
            results.append(cell)
            print(
                f"participants={participant_count} "
                f"trials={trials_per_block} "
                f"fpr={cell['zeroEffectFalsePositiveRate']:.3f} "
                f"power={cell['powerAtSmallestEffect']:.3f} "
                f"equivalence={cell['zeroEffectEquivalenceRate']:.3f}"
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
        "criteria": {
            "falsePositive": (
                "95% interval of the hierarchical bootstrap excludes zero "
                "on zero-effect data"
            ),
            "power": (
                "relative effect at least the smallest effect and the 95% "
                "interval's lower bound above zero"
            ),
            "equivalence": (
                "the 90% interval lies entirely within +/- the smallest "
                "effect of interest on zero-effect data"
            ),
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
