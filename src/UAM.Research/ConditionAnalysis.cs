using UAM.Analytics;
using UAM.Core.Models;
using UAM.Core.Validation;

namespace UAM.Research;

/// <summary>
/// Options for the research condition analysis. These are protocol parameters,
/// not UI settings: no application or CLI path may reach this tool during
/// collection.
/// </summary>
public sealed record ConditionAnalysisOptions
{
    /// <summary>
    /// The first N trials of every scored block are discarded from the primary
    /// analysis so participants can adapt to a changed sensitivity (section
    /// 9.2). They remain recorded and are counted separately.
    /// </summary>
    public int WarmUpTrialsPerBlock { get; init; } = 16;

    /// <summary>Minimum scored trials before a bucket is considered usable.</summary>
    public int MinimumTrials { get; init; } = 1;
}

public sealed record ConditionSectorMetrics
{
    public int Sector { get; init; }

    public int ScoredCount { get; init; }

    public double MeanSignedErrorRatio { get; init; }

    public double MeanAbsoluteErrorRatio { get; init; }

    public double Variance { get; init; }
}

/// <summary>
/// Metrics for one condition (and A/A' split). Throughput is the primary
/// metric; absolute error is reported alongside it so a faster but less
/// accurate block cannot be mistaken for an improvement.
/// </summary>
public sealed record ConditionMetrics
{
    public StudyCondition Condition { get; init; }

    public bool IsReturnToBaseline { get; init; }

    public string Label { get; init; } = "";

    public int RecordedCount { get; init; }

    public int ScoredCount { get; init; }

    public int WarmUpExcludedCount { get; init; }

    public int BlockWarmUpExcludedCount { get; init; }

    public int RejectedCount { get; init; }

    public double HitRate { get; init; }

    public double MeanMovementTimeMs { get; init; }

    public double MeanSignedErrorRatio { get; init; }

    public double MeanAbsoluteErrorRatio { get; init; }

    /// <summary>Effective throughput in bits per second (ISO 9241-9 style).</summary>
    public double ThroughputBitsPerSecond { get; init; }

    public IReadOnlyList<ConditionSectorMetrics> Sectors { get; init; } = [];

    public bool HasData => ScoredCount >= 1;
}

/// <summary>
/// Difference between one condition and condition A for the same participant.
/// Positive throughput and hit-rate deltas favour the condition; positive
/// absolute-error delta is a regression.
/// </summary>
public sealed record ConditionComparison
{
    public required string ConditionLabel { get; init; }

    public required string BaselineLabel { get; init; }

    public int SampleCount { get; init; }

    public double ThroughputDelta { get; init; }

    public double HitRateDelta { get; init; }

    public double AbsoluteErrorDelta { get; init; }

    public double MovementTimeDeltaMs { get; init; }
}

public sealed record ConditionAnalysisReport
{
    public required string PlayerId { get; init; }

    /// <summary>
    /// Condition A (not A') from the experimental phase. Null when the data
    /// contains no experimental baseline block.
    /// </summary>
    public string? BaselineLabel { get; init; }

    public required IReadOnlyList<ConditionMetrics> Conditions { get; init; }

    public required IReadOnlyList<ConditionComparison> Comparisons { get; init; }

    /// <summary>
    /// Human-readable description of the exclusions applied, so a report can
    /// never silently drop trials.
    /// </summary>
    public string ProtocolCorrections { get; init; } = "";

    public bool HasData => Conditions.Any(x => x.HasData);
}

/// <summary>
/// Standalone research analysis of the v0.4 conditions. Deliberately excluded
/// from the application services, desktop UI and CLI: section 12 forbids
/// interim efficacy looks. It is intended for offline analysis after
/// collection ends.
/// </summary>
public sealed class ConditionAnalysisTool
{
    private readonly ConditionAnalysisOptions _options;
    private readonly ObservationValidator _validator;
    private readonly PerformanceAnalyzer _geometry = new();

