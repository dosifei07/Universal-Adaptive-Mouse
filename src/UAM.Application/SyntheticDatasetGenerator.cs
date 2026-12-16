using UAM.Core.Models;

namespace UAM.Application;

/// <summary>Shape of a deterministic synthetic dataset used by benchmarks and tests.</summary>
public sealed record SyntheticDatasetOptions
{
    /// <summary>Number of observations to generate.</summary>
    public int ObservationCount { get; init; } = 150_000;

    /// <summary>Number of sessions the observations are split across.</summary>
    public int SessionCount { get; init; } = 150;

    /// <summary>Seed for the stable SplitMix64 generator.</summary>
    public ulong Seed { get; init; } = 0x55414D2026313234UL;

    public string GameId { get; init; } = "valorant";

    public string ScenarioId { get; init; } = "synthetic-gridshot";

    public string? ParticipantId { get; init; } = "synthetic-participant";

    /// <summary>Timestamp of the first observation; later rows advance from it.</summary>
    public DateTime StartUtc { get; init; } =
        new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
}

public sealed record SyntheticDataset(
    IReadOnlyList<TrainingObservation> Observations,
    int SessionCount)
{
    public int ObservationCount => Observations.Count;
}

/// <summary>
/// Produces a repeatable, valid synthetic training dataset. The same options
/// always yield identical rows, which makes performance comparisons and
/// regression tests meaningful across machines and runs. The distribution is
/// intentionally simple: each direction sector and speed band receives a small
/// consistent bias so analysis and optimization produce real adjustments.
/// </summary>
public static class SyntheticDatasetGenerator
{
    public static SyntheticDataset Generate(SyntheticDatasetOptions? options = null)
    {
        options ??= new SyntheticDatasetOptions();

        if (options.ObservationCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "ObservationCount must be positive.");
        }

        if (options.SessionCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "SessionCount must be positive.");
        }

        if (string.IsNullOrWhiteSpace(options.GameId) ||
            string.IsNullOrWhiteSpace(options.ScenarioId))
        {
            throw new ArgumentException(
                "GameId and ScenarioId are required.",
                nameof(options));
        }

        var random = new SplitMix64(options.Seed);
        var observations = new List<TrainingObservation>(
            options.ObservationCount);
        var start = options.StartUtc.Kind == DateTimeKind.Utc
            ? options.StartUtc
            : options.StartUtc.ToUniversalTime();
        var sessionCount = Math.Min(options.SessionCount, options.ObservationCount);
        var baseCount = options.ObservationCount / sessionCount;
        var remainder = options.ObservationCount % sessionCount;
        var timestamp = start;

        for (var sessionIndex = 0; sessionIndex < sessionCount; sessionIndex++)
        {
            var sessionId = $"synthetic-session-{sessionIndex:D4}";
            var count = baseCount + (sessionIndex < remainder ? 1 : 0);

            // Each session has its own small offset so cross-session
            // reliability and dispersion are non-degenerate.
            var sessionBias = (random.NextDouble() - 0.5) * 0.04;

            for (var trial = 0; trial < count; trial++)
            {
                var sector = (int)(random.NextUInt64() % 8UL);
                var direction = sector * 45.0 + (random.NextDouble() - 0.5) * 40.0;
                var speedRoll = random.NextDouble();
                var band = speedRoll < 0.33
                    ? SpeedBand.Slow
                    : speedRoll < 0.66
                        ? SpeedBand.Medium
                        : SpeedBand.Fast;
                var speed = band switch
                {
                    SpeedBand.Slow => 180 + random.NextDouble() * 180,
                    SpeedBand.Medium => 500 + random.NextDouble() * 450,
                    _ => 1050 + random.NextDouble() * 500
                };

                var sectorBias = -0.08 + sector * 0.025;
                var bandBias = band switch
                {
                    SpeedBand.Slow => 0.02,
                    SpeedBand.Medium => -0.01,
                    _ => 0.05
                };

                var noise = (random.NextDouble() - 0.5) * 0.28;
                var error = Math.Clamp(
                    sectorBias + bandBias + sessionBias + noise,
                    -0.75,
                    0.75);

                var acquisition = Math.Clamp(
                    180 + Math.Abs(error) * 700 + random.NextDouble() * 260,
                    40,
                    4000);

                var movementKind = (int)(random.NextUInt64() % 3UL) switch
                {
                    0 => MovementKind.Flick,
                    1 => MovementKind.Tracking,
                    _ => MovementKind.MicroCorrection
                };

                observations.Add(new TrainingObservation
                {
                    SessionId = sessionId,
                    GameId = options.GameId,
                    ScenarioId = options.ScenarioId,
                    ParticipantId = options.ParticipantId,
                    TimestampUtc = timestamp,
                    DirectionDegrees = direction,
                    SpeedPixelsPerSecond = speed,
                    SignedErrorRatio = error,
                    AcquisitionTimeMs = acquisition,
                    Hit = random.NextDouble() < 0.82,
                    MovementKind = movementKind,
                    Condition = StudyConditions.Default,
                    StudyPhase = StudyConditions.DefaultPhase,
                    BlockIndex = 0,
                    TrialIndex = trial
                });

                timestamp = timestamp.AddMilliseconds(
                    4 + random.NextDouble() * 12);
            }
        }

        return new SyntheticDataset(observations, sessionCount);
    }

    /// <summary>
    /// Small, dependency-free PRNG with a fixed algorithm across runtimes.
    /// System.Random is not guaranteed to keep its sequence across .NET
    /// versions, and benchmarks need byte-for-byte repeatability.
    /// </summary>
    private struct SplitMix64
    {
        private ulong _state;

        public SplitMix64(ulong seed)
        {
            _state = seed;
        }

        public ulong NextUInt64()
        {
            var z = _state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        /// <summary>Uniform double in [0, 1).</summary>
        public double NextDouble()
        {
            return (NextUInt64() >> 11) * (1.0 / 9007199254740992.0);
        }
    }
}
