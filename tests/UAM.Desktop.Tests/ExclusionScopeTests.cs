using UAM.Application;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Desktop.Tests;

/// <summary>
/// A session-level exclusion tag stays with the stored data, but it must not
/// reach the pages that report usable training data. The dashboard, aim
/// analysis and optimization read observations through the application
/// services, so those services are where the filter has to hold.
/// </summary>
public sealed class ExclusionScopeTests : IDisposable
{
    private readonly string _directory;
    private readonly string _databasePath;
    private readonly UamApplicationOptions _options;

    public ExclusionScopeTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "uam-exclusion-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
        _options = new UamApplicationOptions
        {
            DatabasePath = _databasePath,
            ApprovedBy = "exclusion-test"
        };
    }

    private async Task SeedAsync(bool tagged, string sessionId = "session-001")
    {
        var start = DateTime.UtcNow.AddHours(-2);
        var data = Enumerable.Range(0, 40)
            .Select(index => new TrainingObservation
            {
                SessionId = sessionId,
                GameId = "valorant",
                ScenarioId = "gridshot",
                TimestampUtc = start.AddSeconds(index),
                DirectionDegrees = 0,
                SpeedPixelsPerSecond = 650,
                SignedErrorRatio = 0.5,
                AcquisitionTimeMs = 400,
                Hit = false,
                MovementKind = MovementKind.Flick,
                ExclusionReason = tagged
                    ? StudyExclusionReasons.PointerConfinementUnavailable
                    : null
            })
            .ToList();

        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();

        Assert.Equal(40, (await store.SaveObservationsAsync(data)).SavedCount);
    }

    private (
        DashboardService Dashboard,
        AnalysisService Analysis,
        OptimizationService Optimization) Services()
    {
        var factory = new TrainingStoreFactory(_databasePath);
        var analysis = new AnalysisService(factory, _options);

        return (
            new DashboardService(factory, _options),
            analysis,
            new OptimizationService(factory, analysis, _options));
    }

    [Fact]
    public async Task TaggedRowsAreStoredButDoNotReachTheDashboardAnalysisOrOptimization()
    {
        await SeedAsync(tagged: true);
        var (dashboard, analysis, optimization) = Services();

        var summary = await dashboard.GetSummaryAsync();

        Assert.Equal(0, summary.ObservationCount);
        Assert.False(summary.HasData);

        var result = await analysis.AnalyzeAsync();

        Assert.Equal(0, result.TotalObservations);
        Assert.False(result.HasData);
        Assert.Empty(await analysis.GetGamesAsync());

        // With no usable observation left there is nothing to recommend from.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => optimization.GenerateAsync());
    }

    [Fact]
    public async Task UntaggedRowsStillReachEveryPage()
    {
        await SeedAsync(tagged: false);
        var (dashboard, analysis, _) = Services();

        var summary = await dashboard.GetSummaryAsync();

        Assert.Equal(40, summary.ObservationCount);
        Assert.True(summary.HasData);

        var result = await analysis.AnalyzeAsync();

        Assert.Equal(40, result.TotalObservations);
        Assert.True(result.HasData);
        Assert.Equal(new[] { "valorant" }, await analysis.GetGamesAsync());
    }

    [Fact]
    public async Task ATaggedSessionDoesNotHideAnUntaggedSessionsData()
    {
        await SeedAsync(tagged: true, sessionId: "session-tagged");
        await SeedAsync(tagged: false, sessionId: "session-clean");
        var (dashboard, analysis, _) = Services();

        Assert.Equal(40, (await dashboard.GetSummaryAsync()).ObservationCount);
        Assert.Equal(40, (await analysis.AnalyzeAsync()).TotalObservations);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may still hold the file briefly; the temp directory is disposable.
        }
    }
}