    public ConditionAnalysisTool(
        ConditionAnalysisOptions? options = null,
        ObservationValidator? validator = null)
    {
        _options = options ?? new ConditionAnalysisOptions();
        _validator = validator ?? new ObservationValidator();

        if (_options.WarmUpTrialsPerBlock < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "WarmUpTrialsPerBlock cannot be negative.");
        }
    }

    public ConditionAnalysisReport Analyze(
        string playerId,
        IEnumerable<TrainingObservation> observations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);
        ArgumentNullException.ThrowIfNull(observations);

        // A tagged session never contributes metrics in any other analysis
        // consumer, and this tool must not silently include one either.
        var experimental = observations
            .Where(x => x.StudyPhase == StudyPhase.Experimental)
            .Where(x => string.IsNullOrWhiteSpace(x.ExclusionReason))
            .ToList();

        var buckets = experimental
            .GroupBy(x => new
            {
                x.Condition,
                x.IsReturnToBaseline
            })
            .OrderBy(x => x.Key.Condition)
            .ThenBy(x => x.Key.IsReturnToBaseline)
            .Select(group => BuildMetrics(group.Key.Condition, group.Key.IsReturnToBaseline, group))
            .ToList();

        var baseline = buckets.FirstOrDefault(x =>
            x.Condition == StudyCondition.A && !x.IsReturnToBaseline);

        var comparisons = baseline is null
            ? []
            : buckets
                .Where(x => !ReferenceEquals(x, baseline) && x.HasData)
                .Select(x => new ConditionComparison
                {
                    ConditionLabel = x.Label,
                    BaselineLabel = baseline.Label,
                    SampleCount = x.ScoredCount,
                    ThroughputDelta =
                        x.ThroughputBitsPerSecond - baseline.ThroughputBitsPerSecond,
                    HitRateDelta = x.HitRate - baseline.HitRate,
                    AbsoluteErrorDelta =
                        x.MeanAbsoluteErrorRatio - baseline.MeanAbsoluteErrorRatio,
                    MovementTimeDeltaMs =
                        x.MeanMovementTimeMs - baseline.MeanMovementTimeMs
                })
                .ToList();

        return new ConditionAnalysisReport
        {
            PlayerId = playerId,
            BaselineLabel = baseline?.Label,
            Conditions = buckets,
            Comparisons = comparisons,
            ProtocolCorrections =
                $"Warm-up trials excluded ({_options.WarmUpTrialsPerBlock} per " +
                "scored block); only experimental-phase rows are analysed; " +
                "exclusion-tagged sessions are omitted; effective throughput " +
                "uses endpoint spread when distance and diameter metadata are " +
                "present."
        };
    }

    private ConditionMetrics BuildMetrics(
        StudyCondition condition,
        bool isReturnToBaseline,
        IEnumerable<TrainingObservation> rows)
    {
        var recorded = rows.ToList();
        var rejected = 0;
        var warmUp = 0;
        var blockWarmUp = 0;
        var scored = new List<TrainingObservation>();
        var ordinal = BuildTrialOrdinals(recorded);

        foreach (var observation in recorded)
        {
            if (!_validator.Validate(observation).IsValid)
            {
                rejected++;
                continue;
            }

            if (observation.IsWarmUp)
            {
                warmUp++;
                continue;
            }

            if (_options.WarmUpTrialsPerBlock > 0 &&
                ordinal[observation] < _options.WarmUpTrialsPerBlock)
            {
                blockWarmUp++;
                continue;
            }

            scored.Add(observation);
        }

        var sectors = scored
            .GroupBy(x => _geometry.GetDirectionSector(x.DirectionDegrees))
            .OrderBy(x => x.Key)
            .Select(group =>
            {
                var errors = group.Select(x => x.SignedErrorRatio).ToList();
                return new ConditionSectorMetrics
                {
                    Sector = group.Key,
                    ScoredCount = errors.Count,
                    MeanSignedErrorRatio = errors.Average(),
                    MeanAbsoluteErrorRatio = errors.Average(Math.Abs),
                    Variance = PerformanceAnalyzer.Variance(errors)
                };
            })
            .ToList();

        var throughput = scored.Count == 0
            ? 0
            : Throughput(scored);

        return new ConditionMetrics
        {
            Condition = condition,
            IsReturnToBaseline = isReturnToBaseline,
            Label = StudyConditions.Label(condition, isReturnToBaseline),
            RecordedCount = recorded.Count,
            ScoredCount = scored.Count,
            WarmUpExcludedCount = warmUp,
            BlockWarmUpExcludedCount = blockWarmUp,
            RejectedCount = rejected,
            HitRate = scored.Count == 0
                ? 0
                : scored.Count(x => x.Hit) / (double)scored.Count,
            MeanMovementTimeMs = scored.Count == 0
                ? 0
                : scored.Average(x => x.AcquisitionTimeMs),
            MeanSignedErrorRatio = scored.Count == 0
                ? 0
                : scored.Average(x => x.SignedErrorRatio),
            MeanAbsoluteErrorRatio = scored.Count == 0
                ? 0
                : scored.Average(x => Math.Abs(x.SignedErrorRatio)),
            ThroughputBitsPerSecond = throughput,
            Sectors = sectors
        };
    }

    /// <summary>
    /// Ordinal position within each block. The stored trial index is used when
    /// present; otherwise trials are ordered by timestamp so a producer that
    /// omitted the index still gets the protocol's warm-up exclusion.
    /// </summary>
    private static Dictionary<TrainingObservation, int> BuildTrialOrdinals(
        IReadOnlyCollection<TrainingObservation> rows)
    {
        var result = new Dictionary<TrainingObservation, int>(
            ReferenceEqualityComparer.Instance);

        foreach (var block in rows.GroupBy(x => x.BlockIndex))
        {
            var ordered = block
                .OrderBy(x => x.TimestampUtc)
                .ThenBy(x => x.SessionId, StringComparer.Ordinal)
                .ToList();

            var hasExplicitIndex = ordered.Any(x => x.TrialIndex > 0);

            for (var index = 0; index < ordered.Count; index++)
            {
                result[ordered[index]] = hasExplicitIndex
                    ? ordered[index].TrialIndex
                    : index;
            }
        }

        return result;
    }

    /// <summary>
    /// Mean effective throughput across scored trials: ID_e / movement time,
    /// where ID_e = log2(distance / effective width + 1). The effective width
    /// is derived from the spread of endpoint error, not from the nominal
    /// target size. Trials without distance metadata contribute movement time
    /// and error but not throughput.
    /// </summary>
    private static double Throughput(IReadOnlyCollection<TrainingObservation> scored)
    {
        var values = new List<double>();

        foreach (var group in scored.GroupBy(x => x.BlockIndex))
        {
            var withGeometry = group
                .Where(x => x.TargetDistancePixels is > 0)
                .ToList();

            if (withGeometry.Count == 0)
            {
                continue;
            }

            var distance = withGeometry.Average(x => x.TargetDistancePixels!.Value);
            var errors = withGeometry
                .Select(x => x.SignedErrorRatio * x.TargetDistancePixels!.Value)
                .ToList();

            var mean = errors.Average();
            var spread = Math.Sqrt(
                errors.Sum(x => (x - mean) * (x - mean)) / errors.Count);

            var effectiveWidth = Math.Max(
                4.133 * spread,
                withGeometry
                    .Where(x => x.TargetDiameterPixels is > 0)
                    .Select(x => x.TargetDiameterPixels!.Value)
                    .DefaultIfEmpty(1)
                    .Min());

            var indexOfDifficulty = Math.Log2(distance / effectiveWidth + 1);
            var movementTime = withGeometry.Average(x => x.AcquisitionTimeMs);

            if (movementTime > 0)
            {
                values.Add(indexOfDifficulty / (movementTime / 1000.0));
            }
        }

        return values.Count == 0 ? 0 : values.Average();
    }
}
