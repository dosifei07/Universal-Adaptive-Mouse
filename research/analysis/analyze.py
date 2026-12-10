#!/usr/bin/env python3
"""Offline analysis for the UAM v0.4 protocol (sections 8, 9 and 15).

Standard library only. Reads canonical training data (one or more JSON files, a
directory, or a bare observation array), applies the protocol's warm-up
exclusion, and writes a JSON report.

Usage:
    python3 research/analysis/analyze.py \\
        --input research/analysis/fixtures/known_effect.json \\
        --config research/analysis/config.example.json \\
        --output /tmp/report.json

The config file is mandatory: it holds the protocol's [DECISION] values, so no
effect size, regression limit or stability threshold is hard-coded here. See
README.md in this directory.
"""

from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
import math
import os
import random
import statistics
import sys

SECTORS = 8
CONDITIONS = {"a", "b", "c", "d", "n"}
REGISTRATION_MARKER = os.path.join(
    "docs", "research", "v0.4-registration.json"
)


# ---------------------------------------------------------------- loading


def _iter_json(paths):
    for path in paths:
        if os.path.isdir(path):
            for root, _dirs, files in os.walk(path):
                for name in sorted(files):
                    if name.endswith(".json"):
                        yield os.path.join(root, name)
        else:
            yield path


REQUIRED_OBSERVATION_FIELDS = (
    "participantId",
    "sessionId",
    "directionDegrees",
)


def _required_field_missing(field, value):
    if field == "directionDegrees":
        return isinstance(value, bool) or not isinstance(value, (int, float))
    return not isinstance(value, str) or not value.strip()


def validate_observation(path, index, observation):
    """Refuse data that cannot be attributed or placed in a sector."""
    if not isinstance(observation, dict):
        raise SystemExit(f"{path}: observation {index} is not a JSON object")

    missing = [
        field
        for field in REQUIRED_OBSERVATION_FIELDS
        if _required_field_missing(field, observation.get(field))
    ]

    if missing:
        raise SystemExit(
            f"{path}: observation {index} is missing required field(s): "
            + ", ".join(missing)
        )


def _document_defaults(payload):
    """Values a canonical document may carry once for all of its rows."""
    if not isinstance(payload, dict):
        return {}

    return {
        "participantId": payload.get("participantId"),
        "sessionId": payload.get("sourceSessionId") or payload.get("sessionId"),
    }


def load_observations(paths):
    documents = 0
    excluded_documents = 0
    observations = []

    for path in _iter_json(paths):
        with open(path, "r", encoding="utf-8") as handle:
            payload = json.load(handle)

        documents += 1

        if isinstance(payload, list):
            rows = payload
            document_excluded = False
        elif isinstance(payload, dict) and isinstance(
            payload.get("observations"), list
        ):
            rows = payload["observations"]
            document_excluded = bool(payload.get("exclusionReason"))
        else:
            raise SystemExit(f"no observations found in {path}")

        defaults = _document_defaults(payload)
        kept = []

        for index, raw in enumerate(rows):
            observation = raw

            if isinstance(raw, dict):
                observation = dict(raw)

                for field, value in defaults.items():
                    if value and not observation.get(field):
                        observation[field] = value

            # Every recorded observation must be attributable and placeable in
            # a sector, including one that is tagged for exclusion: a default
            # would hide an incomplete export.
            validate_observation(path, index, observation)

            if not document_excluded and not observation.get("exclusionReason"):
                kept.append(observation)

        if document_excluded:
            # The session is tagged for exclusion. Keep the document on disk but
            # never let its rows enter the analysis.
            excluded_documents += 1

        observations.extend(kept)

    return documents, excluded_documents, observations


def _enum(value, default):
    return (value or default).lower()


def sha256_file(path):
    digest = hashlib.sha256()

    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(65536), b""):
            digest.update(chunk)

    return digest.hexdigest()


def find_registration_marker(script_path):
    directory = os.path.dirname(os.path.abspath(script_path))

    while True:
        candidate = os.path.join(directory, REGISTRATION_MARKER)

        if os.path.isfile(candidate):
            return candidate

        parent = os.path.dirname(directory)

        if parent == directory:
            return None

        directory = parent


def resolve_fixture_path(marker_path, fixture_path):
    if os.path.isabs(fixture_path):
        return fixture_path

    marker_dir = os.path.dirname(os.path.abspath(marker_path))
    repo_root = os.path.dirname(os.path.dirname(marker_dir))

    return os.path.join(repo_root, fixture_path)


