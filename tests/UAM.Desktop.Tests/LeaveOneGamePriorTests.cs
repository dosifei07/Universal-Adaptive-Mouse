using UAM.Application;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Desktop.Tests;

/// <summary>
/// The player-level prior must come from the other games only. Including the
/// selected game would count its rows twice: once as the game's own estimate
/// and once as the prior it is blended with.
/// </summary>
public sealed class LeaveOneGamePriorTests : IDisposable
{
    private static readonly DateTime Start =
        new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-prior-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public LeaveOneGamePriorTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
    }

    private static TrainingObservation Observation(
        string gameId,
        string sessionId,
        int index,
        double errorRatio) => new()
    {
        SessionId = sessionId,
        GameId = gameId,
        ScenarioId = "gridshot",
        TimestampUtc = Start.AddSeconds(index),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = errorRatio,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick
    };

    private AnalysisService CreateService()
    {
        return new AnalysisService(
            new TrainingStoreFactory(_databasePath),
            new UamApplicationOptions { DatabasePath = _databasePath });
    }

    private async Task SeedAsync(params (string GameId, string SessionId, double Error)[] games)
    {
        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();

        await store.SaveObservationsAsync(games.SelectMany(game =>
            Enumerable.Range(0, 40)
                .Select(index => Observation(
                    game.GameId,
                    game.SessionId,
                    index,
                    game.Error))));
    }

    [Fact]
    public async Task Prior_ExcludesTheSelectedGame()
    {
        await SeedAsync(("valorant", "session-v", 0.20), ("cs2", "session-c", -0.05));

        var result = await CreateService().AnalyzeAsync("valorant");

        var prior = Assert.Single(
            result.PriorModel.DirectionalEstimates,
            x => x.Sector == 0);

        var game = Assert.Single(
            result.GameModel.DirectionalEstimates,
            x => x.Sector == 0);

        // The prior is the other game alone, not the mean of both games.
        Assert.Equal(-0.05, prior.MeanErrorRatio, 10);
        Assert.Equal(40, prior.SampleCount);

        Assert.Equal(0.20, game.MeanErrorRatio, 10);
        Assert.Equal(40, game.SampleCount);

        // The display model still covers every game.
        var global = Assert.Single(
            result.GlobalModel.DirectionalEstimates,
            x => x.Sector == 0);

        Assert.Equal(80, global.SampleCount);
    }

    [Fact]
    public async Task SingleGame_HasNoPriorAndKeepsItsOwnEstimate()
    {
        await SeedAsync(("valorant", "session-v", 0.20));

        var result = await CreateService().AnalyzeAsync("valorant");

        Assert.Empty(result.PriorModel.DirectionalEstimates);
        Assert.Empty(result.PriorModel.SpeedEstimates);

        var game = Assert.Single(
            result.GameModel.DirectionalEstimates,
            x => x.Sector == 0);

        Assert.Equal(0.20, game.MeanErrorRatio, 10);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may briefly hold the file; temp output is disposable.
        }
    }
}
