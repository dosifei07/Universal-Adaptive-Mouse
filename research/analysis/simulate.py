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
METHODS = ("bootstrap", "permutation", "tInterval")

# Two-sided Student t critical values for the plotted grid's degrees of
# freedom (participant count - 1, or sessions - 1 for N-of-1). Larger df uses
# the normal quantile as an approximation.
T_CRITICAL = {
    0.95: {
        1: 12.706, 2: 4.303, 3: 3.182, 4: 2.776, 5: 2.571,
        6: 2.447, 7: 2.365, 8: 2.306, 9: 2.262, 10: 2.228,
        11: 2.201, 12: 2.179, 13: 2.160, 14: 2.145, 15: 2.131,
        16: 2.120, 17: 2.110, 18: 2.101, 19: 2.093, 20: 2.086,
        21: 2.080, 22: 2.074, 23: 2.069, 24: 2.064, 25: 2.060,
        26: 2.056, 27: 2.052, 28: 2.048, 29: 2.045, 30: 2.042,
    },
    0.90: {
        1: 6.314, 2: 2.920, 3: 2.353, 4: 2.132, 5: 2.015,
        6: 1.943, 7: 1.895, 8: 1.860, 9: 1.833, 10: 1.812,
        11: 1.796, 12: 1.782, 13: 1.771, 14: 1.761, 15: 1.753,
        16: 1.746, 17: 1.740, 18: 1.734, 19: 1.729, 20: 1.725,
        21: 1.721, 22: 1.717, 23: 1.714, 24: 1.711, 25: 1.708,
        26: 1.706, 27: 1.703, 28: 1.701, 29: 1.699, 30: 1.697,
    },
}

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
    sessions_per_participant=4,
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

        for session_index in range(sessions_per_participant):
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
                        "simulatedTrueEffect": true_effect,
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


def quantile(sorted_values, fraction):
    index = int(fraction * (len(sorted_values) - 1))
    return sorted_values[max(0, min(index, len(sorted_values) - 1))]


def attainable_quantile(sorted_values, fraction):
    """Nearest-rank order statistic: an actually attainable null value."""
    count = len(sorted_values)
    index = min(max(math.ceil(fraction * count) - 1, 0), count - 1)
    return sorted_values[index]


def baseline_scale(pairs):
    """Participant-weighted mean A throughput, matching analyze.describe_effect."""
    grouped = {}

    for pair in pairs:
        grouped.setdefault(pair["participantId"], []).append(pair["baseline"])

    return mean([mean(values) for values in grouped.values()])


def t_critical(degrees_of_freedom, confidence):
    table = T_CRITICAL[confidence]

    if degrees_of_freedom in table:
        return table[degrees_of_freedom]

    return statistics.NormalDist().inv_cdf(
        1.0 - (1.0 - confidence) / 2.0
    )


def t_interval(values, confidence):
    if len(values) < 2:
        return [values[0], values[0]] if values else [0.0, 0.0]

    centre = mean(values)
    standard_error = statistics.stdev(values) / math.sqrt(len(values))
    half = t_critical(len(values) - 1, confidence) * standard_error
    return [centre - half, centre + half]


def t_intervals(pairs):
    """Hierarchical t interval: participant means, sessions for N-of-1."""
    grouped = {}

    for pair in pairs:
        grouped.setdefault(pair["participantId"], []).append(
            pair["difference"]
        )

    values = (
        [mean(differences) for differences in grouped.values()]
        if len(grouped) >= 2
        else [pair["difference"] for pair in pairs]
    )

    return mean(values), t_interval(values, 0.95), t_interval(values, 0.90)


def comparison_units(pairs):
    """Participant means for N>1, session differences for N-of-1."""
    grouped = {}

    for pair in pairs:
        grouped.setdefault(pair["participantId"], []).append(
            pair["difference"]
        )

    if len(grouped) >= 2:
        return [mean(differences) for differences in grouped.values()]

    return [pair["difference"] for pair in pairs]