def verify_registration(marker_path, script_path, config_path):
    """Verify the script, config and fixtures against the marker, if present."""
    if marker_path is None:
        return {
            "status": "UNVERIFIED",
            "reason": (
                "No registration marker found; the analysis is running on "
                "synthetic or unregistered data."
            ),
            "checks": [],
        }

    if not os.path.isfile(marker_path):
        raise SystemExit(
            f"registration marker not found: {marker_path}"
        )

    with open(marker_path, "r", encoding="utf-8") as handle:
        marker = json.load(handle)

    checks = []

    def check(label, expected, path):
        if not os.path.isfile(path):
            raise SystemExit(f"registered file not found: {path}")

        actual = sha256_file(path)
        ok = (
            isinstance(expected, str)
            and len(expected) == 64
            and actual == expected.lower()
        )
        checks.append(
            {
                "name": label,
                "path": os.path.abspath(path),
                "expectedSha256": expected,
                "actualSha256": actual,
                "ok": ok,
            }
        )
        return ok

    ok = check(
        "analysis script",
        marker.get("analysisScriptSha256"),
        script_path,
    )
    ok = check(
        "analysis config",
        marker.get("analysisConfigSha256"),
        config_path,
    ) and ok

    fixtures = marker.get("fixturesSha256")

    if not isinstance(fixtures, dict) or not fixtures:
        raise SystemExit(
            "the registration marker has no fixturesSha256 entries"
        )

    for fixture_path, expected in fixtures.items():
        ok = check(
            f"fixture {fixture_path}",
            expected,
            resolve_fixture_path(marker_path, fixture_path),
        ) and ok

    if not ok:
        failed = [item["name"] for item in checks if not item["ok"]]
        raise SystemExit(
            "registration marker mismatch: " + ", ".join(failed)
        )

    return {
        "status": "verified",
        "markerPath": os.path.abspath(marker_path),
        "checks": checks,
    }


def normalise(observations, warm_up_trials):
    """Adds participant/condition keys, drops warm-ups and the first N trials."""
    rows = []

    for observation in observations:
        condition = _enum(observation.get("condition"), "a")
        phase = _enum(observation.get("studyPhase"), "calibration")

        if condition not in CONDITIONS:
            raise SystemExit(f"unknown condition: {condition}")

        row = dict(observation)
        row["condition"] = condition
        row["studyPhase"] = phase
        row["participantId"] = observation["participantId"].strip()
        row["sessionId"] = observation["sessionId"].strip()
        row["isWarmUp"] = bool(observation.get("isWarmUp", False))
        row["isReturnToBaseline"] = bool(
            observation.get("isReturnToBaseline", False)
        )
        row["blockIndex"] = int(observation.get("blockIndex") or 0)
        row["trialIndex"] = int(observation.get("trialIndex") or 0)
        rows.append(row)

    scored = []
    excluded = 0

    blocks = {}
    for row in rows:
        key = (
            row["participantId"],
            row.get("sessionId", ""),
            row["blockIndex"],
            row["condition"],
            row["isReturnToBaseline"],
        )
        blocks.setdefault(key, []).append(row)

    totals = {key: len(block_rows) for key, block_rows in blocks.items()}

    for key, block_rows in blocks.items():
        block_rows.sort(key=lambda x: (x["trialIndex"], x.get("timestampUtc", "")))
        candidates = [x for x in block_rows if not x["isWarmUp"]]
        skipped = candidates[:warm_up_trials]
        excluded += len(block_rows) - (len(candidates) - len(skipped))
        scored.extend(candidates[len(skipped) :])

    return scored, excluded, totals


# ------------------------------------------------------------- statistics


def mean(values):
    return statistics.fmean(values) if values else 0.0


def variability(values):
    return statistics.pvariance(values) if len(values) > 1 else 0.0


def icc_one_way(groups):
    groups = [group for group in groups if len(group) > 1]

    if len(groups) < 2:
        return 0.0

    grand = mean([value for group in groups for value in group])
    k = len(groups)
    n = sum(len(group) for group in groups)
    between = sum(
        len(group) * (mean(group) - grand) ** 2 for group in groups
    ) / (k - 1)
    within = (
        sum(
            sum((value - mean(group)) ** 2 for value in group)
            for group in groups
        )
        / (n - k)
        if n > k
        else 0.0
    )
    size = n / k
    denominator = between + (size - 1) * within

    if denominator <= 0:
        return 0.0

    return max(0.0, min(1.0, (between - within) / denominator))


def bootstrap_interval(values, seed, iterations, alpha=0.05):
    """Percentile bootstrap interval of the mean."""
    if not values:
        return [0.0, 0.0]

    rng = random.Random(seed)
    means = []
    size = len(values)

    for _ in range(iterations):
        sample = [values[rng.randrange(size)] for _ in range(size)]
        means.append(statistics.fmean(sample))

    means.sort()
    low = means[int((alpha / 2) * (len(means) - 1))]
    high = means[int((1 - alpha / 2) * (len(means) - 1))]
    return [low, high]


