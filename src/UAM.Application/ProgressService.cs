using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.Application;

public sealed record ProgressReport
{
    public required IReadOnlyList<SessionProgressPoint> Sessions { get; init; }

    public required ProgressTrend Trend { get; init; }

    public string? GameId { get; init; }

    public string? ScenarioId { get; init; }

    /// <summary>Rows that entered the trend; tagged and warm-up rows are out.</summary>
    public int ScoredTrialCount { get; init; }

    public bool HasData => Trend.SessionCount > 0;
}

public interface IProgressService
{
    Task<ProgressReport> GetProgressAsync(
        string? gameId = null,
        string? scenarioId = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Read-only session trend for the History page and the CLI. Both use this
/// service, so the same database gives the same numbers in each place.
/// </summary>
public sealed class ProgressService : IProgressService
{
    private readonly TrainingStoreFactory _storeFactory;

    public ProgressService(TrainingStoreFactory storeFactory)
    {
        _storeFactory = storeFactory;
    }

    public Task<ProgressReport> GetProgressAsync(
        string? gameId = null,
        string? scenarioId = null,
        CancellationToken cancellationToken = default)
    {
        var key = $"progress:{gameId ?? string.Empty}\u001f{scenarioId ?? string.Empty}";

        return _storeFactory.ReadAsync(
            key,
            async (store, token) =>
            {
                var aggregates = await store
                    .GetProgressSessionAggregatesAsync(
                        gameId,
                        scenarioId,
                        token)
                    .ConfigureAwait(false);

                var distinctSessions = aggregates
                    .Select(x => x.SessionId)
                    .Distinct(StringComparer.Ordinal)
                    .Count();

                ProgressTrend trend;

                if (distinctSessions != aggregates.Count)
                {
                    // The same session id exists under more than one game or
                    // scenario. The in-memory analyzer groups only by session
                    // id, so use it to keep that rule identical.
                    var observations = (await store
                            .LoadObservationsAsync(gameId, token)
                            .ConfigureAwait(false))
                        .Where(x => scenarioId is null ||
                                    x.ScenarioId == scenarioId)
                        .ToList();

                    trend = ProgressAnalyzer.Build(observations);
                }
                else
                {
                    var sessions = aggregates
                        .Select(x => new SessionProgressPoint
                        {
                            SessionId = x.SessionId,
                            GameId = x.GameId,
                            ScenarioId = x.ScenarioId,
                            StartedUtc = x.StartedUtc,
                            EndedUtc = x.EndedUtc,
                            TrialCount = x.TrialCount,
                            HitCount = x.HitCount,
                            HitRate = x.TrialCount == 0
                                ? 0
                                : x.HitCount / (double)x.TrialCount,
                            MeanAbsoluteErrorRatio =
                                x.MeanAbsoluteErrorRatio,
                            MeanAcquisitionTimeMs =
                                x.MeanAcquisitionTimeMs
                        })
                        .OrderBy(x => x.StartedUtc)
                        .ThenBy(x => x.SessionId, StringComparer.Ordinal)
                        .ToList();

                    trend = new ProgressTrend { Sessions = sessions };
                }

                return new ProgressReport
                {
                    Sessions = trend.Sessions,
                    Trend = trend,
                    GameId = gameId,
                    ScenarioId = scenarioId,
                    ScoredTrialCount = trend.Sessions.Sum(x => x.TrialCount)
                };
            },
            cancellationToken);
    }
}
