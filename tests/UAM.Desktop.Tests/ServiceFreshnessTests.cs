using UAM.Analytics;
using UAM.Application;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Desktop.Tests;

/// <summary>
/// Read caches keep navigation instant, but a second page must never show
/// stale rows after another store writes, excludes or saves a profile. These
/// tests share one factory across the services, like the desktop application,
/// and mutate the database through a separate store.
/// </summary>
public sealed class ServiceFreshnessTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-service-freshness-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public ServiceFreshnessTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
    }

    private async Task SeedSessionAsync(
        string sessionId,
        string gameId,
        string scenarioId,
        DateTime startUtc,
        int count = 10,
        double error = 0.2,
        bool markOneWarmUp = false)
    {
        var rows = Enumerable.Range(0, count)
            .Select(index => new TrainingObservation
            {
                SessionId = sessionId,
                GameId = gameId,
                ScenarioId = scenarioId,
                TimestampUtc = startUtc.AddSeconds(index),
                DirectionDegrees = 0,
                SpeedPixelsPerSecond = 650,
                SignedErrorRatio = error + (index % 2 == 0 ? 0.01 : -0.01),
                AcquisitionTimeMs = 400 + index,
                Hit = index % 3 != 0,
                MovementKind = MovementKind.Flick,
                BlockIndex = 0,
                TrialIndex = index,
                IsWarmUp = markOneWarmUp && index == 0
            })
            .ToList();

        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();
        var result = await store.SaveObservationsAsync(rows);
        Assert.Equal(count, result.SavedCount);
    }

    [Fact]
    public async Task SharedCaches_InvalidateAfterAnotherStoreWritesOrExcludes()
    {
        var start = Samples.Now.AddHours(-4);
        await SeedSessionAsync("s1", "valorant", "gridshot", start, 10, 0.20);

        var options = new UamApplicationOptions
        {
            DatabasePath = _databasePath,
            ApprovedBy = "freshness-test"
        };
        var factory = new TrainingStoreFactory(_databasePath);
        var analysis = new AnalysisService(factory, options);
        var dashboard = new DashboardService(factory, options);
        var history = new HistoryService(factory);
        var progress = new ProgressService(factory);
        var profiles = new ProfileService(factory, options);

        // Prime every page cache with the initial state.
        Assert.Equal(new[] { "valorant" }, await analysis.GetGamesAsync());
        Assert.Single(await history.GetSessionsAsync());
        Assert.Single((await progress.GetProgressAsync()).Sessions);
        Assert.Equal(10, (await dashboard.GetSummaryAsync()).ObservationCount);
        Assert.Equal(10, (await dashboard.GetCountsAsync()).ObservationCount);
        Assert.Empty(await profiles.GetProfilesAsync());
        Assert.Equal(10, (await analysis.AnalyzeAsync()).TotalObservations);

        // A separate store adds a second game and a profile.
        await SeedSessionAsync(
            "s2",
            "cs2",
            "aim-botz",
            start.AddHours(1),
            10,
            0.15);

        await using (var store = new TrainingStore(_databasePath))
        {
            await store.InitializeAsync();
            await store.SaveApprovedProfileAsync(
                Samples.Approved("p1", "valorant"));
        }

        Assert.Equal(new[] { "cs2", "valorant" }, await analysis.GetGamesAsync());
        Assert.Equal(2, (await history.GetSessionsAsync()).Count);
        Assert.Equal(2, (await progress.GetProgressAsync()).Sessions.Count);
        Assert.Equal(20, (await dashboard.GetSummaryAsync()).ObservationCount);
        Assert.Equal(20, (await dashboard.GetCountsAsync()).ObservationCount);
        Assert.Single(await profiles.GetProfilesAsync());
        Assert.Equal(20, (await analysis.AnalyzeAsync()).TotalObservations);

        // Excluding the second session must flow through the same caches.
        await using (var store = new TrainingStore(_databasePath))
        {
            await store.InitializeAsync();
            await store.ExcludeSessionAsync("s2", "freshness-test");
        }

        Assert.Equal(new[] { "valorant" }, await analysis.GetGamesAsync());
        Assert.Single((await progress.GetProgressAsync()).Sessions);
        Assert.Equal(10, (await dashboard.GetSummaryAsync()).ObservationCount);
        Assert.Equal(10, (await dashboard.GetCountsAsync()).ObservationCount);
        Assert.Equal(10, (await analysis.AnalyzeAsync()).TotalObservations);
    }

    [Fact]
    public async Task ProgressSqlAggregation_MatchesTheInMemoryAnalyzer()
    {
        var start = Samples.Now.AddHours(-4);
        await SeedSessionAsync(
            "a1",
            "valorant",
            "gridshot",
            start,
            12,
            0.20,
            markOneWarmUp: true);
        await SeedSessionAsync(
            "a2",
            "valorant",
            "gridshot",
            start.AddHours(1),
            10,
            0.12);
        await SeedSessionAsync(
            "b1",
            "valorant",
            "twoshot",
            start.AddHours(2),
            8,
            0.16);

        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();
        var all = await store.LoadObservationsAsync();
        var expectedAll = ProgressAnalyzer.Build(all);

        var service = new ProgressService(new TrainingStoreFactory(_databasePath));
        var report = await service.GetProgressAsync();

        AssertSameSessions(expectedAll, report.Trend);

        var expectedScenario = ProgressAnalyzer.Build(
            all.Where(x => x.ScenarioId == "gridshot"));
        var filtered = await service.GetProgressAsync("valorant", "gridshot");

        AssertSameSessions(expectedScenario, filtered.Trend);
        Assert.Equal("gridshot", filtered.ScenarioId);
    }

    [Fact]
    public async Task Progress_KeepsTheAnalyzerGroupingWhenASessionIdRepeats()
    {
        var start = Samples.Now.AddHours(-4);
        await SeedSessionAsync(
            "dup",
            "valorant",
            "gridshot",
            start,
            4,
            0.20);
        await SeedSessionAsync(
            "dup",
            "valorant",
            "twoshot",
            start.AddMinutes(30),
            6,
            0.10);
        await SeedSessionAsync(
            "unique",
            "valorant",
            "gridshot",
            start.AddHours(2),
            4,
            0.15);

        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();
        var expected = ProgressAnalyzer.Build(
            await store.LoadObservationsAsync());

        var service = new ProgressService(new TrainingStoreFactory(_databasePath));
        var report = await service.GetProgressAsync();

        AssertSameSessions(expected, report.Trend);
        var duplicate = Assert.Single(
            report.Trend.Sessions,
            x => x.SessionId == "dup");
        Assert.Equal(10, duplicate.TrialCount);
        Assert.Equal(start, duplicate.StartedUtc);
    }

    private static void AssertSameSessions(
        ProgressTrend expected,
        ProgressTrend actual)
    {
        Assert.Equal(expected.Sessions.Count, actual.Sessions.Count);

        for (var index = 0; index < expected.Sessions.Count; index++)
        {
            var left = expected.Sessions[index];
            var right = actual.Sessions[index];

            Assert.Equal(left.SessionId, right.SessionId);
            Assert.Equal(left.GameId, right.GameId);
            Assert.Equal(left.ScenarioId, right.ScenarioId);
            Assert.Equal(left.StartedUtc, right.StartedUtc);
            Assert.Equal(left.EndedUtc, right.EndedUtc);
            Assert.Equal(left.TrialCount, right.TrialCount);
            Assert.Equal(left.HitCount, right.HitCount);
            Assert.Equal(left.HitRate, right.HitRate, 10);
            Assert.Equal(
                left.MeanAbsoluteErrorRatio,
                right.MeanAbsoluteErrorRatio,
                10);
            Assert.Equal(
                left.MeanAcquisitionTimeMs,
                right.MeanAcquisitionTimeMs,
                10);
        }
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