def trial_throughput(observation):
    distance = observation.get("targetDistancePixels")
    movement = observation.get("acquisitionTimeMs") or 0
    diameter = observation.get("targetDiameterPixels") or 1

    if not distance or distance <= 0 or movement <= 0:
        return None

    error = (observation.get("signedErrorRatio") or 0.0) * distance
    return {
        "distance": distance,
        "movement": movement,
        "error": error,
        "diameter": diameter if diameter > 0 else 1,
    }


def block_throughput(rows):
    geometry = [
        item for item in (trial_throughput(row) for row in rows) if item
    ]

    if not geometry:
        return 0.0

    distance = mean([item["distance"] for item in geometry])
    errors = [item["error"] for item in geometry]
    centre = mean(errors)
    spread = math.sqrt(
        sum((value - centre) ** 2 for value in errors) / len(errors)
    )
    width = max(
        4.133 * spread,
        min(item["diameter"] for item in geometry),
    )
    difficulty = math.log2(distance / width + 1)
    movement = mean([item["movement"] for item in geometry])

    return difficulty / (movement / 1000.0) if movement > 0 else 0.0


def block_metrics(rows, totals=None):
    """One metrics dict per participant/session/block/condition."""
    grouped = {}
    for row in rows:
        key = (
            row["participantId"],
            row["sessionId"],
            row["blockIndex"],
            row["condition"],
            row["isReturnToBaseline"],
        )
        grouped.setdefault(key, []).append(row)

    result = {}

    for key, block_rows in grouped.items():
        result[key] = {
            # trialCount covers every recorded row of the block; scoredCount is
            # what survives the 9.2 adaptation trim and feeds the metrics.
            "trialCount": (
                totals[key] if totals and key in totals else len(block_rows)
            ),
            "scoredCount": len(block_rows),
            "throughput": block_throughput(block_rows),
            "movementTime": mean([x.get("acquisitionTimeMs", 0.0) for x in block_rows]),
            "hitRate": mean([1.0 if x.get("hit") else 0.0 for x in block_rows]),
            "absoluteError": mean(
                [abs(x.get("signedErrorRatio", 0.0)) for x in block_rows]
            ),
            "rows": block_rows,
        }

    return result


