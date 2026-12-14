using UAM.Analytics;
using UAM.Core.Models;
using UAM.Core.Validation;
using UAM.Data;

namespace UAM.Application;

public sealed record AnalysisResult
{
    public required PlayerModel GlobalModel { get; init; }

    /// <summary>
    /// The player-level prior used by the optimizer: every game except the
    /// selected one. The selected game's own rows are deliberately absent, so
    /// they cannot count twice — once as the game's estimate and once as the
    /// prior. Empty when no other game has data.
    /// </summary>
    public required PlayerModel PriorModel { get; init; }

    public required PlayerModel GameModel { get; init; }

    public string? GameId { get; init; }

    public int TotalObservations { get; init; }

    public int AcceptedCount { get; init; }

    public int RejectedCount { get; init; }

    public required IReadOnlyList<RejectedObservation> Rejections { get; init; }

    public required IReadOnlyList<string> AvailableGames { get; init; }

    public bool HasData => GlobalModel.DirectionalEstimates.Count > 0;
}

public interface IAnalysisService
{
    Task<IReadOnlyList<string>> GetGamesAsync(
        CancellationToken cancellationToken = default);

    Task<AnalysisResult> AnalyzeAsync(
        string? gameId = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs the shared analyzer over persisted observations. The desktop and CLI
/// therefore produce identical estimates for the same database.
/// </summary>
public sealed class AnalysisService : IAnalysisService
{
    private readonly TrainingStoreFactory _storeFactory;
    private readonly UamApplicationOptions _options;
    private readonly PerformanceAnalyzer _analyzer = new();

    public AnalysisService(
        TrainingStoreFactory storeFactory,
        UamApplicationOptions options)
    {
        _storeFactory = storeFactory;
        _options = options;
    }

    public async Task<IReadOnlyList<string>> GetGamesAsync(
        CancellationToken cancellationToken = default)
    {
        await using var store = await _storeFactory.CreateAsync(cancellationToken);
        return await GetIncludedGamesAsync(store, cancellationToken);
    }

    /// <summary>
    /// The stored games that still have at least one usable observation. A
    /// game whose every row is tagged is not offered, so the optimization page
    /// cannot generate a recommendation from data that has been excluded.
    /// </summary>
    private static async Task<IReadOnlyList<string>> GetIncludedGamesAsync(
        TrainingStore store,
        CancellationToken cancellationToken)
    {
        var games = await store.GetGameIdsAsync(cancellationToken);
        var observations = await store.LoadObservationsAsync(
            cancellationToken: cancellationToken);
        var included = observations
            .Where(x => !x.IsExcluded())
            .Select(x => x.GameId)
            .ToHashSet(StringComparer.Ordinal);

        return games.Where(included.Contains).ToList();
    }

    public async Task<AnalysisResult> AnalyzeAsync(
        string? gameId = null,
        CancellationToken cancellationToken = default)
    {
        await using var store = await _storeFactory.CreateAsync(cancellationToken);

        var games = await GetIncludedGamesAsync(store, cancellationToken);
        var observations = (await store.LoadObservationsAsync(
                cancellationToken: cancellationToken))
            .Where(x => !x.IsExcluded())
            .ToList();

        var globalReport = _analyzer.AnalyzeWithDiagnostics(
            _options.PlayerId,
            observations);

        var selectedGame = string.IsNullOrWhiteSpace(gameId)
            ? games.FirstOrDefault()
            : gameId;

        PlayerModel gameModel;
        PlayerModel priorModel;

        if (selectedGame is null)
        {
            gameModel = PlayerModel.Empty(_options.PlayerId);
            priorModel = globalReport.Model;
        }
        else
        {
            gameModel = _analyzer.Analyze(
                _options.PlayerId,
                observations.Where(x => x.GameId == selectedGame));

            // Leave-one-game prior: the selected game must not inform its own
            // baseline, or its rows would count twice in the blend.
            priorModel = _analyzer.Analyze(
                _options.PlayerId,
                observations.Where(x => x.GameId != selectedGame));
        }

        return new AnalysisResult
        {
            GlobalModel = globalReport.Model,
            PriorModel = priorModel,
            GameModel = gameModel,
            GameId = selectedGame,
            TotalObservations = observations.Count,
            AcceptedCount = globalReport.AcceptedCount,
            RejectedCount = globalReport.RejectedCount,
            Rejections = globalReport.Rejections,
            AvailableGames = games
        };
    }
}
