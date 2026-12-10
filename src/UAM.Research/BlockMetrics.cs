using System.Globalization;
using System.Text;
using System.Text.Json;
using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.Research;

public sealed record BlockMetricsRow
{
    public required string ParticipantId { get; init; }

    public required string SessionId { get; init; }

    public int BlockIndex { get; init; }

    public StudyCondition Condition { get; init; }

    public StudyPhase StudyPhase { get; init; }

    public bool IsReturnToBaseline { get; init; }

    public int TrialCount { get; init; }

    public int ExcludedCount { get; init; }

    public int ScoredCount { get; init; }

    public double ThroughputBitsPerSecond { get; init; }

    public double MeanMovementTimeMs { get; init; }

    public double HitRate { get; init; }

    public double MeanAbsoluteErrorRatio { get; init; }

    /// <summary>Mean signed error ratio per sector; null when a sector has no scored trial.</summary>
    public required IReadOnlyList<double?> SectorBias { get; init; }
}

/// <summary>
/// Per-block metrics for the research export (protocol sections 7 and 9.2).
/// Rows tagged for exclusion and explicit warm-up rows use the same shared
/// predicates as the gain freezer. Separately, protocol 9.2 removes the first
/// 16 <em>scored</em> trials of every block as adaptation trials; those rows
/// are not warm-up rows and are only removed from this analysis view.
/// </summary>
public static class BlockMetrics
{
    public const int DirectionSectors = 8;

    /// <summary>
    /// Protocol 9.2 adaptation trials: the first 16 scored trials of every
    /// block. This is distinct from rows flagged <see cref="TrainingObservation.IsWarmUp"/>.
    /// </summary>
    public const int DefaultWarmUpTrialsPerBlock = 16;

    private static readonly PerformanceAnalyzer Geometry = new();

    public static BlockMetricsRow Compute(
        IReadOnlyCollection<TrainingObservation> rows,
        int warmUpTrialsPerBlock = DefaultWarmUpTrialsPerBlock)
    {
        ArgumentNullException.ThrowIfNull(rows);

        if (rows.Count == 0)
        {
            throw new ArgumentException(
                "A block needs at least one observation.",
                nameof(rows));
        }

        // A tagged session never contributes metrics, including its warm-up and
        // scored trials. The rows stay in the store; only analysis skips them.
        var included = rows
            .Where(x => !x.IsExcluded())
            .ToList();

        if (included.Count == 0)
        {
            throw new ArgumentException(
                "A block needs at least one observation after exclusions.",
                nameof(rows));
        }

        if (warmUpTrialsPerBlock < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(warmUpTrialsPerBlock),
                "Warm-upTrialsPerBlock cannot be negative.");
        }

        var ordered = included
            .OrderBy(x => x.TrialIndex)
            .ThenBy(x => x.TimestampUtc)
            .ToList();

        var scoredCandidates = ordered
            .Where(x => !x.IsWarmUpTrial())
            .ToList();

        var scored = scoredCandidates
            .Skip(Math.Min(warmUpTrialsPerBlock, scoredCandidates.Count))
            .ToList();

        var first = ordered[0];
        var participantId = ordered
            .Select(x => x.ParticipantId)
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))
            ?? string.Empty;

        var sectorBias = new List<double?>(DirectionSectors);

        for (var sector = 0; sector < DirectionSectors; sector++)
        {
            var errors = scored
                .Where(x => Geometry.GetDirectionSector(x.DirectionDegrees) == sector)
                .Select(x => x.SignedErrorRatio)
                .ToList();

            sectorBias.Add(errors.Count == 0 ? null : errors.Average());
        }

        return new BlockMetricsRow
        {
            ParticipantId = participantId,
            SessionId = first.SessionId,
            BlockIndex = first.BlockIndex,
            Condition = first.Condition,
            StudyPhase = first.StudyPhase,
            IsReturnToBaseline = first.IsReturnToBaseline,
            // TrialCount covers every recorded row, including exclusion-tagged
            // and warm-up rows. ExcludedCount is the difference between that
            // total and the scored trials, so exported counts reconcile.
            TrialCount = rows.Count,
            ExcludedCount = rows.Count - scored.Count,
            ScoredCount = scored.Count,
            ThroughputBitsPerSecond = Throughput(scored),
            MeanMovementTimeMs = scored.Count == 0
                ? 0
                : scored.Average(x => x.AcquisitionTimeMs),
            HitRate = scored.Count == 0
                ? 0
                : scored.Count(x => x.Hit) / (double)scored.Count,
            MeanAbsoluteErrorRatio = scored.Count == 0
                ? 0
                : scored.Average(x => Math.Abs(x.SignedErrorRatio)),
            SectorBias = sectorBias
        };
    }

    /// <summary>
    /// ISO 9241-9 style effective throughput: ID_e / movement time, with the
    /// effective width taken from the endpoint spread.
    /// </summary>
    private static double Throughput(
        IReadOnlyCollection<TrainingObservation> scored)
    {
        var withGeometry = scored
            .Where(x => x.TargetDistancePixels is > 0)
            .ToList();

        if (withGeometry.Count == 0)
        {
            return 0;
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

        return movementTime <= 0
            ? 0
            : indexOfDifficulty / (movementTime / 1000.0);
    }
}

/// <summary>
/// Writes the per-block metrics next to the canonical documents. Values use
/// the invariant culture so the file is identical regardless of the machine's
/// locale.
/// </summary>
public static class BlockMetricsCsv
{
    public const string FileName = "block-metrics.csv";

    private static readonly string[] Headers =
    [
        "participantId",
        "sessionId",
        "blockIndex",
        "condition",
        "studyPhase",
        "isReturnToBaseline",
        "trialCount",
        "excludedCount",
        "scoredCount",
        "throughputBitsPerSecond",
        "meanMovementTimeMs",
        "hitRate",
        "meanAbsoluteErrorRatio",
        "sector0Bias",
        "sector1Bias",
        "sector2Bias",
        "sector3Bias",
        "sector4Bias",
        "sector5Bias",
        "sector6Bias",
        "sector7Bias"
    ];

    public static string Serialize(IEnumerable<BlockMetricsRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var builder = new StringBuilder();
        builder.Append(string.Join(',', Headers)).Append('\n');

        foreach (var row in rows)
        {
            var values = new List<string>(Headers.Length)
            {
                Escape(row.ParticipantId),
                Escape(row.SessionId),
                row.BlockIndex.ToString(CultureInfo.InvariantCulture),
                row.Condition.ToString(),
                JsonNamingPolicy.CamelCase.ConvertName(
                    row.StudyPhase.ToString()),
                row.IsReturnToBaseline ? "true" : "false",
                row.TrialCount.ToString(CultureInfo.InvariantCulture),
                row.ExcludedCount.ToString(CultureInfo.InvariantCulture),
                row.ScoredCount.ToString(CultureInfo.InvariantCulture),
                Number(row.ThroughputBitsPerSecond),
                Number(row.MeanMovementTimeMs),
                Number(row.HitRate),
                Number(row.MeanAbsoluteErrorRatio)
            };

            for (var sector = 0; sector < BlockMetrics.DirectionSectors; sector++)
            {
                values.Add(
                    sector < row.SectorBias.Count &&
                    row.SectorBias[sector] is { } bias
                        ? Number(bias)
                        : string.Empty);
            }

            builder.Append(string.Join(',', values)).Append('\n');
        }

        return builder.ToString();
    }

    private static string Number(double value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    private static string Escape(string value)
    {
        return value.Contains(',') || value.Contains('"')
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;
    }
}