def exact_sign_flip(values):
    """Exact two-sided sign-flip test and shift intervals from the null."""
    values = list(values)

    if not values:
        return 0.0, 1.0, [0.0, 0.0], [0.0, 0.0]

    observed = mean(values)
    null = []

    for mask in range(1 << len(values)):
        null.append(
            mean(
                [
                    value if (mask >> index) & 1 else -value
                    for index, value in enumerate(values)
                ]
            )
        )

    null.sort()
    extreme = sum(
        1 for value in null if abs(value) >= abs(observed) - 1e-15
    )

    def interval(alpha):
        return [
            observed - attainable_quantile(null, 1.0 - alpha / 2.0),
            observed - attainable_quantile(null, alpha / 2.0),
        ]

    return observed, extreme / len(null), interval(0.05), interval(0.10)


def bootstrap_session_interval(values, iterations, seed):
    rng = random.Random(seed)
    estimates = []

    for _ in range(iterations):
        sample = [
            values[rng.randrange(len(values))] for _ in range(len(values))
        ]
        estimates.append(mean(sample))

    estimates.sort()

    return [
        quantile(estimates, 0.025),
        quantile(estimates, 0.975),
    ]


def participant_session_intervals(pairs, iterations, seed):
    """95% intervals from each participant's own sessions."""
    grouped = {}

    for pair in pairs:
        grouped.setdefault(pair["participantId"], []).append(
            pair["difference"]
        )

    intervals = {}

    for index, (participant, differences) in enumerate(sorted(grouped.items())):
        _observed, _p, permutation95, _permutation90 = exact_sign_flip(
            differences
        )
        _t_observed, t95, _t90 = (
            mean(differences),
            t_interval(differences, 0.95),
            None,
        )
        intervals[participant] = {
            "bootstrap": bootstrap_session_interval(
                differences, iterations, seed + index
            ),
            "permutation": permutation95,
            "tInterval": t95,
        }

    return intervals


def detects_effect(interval, true_effect):
    if true_effect > 0:
        return interval[0] > 0

    if true_effect < 0:
        return interval[1] < 0

    return False


def proportion(flags):
    if not flags:
        return None, None

    rate = sum(1.0 if flag else 0.0 for flag in flags) / len(flags)
    return rate, math.sqrt(rate * (1.0 - rate) / len(flags))


def relative_interval(interval, scale):
    return [
        value / scale if scale else 0.0
        for value in interval
    ]


def run_once(raw, warm_up, iterations, seed):
    true_effects = {}

    for row in raw:
        true_effects.setdefault(
            row["participantId"], row.get("simulatedTrueEffect", 0.0)
        )

    rows, _excluded = analyze.normalise(raw, warm_up)
    metrics = analyze.block_metrics(rows)
    pairs = analyze.condition_effect(metrics, "a", "d")

    if not pairs:
        raise SystemExit("simulation produced no paired A/D sessions")

    primary = analyze.describe_effect(pairs, iterations, seed)
    scale = baseline_scale(pairs)

    permutation_effect, permutation_p, permutation95, permutation90 = (
        exact_sign_flip(comparison_units(pairs))
    )
    t_effect, t95, t90 = t_intervals(pairs)

    methods = {
        "bootstrap": {
            "relative": primary["meanRelativeChange"],
            "ci95": primary["relativeConfidenceInterval95"],
            "ci90": primary["relativeConfidenceInterval90"],
        },
        "permutation": {
            "relative": permutation_effect / scale if scale else 0.0,
            "ci95": relative_interval(permutation95, scale),
            "ci90": relative_interval(permutation90, scale),
            "pValue": permutation_p,
        },
        "tInterval": {
            "relative": t_effect / scale if scale else 0.0,
            "ci95": relative_interval(t95, scale),
            "ci90": relative_interval(t90, scale),
        },
    }

    participants = sorted({pair["participantId"] for pair in pairs})
    n_of_one = None
    participant_signal = None

    if len(participants) == 1:
        true_effect = true_effects.get(participants[0], 0.0)
        n_of_one = {
            "trueEffect": true_effect,
            "byMethod": {
                name: {
                    "coverage": (
                        values["ci95"][0]
                        <= true_effect
                        <= values["ci95"][1]
                    ),
                    "correctSign": detects_effect(
                        values["ci95"], true_effect
                    ),
                }
                for name, values in methods.items()
            },
        }
    else:
        intervals = participant_session_intervals(
            pairs, iterations, seed
        )
        eligible = [
            participant
            for participant in participants
            if abs(true_effects.get(participant, 0.0)) > 1e-12
        ]
        participant_signal = {
            "eligible": len(eligible),
            "byMethod": {
                name: {
                    "correct": sum(
                        1
                        for participant in eligible
                        if detects_effect(
                            intervals[participant][name],
                            true_effects[participant],
                        )
                    )
                }
                for name in METHODS
            },
        }

    return {
        **methods,
        "nOfOne": n_of_one,
        "participantCorrectSign": participant_signal,
    }


