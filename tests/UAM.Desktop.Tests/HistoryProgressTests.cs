using UAM.Application;
using UAM.Core.Models;
using UAM.Data;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// The progress panel on the History page, from a real SQLite file. The trend
/// must match the stored sessions and must follow the page filters.
/// </summary>
public sealed class HistoryProgressTests : IDisposable
{
    private const string GameId = "valorant";
    private const string ScenarioId = "gridshot";

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-history-progress-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public HistoryProgressTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
    }

    private TrainingStoreFactory Factory => new(_databasePath);

    private async Task SeedAsync(
        params (string SessionId, double Error, int DaysAgo)[] sessions)
    {
        foreach (var session in sessions)
        {
            await SeedSessionAsync(
                session.SessionId,
                ScenarioId,
                session.Error,
                session.DaysAgo);
        }
    }

    private async Task SeedSessionAsync(
        string sessionId,
        string scenarioId,
        double error,
        int daysAgo)
    {
        await using var store = await Factory.CreateAsync();
        var start = Samples.Now.AddDays(-daysAgo);

        var rows = Enumerable.Range(0, 10)
            .Select(index => new TrainingObservation
            {
                SessionId = sessionId,
                GameId = GameId,
                ScenarioId = scenarioId,
                TimestampUtc = start.AddSeconds(index),
                DirectionDegrees = 0,
                SpeedPixelsPerSecond = 650,
                SignedErrorRatio = error,
                AcquisitionTimeMs = 400,
                Hit = true,
                MovementKind = MovementKind.Flick,
                BlockIndex = 0,
                TrialIndex = index
            })
            .ToList();

        await store.SaveObservationsAsync(rows);
    }

    private HistoryViewModel CreateViewModel()
    {
        return new HistoryViewModel(
            new HistoryService(Factory),
            new ProgressService(Factory));
    }

    [Fact]
    public async Task Progress_ShowsTheTrendAcrossStoredSessions()
    {
        await SeedAsync(("s1", 0.15, 3), ("s2", 0.12, 2), ("s3", 0.09, 1));

        var vm = CreateViewModel();
        await vm.RefreshAsync();

        Assert.True(vm.HasProgress);
        Assert.True(vm.HasTrend);
        Assert.False(vm.HasMixedScenarios);
        Assert.Equal("Improving", vm.TrendHeadline);
        Assert.Contains("0.1500", vm.TrendText);
        Assert.Contains("0.0900", vm.TrendText);
        Assert.Contains("-40.0%", vm.TrendText);
        Assert.Contains("-0.0300", vm.SlopeText);
        Assert.Contains("standard deviation", vm.ConsistencyText);
        Assert.True(vm.HasBestSession);
        Assert.Contains("s3", vm.BestSessionText);
        Assert.False(vm.HasPlateau);
    }

    [Fact]
    public async Task SessionRows_ShowTheChangeAgainstTheSessionBefore()
    {
        await SeedAsync(("s1", 0.15, 3), ("s2", 0.12, 2), ("s3", 0.09, 1));

        var vm = CreateViewModel();
        await vm.RefreshAsync();

        Assert.Equal(
            new[] { "s3", "s2", "s1" },
            vm.Sessions.Select(x => x.SessionId).ToList());
        Assert.Equal("-25.0%", vm.Sessions[0].ErrorChangeText);
        Assert.Equal("-20.0%", vm.Sessions[1].ErrorChangeText);
        Assert.Equal("—", vm.Sessions[2].ErrorChangeText);
        Assert.False(vm.Sessions[2].HasErrorChangeRatio);
    }

    [Fact]
    public async Task Progress_ShowsANoisyThreeSessionTrendAsFlat()
    {
        // The small drop at the end is smaller than the spread of the three
        // session means, so the page must not call it an improvement.
        await SeedAsync(("s1", 0.10, 3), ("s2", 0.18, 2), ("s3", 0.09, 1));

        var vm = CreateViewModel();
        await vm.RefreshAsync();

        Assert.True(vm.HasTrend);
        Assert.Equal("Flat", vm.TrendHeadline);
        Assert.Contains("smaller than the session spread", vm.TrendText);
        Assert.DoesNotContain("%", vm.TrendText);
    }

    [Fact]
    public async Task Progress_NotesMixedScenariosAndComparesWithinTheScenario()
    {
        await SeedSessionAsync("a1", "gridshot", 0.20, 4);
        await SeedSessionAsync("a2", "gridshot", 0.10, 3);
        await SeedSessionAsync("b1", "twoshot", 0.05, 2);
        await SeedSessionAsync("b2", "twoshot", 0.10, 1);

        var vm = CreateViewModel();
        await vm.RefreshAsync();

        Assert.True(vm.HasMixedScenarios);
        Assert.Contains("mixed scenarios", vm.MixedScenarioText);

        // Newest first. Each row compares with the session before it that ran
        // the same scenario, so b1 has no baseline and cannot jump by itself.
        Assert.Equal(
            new[] { "b2", "b1", "a2", "a1" },
            vm.Sessions.Select(x => x.SessionId).ToList());
        Assert.Equal("+100.0%", vm.Sessions[0].ErrorChangeText);
        Assert.Equal("—", vm.Sessions[1].ErrorChangeText);
        Assert.Equal("-50.0%", vm.Sessions[2].ErrorChangeText);
        Assert.Equal("—", vm.Sessions[3].ErrorChangeText);
    }

    [Fact]
    public async Task Progress_NeedsThreeSessions()
    {
        await SeedAsync(("only", 0.10, 1));

        var vm = CreateViewModel();
        await vm.RefreshAsync();

        Assert.True(vm.HasProgress);
        Assert.False(vm.HasTrend);
        Assert.Equal("Not enough sessions", vm.TrendHeadline);
        Assert.Contains("Three sessions are needed", vm.TrendText);
    }

    [Fact]
    public async Task Progress_DetectsAPlateau()
    {
        await SeedAsync(("s1", 0.10, 3), ("s2", 0.101, 2), ("s3", 0.102, 1));

        var vm = CreateViewModel();
        await vm.RefreshAsync();

        Assert.True(vm.HasPlateau);
    }

    [Fact]
    public async Task Progress_FollowsTheGameFilter()
    {
        // The tagged cs2 session still counts as a stored game, so the filter
        // stays in place. It has no scored trial, so it has no trend.
        await SeedAsync(("s1", 0.15, 3), ("s2", 0.12, 2), ("s3", 0.09, 1));
        await SeedTaggedAsync("cs2-session");

        var vm = CreateViewModel();
        await vm.RefreshAsync();
        await vm.SetFiltersAsync("cs2", null);

        Assert.Equal("cs2", vm.SelectedGame);
        Assert.False(vm.HasProgress);
        Assert.Equal("No progress yet", vm.TrendHeadline);
    }

    private async Task SeedTaggedAsync(string sessionId)
    {
        await using var store = await Factory.CreateAsync();

        await store.SaveObservationsAsync(
        [
            new TrainingObservation
            {
                SessionId = sessionId,
                GameId = "cs2",
                ScenarioId = "aim-botz",
                TimestampUtc = Samples.Now.AddDays(-4),
                DirectionDegrees = 0,
                SpeedPixelsPerSecond = 650,
                SignedErrorRatio = 0.1,
                AcquisitionTimeMs = 400,
                Hit = true,
                MovementKind = MovementKind.Flick,
                BlockIndex = 0,
                TrialIndex = 0
            }
        ]);

        await store.ExcludeSessionAsync("cs2-session", "hardware-fault");
    }

    [Fact]
    public async Task WithoutTheProgressService_ThePageKeepsItsTable()
    {
        await SeedAsync(("s1", 0.10, 1));

        var vm = new HistoryViewModel(new HistoryService(Factory));
        await vm.RefreshAsync();

        Assert.Single(vm.Sessions);
        Assert.False(vm.HasProgress);
        Assert.Equal("—", vm.Sessions[0].ErrorChangeText);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
