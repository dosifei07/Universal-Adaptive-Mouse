using UAM.Core.Models;
using UAM.Core.Validation;

namespace UAM.Analytics;

/// <summary>
/// One session's scorable results. Sessions are ordered by their first
/// observation, so a later point always means a later session.
/// </summary>
public sealed record SessionProgressPoint
{
    public required string SessionId { get; init; }

    public required string GameId { get; init; }

    public required string ScenarioId { get; init; }

    public DateTime StartedUtc { get; init; }

    public DateTime EndedUtc { get; init; }

    public int TrialCount { get; init; }

    public int HitCount { get; init; }

    /// <summary>Hits divided by scored trials, in [0, 1].</summary>
    public double HitRate { get; init; }

    /// <summary>
    /// Mean of the absolute signed error ratio. Lower is better: it is the
    /// distance from the target, without the direction of the miss.
    /// </summary>
    public double MeanAbsoluteErrorRatio { get; init; }

    public double MeanAcquisitionTimeMs { get; init; }
}

/// <summary>
/// The direction of a session trend, after the session spread is taken into
/// account. A small move inside the spread is not a real change.
/// </summary>
public enum TrendDirection
{
    /// <summary>Fewer sessions than a trend needs.</summary>
    Unknown,

    /// <summary>The change across the sessions is smaller than the spread.</summary>
    Flat,

    /// <summary>The error fell by more than the spread.</summary>
    Improving,

    /// <summary>The error rose by more than the spread.</summary>
    GettingWorse
}

/// <summary>
/// A session-by-session trend over one game or scenario. The trend is
/// descriptive: it says what the stored sessions did, not what caused it.
/// </summary>
public sealed record ProgressTrend
{
    /// <summary>Fewer sessions than this give no useful direction.</summary>
    public const int MinimumSessionsForTrend = 3;

    /// <summary>
    /// The last three session means must fit in this band (in absolute error
    /// ratio) before the trend counts as flat.
    /// </summary>
    public const double PlateauBand = 0.01;

    public required IReadOnlyList<SessionProgressPoint> Sessions { get; init; }

    public int SessionCount => Sessions.Count;

    public bool HasTrend => Sessions.Count >= MinimumSessionsForTrend;

    public double FirstError =>
        Sessions.Count == 0 ? 0 : Sessions[0].MeanAbsoluteErrorRatio;

    public double LastError =>
        Sessions.Count == 0 ? 0 : Sessions[^1].MeanAbsoluteErrorRatio;

    /// <summary>
    /// Relative change from the first to the last session. Negative means the
    /// error fell, because a lower error is better.
    /// </summary>
    public double ChangeRatio =>
        FirstError <= 0 ? 0 : (LastError - FirstError) / FirstError;

    /// <summary>Least-squares change of the mean absolute error per session.</summary>
    public double SlopePerSession => Slope(
        Sessions.Select(x => x.MeanAbsoluteErrorRatio).ToList());

    /// <summary>
    /// Total change of the mean error from the first to the last session, as
    /// the slope times the number of steps. Negative means the error fell.
    /// </summary>
    public double ChangeAcrossSessions => SlopePerSession * (Sessions.Count - 1);

    /// <summary>
    /// The trend is only improving or getting worse when the change across the
    /// sessions is larger than the session spread. Otherwise the noise is as
    /// big as the move, so the trend reads as flat.
    /// </summary>
    public TrendDirection Direction
    {
        get
        {
            if (!HasTrend)
            {
                return TrendDirection.Unknown;
            }

            var change = ChangeAcrossSessions;

            if (Math.Abs(change) <= Consistency)
            {
                return TrendDirection.Flat;
            }

            return change < 0 ? TrendDirection.Improving : TrendDirection.GettingWorse;
        }
    }

    public bool IsImproving => Direction == TrendDirection.Improving;

    public bool IsGettingWorse => Direction == TrendDirection.GettingWorse;

    public bool IsFlat => Direction == TrendDirection.Flat;

    /// <summary>The session with the lowest mean absolute error.</summary>
    public SessionProgressPoint? BestSession => Sessions
        .OrderBy(x => x.MeanAbsoluteErrorRatio)
        .ThenBy(x => x.StartedUtc)
        .FirstOrDefault();

    /// <summary>Standard deviation of the per-session means. Lower is steadier.</summary>
    public double Consistency => Math.Sqrt(PerformanceAnalyzer.Variance(
        Sessions.Select(x => x.MeanAbsoluteErrorRatio).ToList()));

    /// <summary>True when the last three sessions sit inside the plateau band.</summary>
    public bool IsPlateau
    {
        get
        {
            if (Sessions.Count < MinimumSessionsForTrend)
            {
                return false;
            }

            var recent = Sessions
                .Skip(Sessions.Count - MinimumSessionsForTrend)
                .Select(x => x.MeanAbsoluteErrorRatio)
                .ToList();

            return recent.Max() - recent.Min() <= PlateauBand;
        }
    }

    private static double Slope(IReadOnlyList<double> values)
    {
        if (values.Count < 2)
        {
            return 0;
        }

        var meanX = (values.Count - 1) / 2.0;
        var meanY = values.Average();
        var numerator = 0.0;
        var denominator = 0.0;

        for (var index = 0; index < values.Count; index++)
        {
            numerator += (index - meanX) * (values[index] - meanY);
            denominator += (index - meanX) * (index - meanX);
        }

        return denominator == 0 ? 0 : numerator / denominator;
    }
}

/// <summary>
/// Builds a session trend from stored observations. It uses the same leak
/// guard as the analyzer, so an adjusted condition, an A' block or an
/// instrument check can never enter the trend. Tagged and warm-up rows are
/// skipped too, and a session with no scored trial is left out.
/// </summary>
public static class ProgressAnalyzer
{
    public static ProgressTrend Build(IEnumerable<TrainingObservation> observations)
    {
        ArgumentNullException.ThrowIfNull(observations);

        var sessions = observations
            .Where(StudyConditions.IsModelFittingObservation)
            .Where(x => x.IsScorableTrial())
            .GroupBy(x => x.SessionId, StringComparer.Ordinal)
            .Select(group => BuildPoint(group.ToList()))
            .OrderBy(x => x.StartedUtc)
            .ThenBy(x => x.SessionId, StringComparer.Ordinal)
            .ToList();

        return new ProgressTrend { Sessions = sessions };
    }

    private static SessionProgressPoint BuildPoint(
        IReadOnlyList<TrainingObservation> rows)
    {
        var ordered = rows
            .OrderBy(x => x.TimestampUtc)
            .ThenBy(x => x.TrialIndex)
            .ToList();

        var first = ordered[0];
        var hits = ordered.Count(x => x.Hit);

        return new SessionProgressPoint
        {
            SessionId = first.SessionId,
            GameId = first.GameId,
            ScenarioId = first.ScenarioId,
            StartedUtc = ordered.Min(x => x.TimestampUtc),
            EndedUtc = ordered.Max(x => x.TimestampUtc),
            TrialCount = ordered.Count,
            HitCount = hits,
            HitRate = hits / (double)ordered.Count,
            MeanAbsoluteErrorRatio =
                ordered.Average(x => Math.Abs(x.SignedErrorRatio)),
            MeanAcquisitionTimeMs =
                ordered.Average(x => x.AcquisitionTimeMs)
        };
    }
}