def excludes_zero(run):
    return run["ci95"][0] > 1e-12 or run["ci95"][1] < -1e-12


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
        sessions_per_participant,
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
        sessions_per_participant,
    )

    return run_once(raw, warm_up, iterations, seed)


def summarize(multiplier, planted, runs, smallest):
    methods = {}

    for name in METHODS:
        selected = [run[name] for run in runs]
        p95, p95_se = proportion(
            [excludes_zero(run) for run in selected]
        )
        positive, positive_se = proportion(
            [is_positive(run, smallest) for run in selected]
        )
        equivalence, equivalence_se = proportion(
            [is_equivalent(run, smallest) for run in selected]
        )
        methods[name] = {
            "p95ExcludesZero": p95,
            "p95ExcludesZeroStandardError": p95_se,
            "pPositive": positive,
            "pPositiveStandardError": positive_se,
            "pEquivalence": equivalence,
            "pEquivalenceStandardError": equivalence_se,
            "meanRelativeChange": mean([run["relative"] for run in selected]),
            "meanCi95Low": mean([run["ci95"][0] for run in selected]),
        }

    bootstrap = methods["bootstrap"]
    n_of_one = None
    participant_signal = None

    if runs and runs[0]["nOfOne"] is not None:
        true_effects = [run["nOfOne"]["trueEffect"] for run in runs]
        n_of_one = {
            "trueEffectMean": mean(true_effects),
            "trueEffectSd": (
                statistics.stdev(true_effects) if len(true_effects) > 1 else 0.0
            ),
            "byMethod": {},
        }

        for name in METHODS:
            coverage, coverage_se = proportion(
                [run["nOfOne"]["byMethod"][name]["coverage"] for run in runs]
            )
            correct, correct_se = proportion(
                [run["nOfOne"]["byMethod"][name]["correctSign"] for run in runs]
            )
            n_of_one["byMethod"][name] = {
                "coverage": coverage,
                "coverageStandardError": coverage_se,
                "correctSign": correct,
                "correctSignStandardError": correct_se,
            }

    eligible = sum(
        run["participantCorrectSign"]["eligible"]
        for run in runs
        if run["participantCorrectSign"] is not None
    )

    if any(run["participantCorrectSign"] is not None for run in runs):
        participant_signal = {
            "eligibleParticipants": eligible,
            "byMethod": {},
        }

        for name in METHODS:
            correct = sum(
                run["participantCorrectSign"]["byMethod"][name]["correct"]
                for run in runs
                if run["participantCorrectSign"] is not None
            )
            rate = correct / eligible if eligible else None
            standard_error = (
                math.sqrt(rate * (1.0 - rate) / eligible)
                if eligible and rate is not None
                else None
            )
            participant_signal["byMethod"][name] = {
                "rate": rate,
                "standardError": standard_error,
            }

    return {
        "effectMultiple": multiplier,
        "plantedEffect": planted,
        "runs": len(runs),
        "p95ExcludesZero": bootstrap["p95ExcludesZero"],
        "p95ExcludesZeroStandardError": bootstrap[
            "p95ExcludesZeroStandardError"
        ],
        "pPositive": bootstrap["pPositive"],
        "pPositiveStandardError": bootstrap["pPositiveStandardError"],
        "pEquivalence": bootstrap["pEquivalence"],
        "pEquivalenceStandardError": bootstrap[
            "pEquivalenceStandardError"
        ],
        "meanRelativeChange": bootstrap["meanRelativeChange"],
        "meanCi95Low": bootstrap["meanCi95Low"],
        "methods": methods,
        "nOfOne": n_of_one,
        "participantCorrectSign": participant_signal,
    }


