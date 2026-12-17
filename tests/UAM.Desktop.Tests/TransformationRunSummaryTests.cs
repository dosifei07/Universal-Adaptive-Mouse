using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Core.Validation;
using UAM.Data;

namespace UAM.Desktop.Tests;

/// <summary>
/// Phase 1 of the run-summary feature: the aggregate-only format, its dedicated
/// table and the delete/clear service. No transformation hook or UI uses it yet.
/// </summary>
public sealed class TransformationRunSummaryTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-run-summary-tests",
        Guid.NewGuid().ToString("N"));

    public TransformationRunSummaryTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A file still held by a test host is not a failure.
        }
    }

    private string DatabasePath => Path.Combine(_directory, "uam.db");

    [Fact]
    public void SummaryJson_RoundTripsTheAggregateShape()
    {
        var summary = Summary("run_001");

        var json = TransformationRunSummaryJson.Serialize(summary);
        var restored = TransformationRunSummaryJson.Deserialize(json);

        Assert.Equal(TransformationRunFormat.CurrentSchemaVersion, restored.SchemaVersion);
        Assert.Equal(summary.Id, restored.Id);
        Assert.Equal(TransformationRunStatus.Completed, restored.Status);
        Assert.Equal(3, restored.TransformedEvents);
        Assert.Equal(2, restored.PassedThroughEvents);
        Assert.Equal(summary.DirectionSectorCounts, restored.DirectionSectorCounts);
        Assert.Equal(summary.MagnitudeBucketCounts, restored.MagnitudeBucketCounts);
        Assert.Contains("\"status\":\"completed\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void SummaryJson_RejectsANewerSchemaMajorVersion()
    {
        var json = TransformationRunSummaryJson.Serialize(Summary("run_001"))
            .Replace(
                "\"schemaVersion\":\"1.0\"",
                "\"schemaVersion\":\"2.0\"",
                StringComparison.Ordinal);

        Assert.Throws<TransformationRunSummaryVersionException>(
            () => TransformationRunSummaryJson.Deserialize(json));
        Assert.False(TransformationRunSummaryJson.TryDeserialize(json, out _, out var error));
        Assert.Contains("newer than this build supports", error);
    }

    [Fact]
    public void Validator_RequiresTheDocumentedBucketCounts()
    {
        var summary = Summary("run_001") with
        {
            DirectionSectorCounts = [0, 1, 2]
        };

        Assert.Throws<ArgumentException>(
            () => TransformationRunSummaryValidator.Validate(summary));

        var negative = Summary("run_002") with
        {
            MagnitudeBucketCounts = [0, 0, -1, 0, 0, 0]
        };

        Assert.Throws<ArgumentException>(
            () => TransformationRunSummaryValidator.Validate(negative));
    }

    [Fact]
    public async Task Store_RoundTripsListsAndDeletesInItsOwnTable()
    {
        var older = Summary("run_older") with
        {
            StartedAtUtc = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc),
            EndedAtUtc = new DateTime(2026, 12, 16, 10, 5, 0, DateTimeKind.Utc)
        };
        var newer = Summary("run_newer");

        await using (var store = new TrainingStore(DatabasePath))
        {
            await store.InitializeAsync();

            await store.SaveTransformationRunSummaryAsync(older);
            await store.SaveTransformationRunSummaryAsync(newer);

            var list = await store.GetTransformationRunSummariesAsync();

            Assert.Equal(["run_newer", "run_older"], list.Select(x => x.Id));
            Assert.Equal(3, (await store.GetTransformationRunSummaryAsync("run_newer"))!.TransformedEvents);
            Assert.Null(await store.GetTransformationRunSummaryAsync("missing"));

            // Summaries never become training data.
            Assert.Empty(await store.GetSessionsAsync());
            Assert.Empty(await store.LoadObservationsAsync());
            Assert.Empty(await store.GetImportRecordsAsync());

            Assert.True(await store.DeleteTransformationRunSummaryAsync("run_newer"));
            Assert.False(await store.DeleteTransformationRunSummaryAsync("run_newer"));
            Assert.Single(await store.GetTransformationRunSummariesAsync());

            Assert.Equal(1, await store.ClearTransformationRunSummariesAsync());
            Assert.Empty(await store.GetTransformationRunSummariesAsync());
            Assert.Equal(0, await store.ClearTransformationRunSummariesAsync());
        }
    }

    [Fact]
    public async Task Service_SaveListGetDeleteAndClearStayInSync()
    {
        var service = new TransformationRunSummaryService(
            new TrainingStoreFactory(DatabasePath));
        var summary = Summary("run_service");

        await service.SaveAsync(summary);

        var list = await service.GetSummariesAsync();
        Assert.Single(list);
        Assert.Equal("run_service", list[0].Id);
        Assert.Equal("notepad.exe", list[0].ApplicationBoundary);
        Assert.Equal(
            TransformationRunStatus.Completed,
            (await service.GetSummaryAsync("run_service"))!.Status);

        Assert.True(await service.DeleteAsync("run_service"));
        Assert.Null(await service.GetSummaryAsync("run_service"));
        Assert.Empty(await service.GetSummariesAsync());

        await service.SaveAsync(Summary("run_a"));
        await service.SaveAsync(Summary("run_b"));
        Assert.Equal(2, await service.ClearAsync());
        Assert.Empty(await service.GetSummariesAsync());
    }

    [Fact]
    public async Task BackupAndRestoreKeepsStoredSummaries()
    {
        var service = new TransformationRunSummaryService(
            new TrainingStoreFactory(DatabasePath));
        await service.SaveAsync(Summary("run_backup"));

        var options = new UamApplicationOptions { DatabasePath = DatabasePath };
        var maintenance = new DatabaseMaintenanceService(options);
        var copy = await maintenance.BackupAsync(
            Path.Combine(_directory, "copy.db"));

        Assert.Equal(1, await service.ClearAsync());
        Assert.Empty(await service.GetSummariesAsync());

        await maintenance.RestoreAsync(copy);

        var restored = await new TransformationRunSummaryService(
            new TrainingStoreFactory(DatabasePath)).GetSummariesAsync();

        var summary = Assert.Single(restored);
        Assert.Equal("run_backup", summary.Id);
        Assert.Equal(3, summary.TransformedEvents);
    }

    [Fact]
    public async Task Summaries_DoNotFeedAnalysisOptimizationOrProfiles()
    {
        var factory = new TrainingStoreFactory(DatabasePath);
        var service = new TransformationRunSummaryService(factory);
        await service.SaveAsync(Summary("run_only"));

        var options = new UamApplicationOptions { DatabasePath = DatabasePath };
        var analysisService = new AnalysisService(factory, options);
        await analysisService.AnalyzeAsync();
        Assert.Empty(await analysisService.GetGamesAsync());

        var optimizationService = new OptimizationService(
            factory,
            analysisService,
            options);
        Assert.Empty(await optimizationService.GetRecommendationsAsync());

        var profileService = new ProfileService(factory, options);
        Assert.Empty(await profileService.GetProfilesAsync());

        // The summary is still stored, and no training rows appeared.
        Assert.Single(await service.GetSummariesAsync());
        await using var store = new TrainingStore(DatabasePath);
        await store.InitializeAsync();
        Assert.Empty(await store.GetSessionsAsync());
        Assert.Empty(await store.LoadObservationsAsync());
    }

    private static TransformationRunSummary Summary(string id)
    {
        return new TransformationRunSummary
        {
            Id = id,
            StartedAtUtc = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc),
            EndedAtUtc = new DateTime(2026, 12, 17, 9, 12, 4, DateTimeKind.Utc),
            AppVersion = "1.2.7",
            Platform = "linux",
            ApplicationBoundary = "notepad.exe",
            GainModeDescription = "simple horizontal/vertical gains",
            HorizontalGain = 1.2,
            VerticalGain = 1.0,
            AdapterDescription = "evdev/uinput test adapter",
            Status = TransformationRunStatus.Completed,
            BoundaryMatchedMilliseconds = 600_000,
            BoundaryWaitingMilliseconds = 124_000,
            BoundaryMatchCount = 2,
            TransformedEvents = 3,
            PassedThroughEvents = 2,
            PanicActivations = 1,
            ResumeActivations = 1,
            BypassMilliseconds = 5_000,
            DirectionSectorCounts = [1, 0, 1, 0, 1, 0, 0, 0],
            MagnitudeBucketCounts = [0, 0, 1, 1, 1, 0],
            BoundaryProbeUnavailable = false,
            InjectionFailureCount = 0,
            CapReached = false,
            IsPartial = false
        };
    }
}
