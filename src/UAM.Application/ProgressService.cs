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

    public async Task<ProgressReport> GetProgressAsync(
        string? gameId = null,
        string? scenarioId = null,
        CancellationToken cancellationToken = default)
    {
        await using var store = await _storeFactory.CreateAsync(cancellationToken);

        var observations = (await store.LoadObservationsAsync(
                gameId,
                cancellationToken))
            .Where(x => !x.IsExcluded())
            .Where(x => scenarioId is null || x.ScenarioId == scenarioId)
            .ToList();

        var trend = ProgressAnalyzer.Build(observations);

        return new ProgressReport
        {
            Sessions = trend.Sessions,
            Trend = trend,
            GameId = gameId,
            ScenarioId = scenarioId,
            ScoredTrialCount = trend.Sessions.Sum(x => x.TrialCount)
        };
    }
}