def sector_of(degrees):
    normalised = (float(degrees) % 360.0 + 360.0) % 360.0
    return int((normalised + 22.5) // 45.0) % SECTORS


# --------------------------------------------------------------- section 8


def directional_stability(rows, config):
    required = int(config["stabilitySignSessionsRequired"])
    minimum_icc = float(config["stabilityMinimumIcc"])
    iterations = int(config["bootstrapIterations"])
    seed = int(config["bootstrapSeed"])

    by_participant = {}
    for row in rows:
        if row["condition"] != "a":
            continue
        by_participant.setdefault(row["participantId"], {}).setdefault(
            sector_of(row["directionDegrees"]), {}
        ).setdefault(row["sessionId"], []).append(
            row.get("signedErrorRatio", 0.0)
        )

    results = []

    for participant, sectors in sorted(by_participant.items()):
        for sector, sessions in sorted(sectors.items()):
            means = [mean(values) for values in sessions.values()]
            signs = {1 if value > 0 else -1 for value in means if value != 0}
            interval = session_t_interval(means, 0.95)
            groups = [values for values in sessions.values() if len(values) > 1]
            icc = icc_one_way(groups)
            stable = (
                len(means) >= required
                and len(signs) == 1
                and icc >= minimum_icc
                and (interval[0] > 0 or interval[1] < 0)
            )

            results.append(
                {
                    "participantId": participant,
                    "sector": sector,
                    "sessionCount": len(means),
                    "meanSignedErrorRatio": mean(means),
                    "signConsistent": len(signs) == 1,
                    "icc": icc,
                    "confidenceInterval95": interval,
                    "stable": stable,
                }
            )

    return {
        "stableSectorCount": sum(1 for item in results if item["stable"]),
        "buckets": results,
    }


def variance_components(rows):
    cells = {}
    for row in rows:
        if row["condition"] != "a":
            continue
        key = (row["participantId"], sector_of(row["directionDegrees"]))
        cells.setdefault(key, []).append(row.get("signedErrorRatio", 0.0))

    if not cells:
        return {"systematic": 0.0, "residual": 0.0, "ratio": 0.0}

    cell_means = [mean(values) for values in cells.values()]
    systematic = variability(cell_means)
    residual = mean([variability(values) for values in cells.values()])
    ratio = systematic / residual if residual > 0 else 0.0

    return {
        "systematic": systematic,
        "residual": residual,
        "ratio": ratio,
        "cellCount": len(cells),
    }


def speed_dependence(rows, config):
    slow_upper = float(config["slowSpeedUpperBound"])
    fast_lower = float(config["fastSpeedLowerBound"])
    iterations = int(config["bootstrapIterations"])
    seed = int(config["bootstrapSeed"])

    by_participant = {}
    for row in rows:
        if row["condition"] != "a":
            continue
        speed = row.get("speedPixelsPerSecond") or 0.0
        band = "slow" if speed < slow_upper else "fast" if speed >= fast_lower else "medium"
        entry = by_participant.setdefault(row["participantId"], {"slow": [], "fast": []})
        if band in entry:
            entry[band].append(row.get("signedErrorRatio", 0.0))

    results = []
    for participant, bands in sorted(by_participant.items()):
        if not bands["slow"] or not bands["fast"]:
            continue
        difference = mean(bands["fast"]) - mean(bands["slow"])
        interval = bootstrap_interval(
            [value - mean(bands["slow"]) for value in bands["fast"]],
            seed,
            iterations,
        )
        results.append(
            {
                "participantId": participant,
                "slowestMeanSignedErrorRatio": mean(bands["slow"]),
                "fastestMeanSignedErrorRatio": mean(bands["fast"]),
                "difference": difference,
                "confidenceInterval95": interval,
                "differs": interval[0] > 0 or interval[1] < 0,
            }
        )

    return {"buckets": results}


# --------------------------------------------------------------- section 9


def condition_effect(metrics, from_condition, to_condition):
    """9.2 step 1: one paired difference per session containing both blocks.

    A session with more than one scored block of a condition averages its block
    throughputs; the scored A block excludes A′ (the return-to-baseline flag).
    The block rows are kept for the N-of-1 trial-level resampling.
    """
    sessions = {}

    for (participant, session, _block, condition, _return), item in metrics.items():
        if _return or condition not in (from_condition, to_condition):
            continue

        entry = sessions.setdefault(
            (participant, session),
            {"baseline": [], "value": [], "baselineBlocks": [], "valueBlocks": []},
        )

        if condition == from_condition:
            entry["baseline"].append(item["throughput"])
            entry["baselineBlocks"].append(item["rows"])
        else:
            entry["value"].append(item["throughput"])
            entry["valueBlocks"].append(item["rows"])

    pairs = []

    for (participant, session), entry in sorted(sessions.items()):
        if not entry["baseline"] or not entry["value"]:
            continue

        baseline = mean(entry["baseline"])
        value = mean(entry["value"])

        if baseline <= 0:
            continue

        pairs.append(
            {
                "participantId": participant,
                "sessionId": session,
                "baseline": baseline,
                "value": value,
                "difference": value - baseline,
                "relative": (value - baseline) / baseline,
                "baselineBlocks": entry["baselineBlocks"],
                "valueBlocks": entry["valueBlocks"],
            }
        )

    return pairs


def percentile_interval(values, alpha):
    """Percentile interval from an already sorted bootstrap distribution."""
    if not values:
        return [0.0, 0.0]

    low = values[int((alpha / 2) * (len(values) - 1))]
    high = values[int((1 - alpha / 2) * (len(values) - 1))]
    return [low, high]


def participant_means(pairs):
    grouped = {}
    for pair in pairs:
        grouped.setdefault(pair["participantId"], []).append(pair["difference"])

    return {
        participant: mean(differences)
        for participant, differences in grouped.items()
    }


# Two-sided Student t critical values (95% and 90%) for the degrees of freedom
# the registered N-of-1 design can reach. Above 30 the normal quantile is used.
T_CRITICAL = {
    0.95: {
        1: 12.706, 2: 4.303, 3: 3.182, 4: 2.776, 5: 2.571, 6: 2.447,
        7: 2.365, 8: 2.306, 9: 2.262, 10: 2.228, 11: 2.201, 12: 2.179,
        13: 2.160, 14: 2.145, 15: 2.131, 16: 2.120, 17: 2.110, 18: 2.101,
        19: 2.093, 20: 2.086, 21: 2.080, 22: 2.074, 23: 2.069, 24: 2.064,
        25: 2.060, 26: 2.056, 27: 2.052, 28: 2.048, 29: 2.045, 30: 2.042,
    },
    0.90: {
        1: 6.314, 2: 2.920, 3: 2.353, 4: 2.132, 5: 2.015, 6: 1.943,
        7: 1.895, 8: 1.860, 9: 1.833, 10: 1.812, 11: 1.796, 12: 1.782,
        13: 1.771, 14: 1.761, 15: 1.753, 16: 1.746, 17: 1.740, 18: 1.734,
        19: 1.729, 20: 1.725, 21: 1.721, 22: 1.717, 23: 1.714, 24: 1.711,
        25: 1.708, 26: 1.706, 27: 1.703, 28: 1.701, 29: 1.699, 30: 1.697,
    },
}


def t_critical(level, degrees_of_freedom):
    if degrees_of_freedom <= 0:
        return float("inf")
    table = T_CRITICAL[level]
    if degrees_of_freedom in table:
        return table[degrees_of_freedom]
    return 1.960 if level == 0.95 else 1.645


def session_t_interval(values, level=0.95):
    """Registered 9.2 sensitivity/primary: Student t interval on the units."""
    if len(values) < 2:
        return [0.0, 0.0]

    centre = mean(values)
    spread = statistics.stdev(values)
    standard_error = spread / math.sqrt(len(values))
    critical = t_critical(level, len(values) - 1)
    half_width = critical * standard_error
    return [centre - half_width, centre + half_width]


def decision_units(pairs):
    """One value per analysis unit: sessions for N-of-1, else participants."""
    participants = sorted(
        {pair["participantId"] for pair in pairs}
    )

    if len(participants) == 1:
        return [pair["difference"] for pair in pairs]

    per_participant = participant_means(pairs)
    return [per_participant[participant] for participant in participants]


def exact_sign_flip(values):
    """Exact two-sided sign-flip permutation p over the decision units."""
    size = len(values)

    if size == 0:
        return 1.0, 0

    patterns = 1 << size
    observed = abs(mean(values))
    at_least = 0

    for mask in range(patterns):
        flipped = [
            -value if (mask >> index) & 1 else value
            for index, value in enumerate(values)
        ]
        if abs(mean(flipped)) >= observed - 1e-12:
            at_least += 1

    return at_least / patterns, patterns


def hierarchical_effect(pairs):
    """Mean of participant means; each participant contributes equally."""
    per_participant = participant_means(pairs)
    return mean(list(per_participant.values()))


def hierarchical_bootstrap(pairs, iterations, seed):
    """9.2: resample participants, then that participant's sessions."""
    grouped = {}
    for pair in pairs:
        grouped.setdefault(pair["participantId"], []).append(pair)

    participants = sorted(grouped)

    if not participants:
        return []

    rng = random.Random(seed)
    effects = []

    for _ in range(iterations):
        participants_sample = [
            participants[rng.randrange(len(participants))]
            for _ in range(len(participants))
        ]
        participant_effects = []

        for participant in participants_sample:
            sessions = grouped[participant]
            session_sample = [
                sessions[rng.randrange(len(sessions))]
                for _ in range(len(sessions))
            ]
            participant_effects.append(
                mean([session["difference"] for session in session_sample])
            )

        effects.append(mean(participant_effects))

    effects.sort()
    return effects


def resample_trials(blocks, rng):
    """Resample trials within each block, preserving the block structure."""
    sampled = []

    for block in blocks:
        if not block:
            continue

        sampled.extend(
            block[rng.randrange(len(block))] for _ in range(len(block))
        )

    return sampled


def n_of_one_bootstrap(pairs, iterations, seed):
    """9.2 N-of-1: resample sessions, then trials within their blocks."""
    if not pairs:
        return []

    rng = random.Random(seed)
    effects = []

    for _ in range(iterations):
        sessions = [
            pairs[rng.randrange(len(pairs))] for _ in range(len(pairs))
        ]
        differences = []

        for session in sessions:
            baseline = resample_trials(
                session["baselineBlocks"], rng
            )
            adjusted = resample_trials(session["valueBlocks"], rng)
            differences.append(
                block_throughput(adjusted) - block_throughput(baseline)
            )

        effects.append(mean(differences))

    effects.sort()
    return effects


def describe_effect(pairs, iterations, seed):
    """9.2 paired-session effect with t, permutation and bootstrap intervals."""
    absolute_mean = hierarchical_effect(pairs)
    per_participant = participant_means(pairs)
    baseline_mean = mean(
        [
            mean(
                [
                    pair["baseline"]
                    for pair in pairs
                    if pair["participantId"] == participant
                ]
            )
            for participant in per_participant
        ]
    )

    effects = hierarchical_bootstrap(pairs, iterations, seed)
    interval95 = percentile_interval(effects, 0.05)
    interval90 = percentile_interval(effects, 0.10)
    relative_mean = absolute_mean / baseline_mean if baseline_mean else 0.0

    participants = sorted(per_participant)
    n_of_one = len(participants) == 1
    n_of_one_effects = (
        n_of_one_bootstrap(pairs, iterations, seed) if n_of_one else []
    )

    units = decision_units(pairs)
    t95 = session_t_interval(units, 0.95)
    t90 = session_t_interval(units, 0.90)
    permutation_p, permutation_patterns = exact_sign_flip(units)

    def relative(interval):
        if not baseline_mean:
            return [0.0, 0.0]
        return [interval[0] / baseline_mean, interval[1] / baseline_mean]

    return {
        "pairCount": len(pairs),
        "sessionCount": len(pairs),
        "participantCount": len(participants),
        "meanThroughputDelta": absolute_mean,
        "meanRelativeChange": relative_mean,
        "confidenceInterval": interval95,
        "confidenceInterval95": interval95,
        "confidenceInterval90": interval90,
        "relativeConfidenceInterval": [
            interval95[0] / baseline_mean if baseline_mean else 0.0,
            interval95[1] / baseline_mean if baseline_mean else 0.0,
        ],
        "relativeConfidenceInterval95": [
            interval95[0] / baseline_mean if baseline_mean else 0.0,
            interval95[1] / baseline_mean if baseline_mean else 0.0,
        ],
        "relativeConfidenceInterval90": [
            interval90[0] / baseline_mean if baseline_mean else 0.0,
            interval90[1] / baseline_mean if baseline_mean else 0.0,
        ],
        "decisionInterval95": t95,
        "decisionInterval90": t90,
        "relativeDecisionInterval95": relative(t95),
        "relativeDecisionInterval90": relative(t90),
        "permutationP": permutation_p,
        "permutationPatterns": permutation_patterns,
        "permutationMinimumAttainableP": (
            2.0 / permutation_patterns if permutation_patterns else None
        ),
        "decisionUnitCount": len(units),
        "decisionUnit": "sessions" if n_of_one else "participants",
        "participantEffects": [
            {
                "participantId": participant,
                "meanThroughputDelta": per_participant[participant],
                "sessionCount": sum(
                    1
                    for pair in pairs
                    if pair["participantId"] == participant
                ),
            }
            for participant in participants
        ],
        "resampling": {
            "method": "participants then sessions within participant",
            "participantCount": len(participants),
            "iterations": iterations,
            "seed": seed,
            "intervalLevels": [0.95, 0.90],
        },
        "nOfOne": (
            {
                "method": "sessions then trials within blocks",
                "iterations": iterations,
                "seed": seed,
                "confidenceInterval95": percentile_interval(
                    n_of_one_effects, 0.05
                ),
                "confidenceInterval90": percentile_interval(
                    n_of_one_effects, 0.10
                ),
                "descriptiveOnly": True,
                "note": (
                    "Describes this individual on these days; with few "
                    "sessions the interval is anti-conservative."
                ),
            }
            if n_of_one
            else None
        ),
        "pairs": [public_pair(pair) for pair in pairs],
    }


def public_pair(pair):
    """The report keeps session summaries, not trial rows."""
    return {
        key: value
        for key, value in pair.items()
        if not key.endswith("Blocks")
    }


def absolute_error_by_sector(rows, condition):
    buckets = {}
    for row in rows:
        if row["condition"] != condition or row["isReturnToBaseline"]:
            continue
        buckets.setdefault(
            (row["participantId"], sector_of(row["directionDegrees"])), []
        ).append(abs(row.get("signedErrorRatio", 0.0)))

    return {key: mean(values) for key, values in buckets.items()}


def regressions(rows, config):
    limit = float(config["regressionAbsoluteError"])
    iterations = int(config["bootstrapIterations"])
    seed = int(config["bootstrapSeed"])

    baseline = absolute_error_by_sector(rows, "a")
    adjusted = absolute_error_by_sector(rows, "d")

    deltas = []
    for key, value in adjusted.items():
        if key in baseline and baseline[key] > 0:
            deltas.append(
                {
                    "participantId": key[0],
                    "sector": key[1],
                    "baseline": baseline[key],
                    "value": value,
                    "relativeChange": (value - baseline[key]) / baseline[key],
                }
            )

    by_sector = {}
    for delta in deltas:
        by_sector.setdefault(delta["sector"], []).append(delta["relativeChange"])

    sector_results = []
    for sector, changes in sorted(by_sector.items()):
        interval = bootstrap_interval(changes, seed, iterations)
        sector_results.append(
            {
                "sector": sector,
                "meanRelativeChange": mean(changes),
                "confidenceInterval95": interval,
                "regresses": mean(changes) > limit and interval[0] > 0,
            }
        )

    hit_rates = {}
    for (participant, session, block, condition, return_flag), item in block_metrics(
        rows
    ).items():
        if return_flag:
            continue
        hit_rates.setdefault(condition, []).append(item["hitRate"])

    hit_delta = (
        mean(hit_rates.get("d", [])) - mean(hit_rates.get("a", []))
        if hit_rates.get("a") and hit_rates.get("d")
        else 0.0
    )

    regressed = [item for item in sector_results if item["regresses"]]

    return {
        "limit": limit,
        "regressedSectorCount": len(regressed),
        "maximumSectorRegression": max(
            [abs(item["meanRelativeChange"]) for item in regressed] or [0.0]
        ),
        "hitRateDeltaPercentagePoints": hit_delta * 100.0,
        "sectors": sector_results,
    }


def sector_coverage(rows):
    """Sectors present per participant and condition after the 9.2 filter.

    Only scored rows are inspected (no return-to-baseline rows), so a warning
    means the reported effect for that participant and condition rests on a
    partial set of directions.
    """
    groups = {}

    for row in rows:
        if row["isReturnToBaseline"]:
            continue

        key = (row["participantId"], row["condition"])
        entry = groups.setdefault(key, {"sectors": set(), "trials": 0})
        entry["sectors"].add(sector_of(row["directionDegrees"]))
        entry["trials"] += 1

    required = set(range(SECTORS))
    entries = []
    warnings = []

    for (participant, condition), data in sorted(groups.items()):
        present = data["sectors"]
        missing = sorted(required - present)
        entry = {
            "participantId": participant,
            "condition": condition,
            "sectorCount": len(present),
            "sectors": sorted(present),
            "missingSectors": missing,
            "scoredTrialCount": data["trials"],
            "warns": bool(missing),
        }
        entries.append(entry)

        if missing:
            warnings.append(entry)

    return {
        "requiredSectorCount": SECTORS,
        "groups": entries,
        "warnings": warnings,
    }


def conclusion(primary, regression_result, negative_control, config):
    smallest = float(config["smallestEffectOfInterestThroughput"])
    maximum_sectors = int(config["maximumRegressedSectors"])
    maximum_single = float(config["maximumSingleSectorRegression"])
    maximum_hit_drop = float(config["maximumHitRateDropPercentagePoints"])

    unacceptable = (
        regression_result["regressedSectorCount"] > maximum_sectors
        or regression_result["maximumSectorRegression"] > maximum_single
        or regression_result["hitRateDeltaPercentagePoints"] < -maximum_hit_drop
    )

    control_available = negative_control["pairCount"] > 0
    control_ok = (
        negative_control["meanRelativeChange"] < 0 if control_available else True
    )

    if unacceptable:
        return "harmful"

    if control_available and negative_control["meanRelativeChange"] >= smallest:
        return "harmful"

    effect = primary["meanRelativeChange"]
    low, _high = primary["decisionInterval95"]

    if (
        effect >= smallest
        and low > 0
        and control_ok
        and primary["pairCount"] > 0
    ):
        return "positive"

    relative_low, relative_high = primary["relativeDecisionInterval90"]

    if (
        abs(relative_low) <= smallest
        and abs(relative_high) <= smallest
        and control_ok
        and primary["pairCount"] > 0
    ):
        return "negative"

    return "inconclusive"


# ----------------------------------------------------------------- report


def build_report(paths, config, verification):
    documents, excluded_documents, raw = load_observations(paths)
    rows, excluded, block_totals = normalise(
        raw, int(config["warmUpTrialsPerBlock"])
    )
    metrics = block_metrics(rows, block_totals)
    iterations = int(config["bootstrapIterations"])
    seed = int(config["bootstrapSeed"])

    primary = describe_effect(
        condition_effect(metrics, "a", "d"), iterations, seed
    )
    negative_pairs = condition_effect(metrics, "a", "n")
    negative = describe_effect(negative_pairs, iterations, seed)
    regression_result = regressions(rows, config)

    section8 = {
        "directionalConsistency": directional_stability(rows, config),
        "varianceComponents": variance_components(rows),
        "speedDependence": speed_dependence(rows, config),
    }

    section9 = {
        "primaryComparison": primary,
        "negativeControl": negative,
        "regressions": regression_result,
        "sectorCoverage": sector_coverage(rows),
        "blocks": [
            {
                "participantId": key[0],
                "sessionId": key[1],
                "blockIndex": key[2],
                "condition": key[3],
                "isReturnToBaseline": key[4],
                "trialCount": item["trialCount"],
                "scoredCount": item["scoredCount"],
                "hitRate": item["hitRate"],
                "meanMovementTimeMs": item["movementTime"],
                "throughput": item["throughput"],
            }
            for key, item in sorted(metrics.items(), key=lambda pair: pair[0])
        ],
        "conclusion": conclusion(
            primary, regression_result, negative, config
        ),
        "conclusionInterval": (
            "session-level t interval"
            if primary["participantCount"] == 1
            else "participant-level t interval"
        ),
        "bootstrapDescriptiveOnly": True,
        "sensitivityAnalyses": {
            "tInterval": {
                "confidenceInterval95": primary["decisionInterval95"],
                "relativeConfidenceInterval90": primary[
                    "relativeDecisionInterval90"
                ],
                "unit": primary["decisionUnit"],
                "unitCount": primary["decisionUnitCount"],
                "governsConclusion": True,
            },
            "permutation": {
                "pValue": primary["permutationP"],
                "patterns": primary["permutationPatterns"],
                "minimumAttainableP": primary[
                    "permutationMinimumAttainableP"
                ],
                "unit": primary["decisionUnit"],
                "governsConclusion": False,
            },
            "bootstrap": {
                "confidenceInterval95": primary["confidenceInterval95"],
                "confidenceInterval90": primary["confidenceInterval90"],
                "descriptiveOnly": True,
                "governsConclusion": False,
            },
        },
    }

    participants = sorted({row["participantId"] for row in rows})
    conditions = sorted({row["condition"] for row in rows})

    section15 = {
        "documents": documents,
        "documentsExcluded": excluded_documents,
        "observationsRead": len(raw),
        "observationsScored": len(rows),
        "observationsExcluded": excluded,
        "participants": participants,
        "conditions": conditions,
        "preRegisteredAnalyses": [
            "8.1 directional consistency",
            "8.2 variance components",
            "8.3 speed dependence",
            "9.2 primary D versus A throughput",
            "9.2 session-level t interval (governs the conclusion)",
            "9.2 exact sign-flip permutation (sensitivity)",
            "9.3 sector and hit-rate regressions",
            "9.5 conclusion",
        ],
        "limitations": [
            "2D pointer task only; no first-person or 3D claim.",
            "Speed gains are fitted on trial-mean speed and applied to "
            "windowed instantaneous speed.",
            "The 9.2 interval resamples participants then sessions; with few "
            "participants or sessions it is anti-conservative, and an N-of-1 "
            "interval is descriptive only.",
            "Results depend on the recorded mouse, DPI and surface.",
        ],
    }

    return {
        "protocol": "uam-v0.4",
        "generatedAtUtc": dt.datetime.now(dt.timezone.utc)
        .replace(microsecond=0)
        .isoformat()
        .replace("+00:00", "Z"),
        "verification": verification,
        "verificationStatus": verification["status"],
        "sections": [8, 9, 15],
        "section8": section8,
        "section9": section9,
        "section15": section15,
    }


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--input",
        action="append",
        required=True,
        help="Canonical JSON file or directory. Repeat for several inputs.",
    )
    parser.add_argument(
        "--config",
        required=True,
        help="Protocol thresholds JSON. There are no built-in defaults.",
    )
    parser.add_argument(
        "--output",
        required=True,
        help="Path for the JSON report.",
    )
    parser.add_argument(
        "--marker",
        default=None,
        help=(
            "Registration marker JSON. Defaults to docs/research/"
            "v0.4-registration.json found above the script."
        ),
    )
    parser.add_argument(
        "--allow-unverified",
        action="store_true",
        help=(
            "Run without a registration marker, for synthetic fixtures or "
            "unregistered data. The report is then marked UNVERIFIED."
        ),
    )

    args = parser.parse_args(argv)

    with open(args.config, "r", encoding="utf-8") as handle:
        config = json.load(handle)

    required = [
        "warmUpTrialsPerBlock",
        "smallestEffectOfInterestThroughput",
        "regressionAbsoluteError",
        "maximumRegressedSectors",
        "maximumSingleSectorRegression",
        "maximumHitRateDropPercentagePoints",
        "stabilitySignSessionsRequired",
        "stabilityMinimumIcc",
        "slowSpeedUpperBound",
        "fastSpeedLowerBound",
        "bootstrapIterations",
        "bootstrapSeed",
    ]

    missing = [key for key in required if key not in config]
    if missing:
        raise SystemExit("config is missing: " + ", ".join(missing))

    marker_path = args.marker or find_registration_marker(__file__)

    # An explicit marker path that does not exist means "no marker", the same
    # as a failed automatic discovery. This keeps unregistered runs possible
    # from a checkout that has a registration marker elsewhere in the tree.
    if marker_path is not None and not os.path.isfile(marker_path):
        marker_path = None

    if marker_path is None and not args.allow_unverified:
        raise SystemExit(
            "no registration marker found; pass --allow-unverified to run on "
            "synthetic or unregistered data"
        )

    verification = verify_registration(
        marker_path,
        os.path.abspath(__file__),
        os.path.abspath(args.config),
    )

    report = build_report(args.input, config, verification)

    directory = os.path.dirname(os.path.abspath(args.output))
    os.makedirs(directory, exist_ok=True)

    with open(args.output, "w", encoding="utf-8") as handle:
        json.dump(report, handle, indent=2, sort_keys=True)

    print(
        f"conclusion={report['section9']['conclusion']} "
        f"effect={report['section9']['primaryComparison']['meanRelativeChange']:.4f} "
        f"participants={len(report['section15']['participants'])} "
        f"scored={report['section15']['observationsScored']}"
    )

    return 0


if __name__ == "__main__":
    sys.exit(main())
