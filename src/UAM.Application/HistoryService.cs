using UAM.Core.Models;

namespace UAM.Application;

public interface IHistoryService
{
    Task<IReadOnlyList<TrainingSessionSummary>> GetSessionsAsync(
        string? gameId = null,
        string? scenarioId = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> GetGamesAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> GetScenariosAsync(
        string? gameId = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Read-only access to stored training history with game and scenario filters.
/// </summary>
public sealed class HistoryService : IHistoryService
{
    private readonly TrainingStoreFactory _storeFactory;

    public HistoryService(TrainingStoreFactory storeFactory)
    {
        _storeFactory = storeFactory;
    }

    public Task<IReadOnlyList<TrainingSessionSummary>> GetSessionsAsync(
        string? gameId = null,
        string? scenarioId = null,
        CancellationToken cancellationToken = default)
    {
        var key = $"sessions:{gameId ?? string.Empty}\u001f{scenarioId ?? string.Empty}";

        return _storeFactory.ReadAsync(
            key,
            (store, token) => store.GetSessionsAsync(
                gameId,
                scenarioId,
                token),
            cancellationToken);
    }

    public Task<IReadOnlyList<string>> GetGamesAsync(
        CancellationToken cancellationToken = default)
    {
        return _storeFactory.ReadAsync(
            "history-games",
            (store, token) => store.GetGameIdsAsync(token),
            cancellationToken);
    }

    public Task<IReadOnlyList<string>> GetScenariosAsync(
        string? gameId = null,
        CancellationToken cancellationToken = default)
    {
        return _storeFactory.ReadAsync(
            $"history-scenarios:{gameId ?? string.Empty}",
            (store, token) => store.GetScenarioIdsAsync(gameId, token),
            cancellationToken);
    }
}
