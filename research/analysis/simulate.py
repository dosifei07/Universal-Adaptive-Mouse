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

The config also fixes ``zeroEffectParticipantFraction``, the share of
participants whose true effect is exactly zero. Those participants can never
be right about an effect, so a per-person 95% interval that excludes zero is a
false per-person claim. Each method reports that rate, the share of runs with
at least one such claim, and the same rate after Holm correction across the
participants of a run.

``--methods`` selects which of ``bootstrap``, ``permutation`` and ``tInterval``
run. Without ``bootstrap`` no resampling happens at all and
``--bootstrap-iterations`` is neither required nor used, and the selected
methods produce identical numbers either way.

Usage:
    python3 research/analysis/simulate.py \\
        --config research/analysis/config.example.json \\
        --participants 1,3,6,9,12 --trials-per-block 48,96,192 \\
        --seeds 200 --methods tInterval,permutation \\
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

ZERO_EFFECT_KEY = "zeroEffectParticipantFraction"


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
    zero_effect_fraction=0.0,
):
    """Synthetic sessions: paired A/D blocks sharing participant/session noise.

    ``trials_per_block`` is the number of analysed trials. The generator also
    writes the protocol's first-16 adaptation trials, which the analysis
    excludes, so the analysed block has exactly that many trials.

    ``effect`` is the planted relative throughput change. Each participant's
    true effect is ``effect + N(0, participant_effect_sd)`` and may be negative.
    A ``zero_effect_fraction`` share of participants instead has a true effect
    of exactly zero; with the fraction at 0 no extra random draw is made, so
    the generated data and every reported number are unchanged.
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

        if zero_effect_fraction > 0.0 and rng.random() < zero_effect_fraction:
            # Exactly zero: any per-person claim about this participant is
            # false by construction, whatever the interval says.
            true_effect = 0.0
        else:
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
    """Percentile interval plus its two-sided bootstrap p-value."""
    rng = random.Random(seed)
    estimates = []

    for _ in range(iterations):
        sample = [
            values[rng.randrange(len(values))] for _ in range(len(values))
        ]
        estimates.append(mean(sample))

    estimates.sort()

    interval = [
        quantile(estimates, 0.025),
        quantile(estimates, 0.975),
    ]

    return interval, bootstrap_p_value(estimates)


def bootstrap_p_value(estimates):
    """Two-sided percentile-bootstrap p-value against a null of zero.

    Computed from estimates that were already drawn, so adding it consumes no
    random numbers and leaves every previously reported interval unchanged.
    """
    if not estimates:
        return 1.0

    below = sum(1 for value in estimates if value <= 0.0)
    above = sum(1 for value in estimates if value >= 0.0)
    p_value = 2.0 * min(below + 1, above + 1) / (len(estimates) + 1)

    return min(1.0, p_value)


def _beta_continued_fraction(a, b, x):
    """Lentz evaluation of the incomplete beta continued fraction."""
    max_iterations = 200
    epsilon = 3e-16
    tiny = 1e-300
    qab = a + b
    qap = a + 1.0
    qam = a - 1.0
    c = 1.0
    d = 1.0 - qab * x / qap

    if abs(d) < tiny:
        d = tiny

    d = 1.0 / d
    h = d

    for m in range(1, max_iterations + 1):
        m2 = 2 * m
        aa = m * (b - m) * x / ((qam + m2) * (a + m2))
        d = 1.0 + aa * d

        if abs(d) < tiny:
            d = tiny

        c = 1.0 + aa / c

        if abs(c) < tiny:
            c = tiny

        d = 1.0 / d
        h *= d * c
        aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2))
        d = 1.0 + aa * d

        if abs(d) < tiny:
            d = tiny

        c = 1.0 + aa / c

        if abs(c) < tiny:
            c = tiny

        d = 1.0 / d
        delta = d * c
        h *= delta

        if abs(delta - 1.0) < epsilon:
            break

    return h


def incomplete_beta(a, b, x):
    """Regularized incomplete beta function I_x(a, b)."""
    if x <= 0.0:
        return 0.0

    if x >= 1.0:
        return 1.0

    front = math.exp(
        math.lgamma(a + b)
        - math.lgamma(a)
        - math.lgamma(b)
        + a * math.log(x)
        + b * math.log1p(-x)
    )

    if x < (a + 1.0) / (a + b + 2.0):
        return front * _beta_continued_fraction(a, b, x) / a

    return 1.0 - front * _beta_continued_fraction(b, a, 1.0 - x) / b


def t_two_sided_p(values):
    """Two-sided p-value of the one-sample t test that the mean is zero."""
    if len(values) < 2:
        return 1.0

    degrees_of_freedom = len(values) - 1
    centre = mean(values)
    standard_error = statistics.stdev(values) / math.sqrt(len(values))

    if standard_error <= 0.0:
        return 0.0 if abs(centre) > 1e-15 else 1.0

    t_statistic = centre / standard_error

    return incomplete_beta(
        degrees_of_freedom / 2.0,
        0.5,
        degrees_of_freedom / (degrees_of_freedom + t_statistic * t_statistic),
    )


def holm_rejected(p_values, alpha=0.05):
    """Holm step-down rejection set over the participants of one run."""
    ordered = sorted(p_values.items(), key=lambda item: item[1])
    rejected = set()
    total = len(ordered)

    for index, (participant, p_value) in enumerate(ordered):
        if p_value <= alpha / (total - index):
            rejected.add(participant)
        else:
            break

    return rejected


def rate_with_standard_error(count, total):
    if not total:
        return None, None

    rate = count / total

    return rate, math.sqrt(rate * (1.0 - rate) / total)


def participant_session_intervals(pairs, iterations, seed, selected_methods):
    """Per-participant 95% intervals and p-values, per selected method."""
    grouped = {}

    for pair in pairs:
        grouped.setdefault(pair["participantId"], []).append(
            pair["difference"]
        )

    intervals = {}

    for index, (participant, differences) in enumerate(sorted(grouped.items())):
        by_method = {}

        if "bootstrap" in selected_methods:
            interval, p_value = bootstrap_session_interval(
                differences, iterations, seed + index
            )
            by_method["bootstrap"] = {
                "interval": interval,
                "pValue": p_value,
            }

        if "permutation" in selected_methods:
            _observed, p_value, interval95, _interval90 = exact_sign_flip(
                differences
            )
            by_method["permutation"] = {
                "interval": interval95,
                "pValue": p_value,
            }

        if "tInterval" in selected_methods:
            by_method["tInterval"] = {
                "interval": t_interval(differences, 0.95),
                "pValue": t_two_sided_p(differences),
            }

        intervals[participant] = by_method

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


def zero_effect_multiplicity(
    participants,
    true_effects,
    participant_intervals,
    methods,
    selected_methods,
):
    """False per-person claims among participants whose truth is exactly zero.

    A claim is a participant-level 95% interval that excludes zero. Holm
    correction runs across that run's participants only; with a single
    participant there is one hypothesis and Holm equals the unadjusted
    decision, so no p-value machinery is needed.
    """
    exactly_zero = [
        participant
        for participant in participants
        if abs(true_effects.get(participant, 0.0)) <= 1e-12
    ]
    by_method = {}

    for name in selected_methods:
        if participant_intervals is None:
            claim = len(exactly_zero) == 1 and interval_excludes_zero(
                methods[name]["ci95"]
            )
            by_method[name] = {
                "falseClaims": 1 if claim else 0,
                "anyClaim": claim,
                "holmFalseClaims": 1 if claim else 0,
            }
            continue

        claims = {
            participant: interval_excludes_zero(
                participant_intervals[participant][name]["interval"]
            )
            for participant in exactly_zero
        }
        rejected = holm_rejected(
            {
                participant: participant_intervals[participant][name][
                    "pValue"
                ]
                for participant in participants
            }
        )
        by_method[name] = {
            "falseClaims": sum(1 for claim in claims.values() if claim),
            "anyClaim": any(claims.values()),
            "holmFalseClaims": sum(
                1
                for participant in exactly_zero
                if participant in rejected
            ),
        }

    return {"participants": len(exactly_zero), "byMethod": by_method}


def run_once(raw, warm_up, iterations, seed, selected_methods):
    true_effects = {}

    for row in raw:
        true_effects.setdefault(
            row["participantId"], row.get("simulatedTrueEffect", 0.0)
        )

    rows, _excluded, block_totals = analyze.normalise(raw, warm_up)
    metrics = analyze.block_metrics(rows, block_totals)
    pairs = analyze.condition_effect(metrics, "a", "d")

    if not pairs:
        raise SystemExit("simulation produced no paired A/D sessions")

    scale = baseline_scale(pairs)
    methods = {}

    if "permutation" in selected_methods:
        permutation_effect, permutation_p, permutation95, permutation90 = (
            exact_sign_flip(comparison_units(pairs))
        )
        methods["permutation"] = {
            "relative": permutation_effect / scale if scale else 0.0,
            "ci95": relative_interval(permutation95, scale),
            "ci90": relative_interval(permutation90, scale),
            "pValue": permutation_p,
        }

    if "tInterval" in selected_methods:
        t_effect, t95, t90 = t_intervals(pairs)
        methods["tInterval"] = {
            "relative": t_effect / scale if scale else 0.0,
            "ci95": relative_interval(t95, scale),
            "ci90": relative_interval(t90, scale),
        }

    if "bootstrap" in selected_methods:
        primary = analyze.describe_effect(pairs, iterations, seed)
        methods["bootstrap"] = {
            "relative": primary["meanRelativeChange"],
            "ci95": primary["relativeConfidenceInterval95"],
            "ci90": primary["relativeConfidenceInterval90"],
        }

    participants = sorted({pair["participantId"] for pair in pairs})
    n_of_one = None
    participant_signal = None
    participant_intervals = None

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
        participant_intervals = participant_session_intervals(
            pairs, iterations, seed, selected_methods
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
                            participant_intervals[participant][name][
                                "interval"
                            ],
                            true_effects[participant],
                        )
                    )
                }
                for name in selected_methods
            },
        }

    return {
        "methods": methods,
        "nOfOne": n_of_one,
        "participantCorrectSign": participant_signal,
        "zeroEffectMultiplicity": zero_effect_multiplicity(
            participants,
            true_effects,
            participant_intervals,
            methods,
            selected_methods,
        ),
    }


def interval_excludes_zero(interval):
    return interval[0] > 1e-12 or interval[1] < -1e-12


def excludes_zero(run):
    return interval_excludes_zero(run["ci95"])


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
        zero_effect_fraction,
        selected_methods,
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
        zero_effect_fraction,
    )

    return run_once(raw, warm_up, iterations, seed, selected_methods)


def summarize(multiplier, planted, runs, smallest, selected_methods):
    methods = {}

    for name in selected_methods:
        selected = [run["methods"][name] for run in runs]
        p95, p95_se = proportion(
            [excludes_zero(run) for run in selected]
        )
        positive, positive_se = proportion(
            [is_positive(run, smallest) for run in selected]
        )
        equivalence, equivalence_se = proportion(
            [is_equivalent(run, smallest) for run in selected]
        )
        zero_entries = [run["zeroEffectMultiplicity"] for run in runs]
        zero_participants = sum(
            entry["participants"] for entry in zero_entries
        )
        false_claims = sum(
            entry["byMethod"][name]["falseClaims"] for entry in zero_entries
        )
        holm_claims = sum(
            entry["byMethod"][name]["holmFalseClaims"]
            for entry in zero_entries
        )
        false_claim_rate, false_claim_se = rate_with_standard_error(
            false_claims, zero_participants
        )
        holm_rate, holm_se = rate_with_standard_error(
            holm_claims, zero_participants
        )
        any_claim, any_claim_se = proportion(
            [entry["byMethod"][name]["anyClaim"] for entry in zero_entries]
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
            "zeroEffectParticipantCount": zero_participants,
            "zeroEffectPerPersonFalseClaimRate": false_claim_rate,
            "zeroEffectPerPersonFalseClaimRateStandardError": (
                false_claim_se
            ),
            "zeroEffectAnyFalseClaimRunShare": any_claim,
            "zeroEffectAnyFalseClaimRunShareStandardError": any_claim_se,
            "zeroEffectHolmPerPersonFalseClaimRate": holm_rate,
            "zeroEffectHolmPerPersonFalseClaimRateStandardError": holm_se,
        }

    bootstrap = methods.get("bootstrap") or {}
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

        for name in selected_methods:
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

        for name in selected_methods:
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
        "p95ExcludesZero": bootstrap.get("p95ExcludesZero"),
        "p95ExcludesZeroStandardError": bootstrap.get(
            "p95ExcludesZeroStandardError"
        ),
        "pPositive": bootstrap.get("pPositive"),
        "pPositiveStandardError": bootstrap.get("pPositiveStandardError"),
        "pEquivalence": bootstrap.get("pEquivalence"),
        "pEquivalenceStandardError": bootstrap.get(
            "pEquivalenceStandardError"
        ),
        "meanRelativeChange": bootstrap.get("meanRelativeChange"),
        "meanCi95Low": bootstrap.get("meanCi95Low"),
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

    if not by_multiplier:
        return []

    zero = by_multiplier.get(0.0, by_multiplier[min(by_multiplier)])
    reference = by_multiplier.get(
        1.0, by_multiplier[max(by_multiplier)]
    )
    reference_label = "1x" if 1.0 in by_multiplier else (
        f"{reference['effectMultiple']:g}x"
    )
    lines = []

    for name in [name for name in METHODS if name in zero["methods"]]:
        zero_method = zero["methods"][name]
        one_method = reference["methods"][name]
        line = (
            f"participants={cell['participantCount']} "
            f"sessions={cell['sessionsPerParticipant']} "
            f"trials={cell['trialsPerBlock']} {name} "
            f"p95_0x={format_rate(zero_method['p95ExcludesZero'], zero_method['p95ExcludesZeroStandardError'])} "
            f"p95_{reference_label}={format_rate(one_method['p95ExcludesZero'], one_method['p95ExcludesZeroStandardError'])} "
            f"eq_0x={format_rate(zero_method['pEquivalence'], zero_method['pEquivalenceStandardError'])} "
            f"eq_{reference_label}={format_rate(one_method['pEquivalence'], one_method['pEquivalenceStandardError'])}"
        )

        zero_signal = zero["participantCorrectSign"]
        one_signal = reference["participantCorrectSign"]

        if zero_signal is not None:
            for label, signal in (("0x", zero_signal), (reference_label, one_signal)):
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


def parse_methods(value):
    names = [item.strip() for item in value.split(",") if item.strip()]

    if not names:
        raise SystemExit(
            "--methods must name at least one of " + ", ".join(METHODS)
        )

    unknown = [name for name in names if name not in METHODS]

    if unknown:
        raise SystemExit(
            "--methods has unknown names: " + ", ".join(unknown)
        )

    return tuple(name for name in METHODS if name in names)


def parse_effect_multiples(value):
    if value is None:
        return EFFECT_MULTIPLIERS

    try:
        multiples = tuple(
            float(item.strip()) for item in value.split(",") if item.strip()
        )
    except ValueError as error:
        raise SystemExit(
            "--effect-multiples must be a comma-separated list of numbers"
        ) from error

    if not multiples:
        raise SystemExit("--effect-multiples must not be empty")

    if any(not math.isfinite(x) or x < 0 for x in multiples):
        raise SystemExit(
            "--effect-multiples must be finite and non-negative"
        )

    return multiples


def read_simulation_terms(config):
    missing = [key for key in NOISE_KEYS if key not in config]

    if missing:
        raise SystemExit("config is missing: " + ", ".join(missing))

    for key in (DRIFT_KEY, ZERO_EFFECT_KEY):
        if key not in config:
            raise SystemExit(f"config is missing: {key}")

    noise = tuple(float(config[key]) for key in NOISE_KEYS)

    if any(not math.isfinite(value) or value < 0 for value in noise):
        raise SystemExit(
            "simulation noise and participant-effect SDs must be finite and "
            "non-negative"
        )

    drift = float(config[DRIFT_KEY])

    if not math.isfinite(drift):
        raise SystemExit("the A′ drift term must be finite")

    zero_effect_fraction = float(config[ZERO_EFFECT_KEY])

    if not math.isfinite(zero_effect_fraction) or not (
        0.0 <= zero_effect_fraction <= 1.0
    ):
        raise SystemExit(
            f"{ZERO_EFFECT_KEY} must be a share between 0 and 1"
        )

    return noise, drift, zero_effect_fraction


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
    parser.add_argument(
        "--methods",
        default="tInterval,permutation",
        help="Comma list from " + ", ".join(METHODS) + ".",
    )
    parser.add_argument(
        "--bootstrap-iterations",
        type=int,
        default=None,
        help="Resampling draws; needed only when bootstrap is selected "
        "(default 500).",
    )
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
    parser.add_argument(
        "--effect-multiples",
        default=None,
        help="Comma-separated planted effects as multiples of the smallest "
        "effect. Defaults to " + ",".join(str(x) for x in EFFECT_MULTIPLIERS)
        + ". Use this for a power curve at effects above the smallest effect.",
    )

    args = parser.parse_args(argv)
    selected_methods = parse_methods(args.methods)
    effect_multiples = parse_effect_multiples(args.effect_multiples)

    if args.seeds <= 0 or args.jobs <= 0:
        raise SystemExit("--seeds and --jobs must be positive")

    if "bootstrap" in selected_methods:
        if args.bootstrap_iterations is None:
            iterations = 500
        elif args.bootstrap_iterations <= 0:
            raise SystemExit("--bootstrap-iterations must be positive")
        else:
            iterations = args.bootstrap_iterations
    else:
        # Bootstrap is not selected, so no resampling runs at all and the
        # flag is not required even when it is absent.
        iterations = None

    with open(args.config, "r", encoding="utf-8") as handle:
        config = json.load(handle)

    for key in ("warmUpTrialsPerBlock", "bootstrapSeed"):
        if key not in config:
            raise SystemExit(f"config is missing: {key}")

    noise, drift, zero_effect_fraction = read_simulation_terms(config)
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
                for multiplier in effect_multiples:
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
                                zero_effect_fraction,
                                selected_methods,
                            )
                        )

    runs = run_tasks(tasks, args.jobs)
    position = 0
    results = []

    for participant_count in participant_counts:
        for sessions_per_participant in session_counts:
            for trials_per_block in trial_counts:
                by_effect = []

                for multiplier in effect_multiples:
                    seed_runs = runs[position : position + args.seeds]
                    position += args.seeds
                    by_effect.append(
                        summarize(
                            multiplier,
                            smallest * multiplier,
                            seed_runs,
                            smallest,
                            selected_methods,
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
        "bootstrapIterations": iterations,
        "bootstrapSeedBase": base_seed,
        "zeroEffectParticipantFraction": zero_effect_fraction,
        "smallestEffectOfInterestThroughput": smallest,
        "effectMultipliers": list(effect_multiples),
        "noiseStandardDeviations": {
            "participant": noise[0],
            "session": noise[1],
            "trial": noise[2],
            "participantEffect": noise[3],
            "sessionCondition": noise[4],
            "block": noise[5],
        },
        "driftAprimeRelativeChange": drift,
        "methods": list(selected_methods),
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
            "zeroEffectPerPersonFalseClaimRate": "share of exactly-zero "
            "participants whose own 95% interval excludes zero, pooled over "
            "runs",
            "zeroEffectAnyFalseClaimRunShare": "share of runs with at least "
            "one exactly-zero participant falsely claimed",
            "zeroEffectHolmPerPersonFalseClaimRate": "the same per-person "
            "claim rate after Holm correction across the participants of "
            "each run",
            "topLevelRates": "the top-level p95ExcludesZero, pPositive, "
            "pEquivalence and mean fields duplicate the bootstrap method and "
            "are null when bootstrap is not selected",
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