def format_rate(rate, standard_error):
    if rate is None:
        return "n/a"

    return f"{rate:.3f}+/-{standard_error:.3f}"


def method_summary_lines(cell):
    by_multiplier = {
        entry["effectMultiple"]: entry
        for entry in cell["byEffectMultiple"]
    }
    zero = by_multiplier[0.0]
    one = by_multiplier[1.0]
    lines = []

    for name in METHODS:
        zero_method = zero["methods"][name]
        one_method = one["methods"][name]
        line = (
            f"participants={cell['participantCount']} "
            f"sessions={cell['sessionsPerParticipant']} "
            f"trials={cell['trialsPerBlock']} {name} "
            f"p95_0x={format_rate(zero_method['p95ExcludesZero'], zero_method['p95ExcludesZeroStandardError'])} "
            f"p95_1x={format_rate(one_method['p95ExcludesZero'], one_method['p95ExcludesZeroStandardError'])} "
            f"eq_0x={format_rate(zero_method['pEquivalence'], zero_method['pEquivalenceStandardError'])} "
            f"eq_1x={format_rate(one_method['pEquivalence'], one_method['pEquivalenceStandardError'])}"
        )

        zero_signal = zero["participantCorrectSign"]
        one_signal = one["participantCorrectSign"]

        if zero_signal is not None:
            for label, signal in (("0x", zero_signal), ("1x", one_signal)):
                method = signal["byMethod"][name]
                line += (
                    f" participantCorrectSign_{label}="
                    f"{format_rate(method['rate'], method['standardError'])}"
                )

        lines.append(line)

    return lines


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
        "--sessions-per-participant",
        default="4,6,8,12",
        help="Comma-separated session counts per participant.",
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
    session_counts = parse_counts(
        args.sessions_per_participant, "--sessions-per-participant"
    )
    trial_counts = parse_counts(
        args.trials_per_block, "--trials-per-block"
    )

    tasks = []

    for participant_count in participant_counts:
        for sessions_per_participant in session_counts:
            for trials_per_block in trial_counts:
                for multiplier in EFFECT_MULTIPLIERS:
                    for index in range(args.seeds):
                        tasks.append(
                            (
                                participant_count,
                                sessions_per_participant,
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
        for sessions_per_participant in session_counts:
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

                unit_count = (
                    sessions_per_participant
                    if participant_count == 1
                    else participant_count
                )
                cell = {
                    "participantCount": participant_count,
                    "sessionsPerParticipant": sessions_per_participant,
                    "trialsPerBlock": trials_per_block,
                    "seedCount": args.seeds,
                    "minimumAttainableP": 2.0 / (2 ** unit_count),
                    "permutationPatterns": 2 ** unit_count,
                    "byEffectMultiple": by_effect,
                }
                results.append(cell)

                for line in method_summary_lines(cell):
                    print(line)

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
        "methods": list(METHODS),
        "criteria": {
            "p95ExcludesZero": "95% interval excludes zero",
            "pPositive": "relative effect at least the smallest effect and "
            "the 95% interval's lower bound above zero",
            "pEquivalence": "the 90% interval lies entirely within +/- the "
            "smallest effect of interest",
            "bootstrap": "registered hierarchical participant-then-session "
            "percentile bootstrap",
            "permutation": "exact two-sided sign-flip test over participant "
            "means (sessions for N-of-1); 95% and 90% shift intervals from "
            "the enumerated null",
            "tInterval": "hierarchical t interval on participant means "
            "(session-level t for N-of-1)",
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
