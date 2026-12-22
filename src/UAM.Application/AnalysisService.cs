using UAM.Analytics;
using UAM.Core.Models;
using UAM.Core.Validation;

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

    /// <summary>Per-game session and row counts behind the analysis.</summary>
    public IReadOnlyList<GameContribution> Contributions { get; init; } = [];

    /// <summary>
    /// The speed-band boundaries used for this analysis: fitted from the
    /// player's own valid trials when there is enough data, otherwise the
    /// global defaults with <see cref="SpeedBandCalibration.Note"/> explaining
    /// the fallback.
    /// </summary>
    public SpeedBandCalibration SpeedBands { get; init; } = SpeedBandCalibration.Defaults;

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

    public AnalysisService(
        TrainingStoreFactory storeFactory,
        UamApplicationOptions options)
    {
        _storeFactory = storeFactory;
        _options = options;
    }

    public Task<IReadOnlyList<string>> GetGamesAsync(
        CancellationToken cancellationToken = default)
    {
        // Only games with at least one usable observation are offered, so the
        // optimization page cannot recommend from entirely excluded data.
        return _storeFactory.ReadAsync(
            "included-games",
            (store, token) => store.GetIncludedGameIdsAsync(token),
            cancellationToken);
    }

    public Task<AnalysisResult> AnalyzeAsync(
        string? gameId = null,
        CancellationToken cancellationToken = default)
    {
        var requestedKey = string.IsNullOrWhiteSpace(gameId)
            ? string.Empty
            : gameId;

        return _storeFactory.CachedAsync(
            $"analysis:{_options.PlayerId}:{requestedKey}",
            async token =>
            {
                var games = await GetGamesAsync(token).ConfigureAwait(false);
                var observations = (await _storeFactory
                        .GetObservationsAsync(token)
                        .ConfigureAwait(false))
                    .Where(x => !x.IsExcluded())
                    .ToList();

                var snapshot = await AnalysisSnapshots.GetGlobalReportAsync(
                        _storeFactory,
                        _options.PlayerId,
                        token)
                    .ConfigureAwait(false);
                var globalReport = snapshot.Report;
                var speedBands = snapshot.SpeedBands;
                var analyzer = new PerformanceAnalyzer(speedBands.Apply());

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
                else if (games.Count == 1 &&
                         string.Equals(games[0], selectedGame, StringComparison.Ordinal) &&
                         observations.All(x => x.GameId == selectedGame))
                {
                    // With a single game every included row is in the game
                    // model, so re-analyzing the same rows would only repeat
                    // the global pass. The prior has no other-game rows.
                    gameModel = globalReport.Model;
                    priorModel = PlayerModel.Empty(_options.PlayerId);
                }
                else
                {
                    gameModel = analyzer.Analyze(
                        _options.PlayerId,
                        observations.Where(x => x.GameId == selectedGame));

                    // Leave-one-game prior: the selected game must not inform
                    // its own baseline, or its rows would count twice in the
                    // blend. It uses the player-wide speed bands so the game
                    // and prior models share the same band boundaries.
                    priorModel = analyzer.Analyze(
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
                    AvailableGames = games,
                    SpeedBands = speedBands,
                    Contributions = observations
                        .GroupBy(x => x.GameId, StringComparer.Ordinal)
                        .OrderBy(x => x.Key, StringComparer.Ordinal)
                        .Select(group => new GameContribution
                        {
                            GameId = group.Key,
                            SessionCount = group.Select(x => x.SessionId)
                                .Distinct(StringComparer.Ordinal)
                                .Count(),
                            ObservationCount = group.Count()
                        })
                        .ToList()
                };
            },
            cancellationToken);
    }
}
