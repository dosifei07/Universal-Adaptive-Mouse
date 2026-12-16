using System.Text;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Item 9: large import progress, cancellation with clean rollback/idempotence,
/// and background cache warming after a successful import.
/// </summary>
public sealed class ImportProgressTests : IDisposable
{
    private static readonly DateTime Start =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-import-progress-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;
    private readonly TrainingStoreFactory _factory;

    public ImportProgressTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
        _factory = new TrainingStoreFactory(_databasePath);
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

    private string WriteDocument(string sessionId, int count)
    {
        var document = new TrainingDocument
        {
            Provider = ProviderRegistry.CanonicalJson,
            CaptureMethod = "unit-test",
            SourceSessionId = sessionId,
            Observations = Enumerable.Range(0, count).Select(i => new TrainingObservation
            {
                SessionId = sessionId,
                GameId = "valorant",
                ScenarioId = "gridshot",
                TimestampUtc = Start.AddMilliseconds(i * 8),
                DirectionDegrees = i % 360,
                SpeedPixelsPerSecond = 650,
                SignedErrorRatio = 0.1,
                AcquisitionTimeMs = 300,
                Hit = true,
                MovementKind = MovementKind.Flick
            }).ToList()
        };
        var path = Path.Combine(_directory, sessionId + ".json");
        File.WriteAllText(path, TrainingDocumentJson.Serialize(document));
        return path;
    }

    private sealed class RecordingProgress : IProgress<ImportProgress>
    {
        public List<ImportProgress> Updates { get; } = [];

        public void Report(ImportProgress value) => Updates.Add(value);
    }

    [Fact]
    public async Task ImportFileWithProgress_ReportsStagesAndMonotonicFraction()
    {
        var path = WriteDocument("progress-session", 2500);
        var progress = new RecordingProgress();
        var service = new ImportService(_factory);

        var result = await service.ImportFileWithProgressAsync(path, progress);

        Assert.Equal(ImportOutcome.Imported, result.Outcome);
        Assert.Equal(2500, result.SavedCount);
        Assert.Contains(progress.Updates, x => x.Stage == ImportStage.Reading);
        Assert.Contains(progress.Updates, x => x.Stage == ImportStage.Validating);
        Assert.Contains(progress.Updates, x => x.Stage == ImportStage.Storing);
        Assert.Contains(progress.Updates, x => x.Stage == ImportStage.Completed);
        Assert.Contains(progress.Updates, x => x.Fraction == 1);
        Assert.All(progress.Updates, x => Assert.InRange(x.Fraction, 0, 1));
        Assert.Equal(
            progress.Updates.Select(x => x.Fraction).OrderBy(x => x),
            progress.Updates.Select(x => x.Fraction));
    }

    [Fact]
    public async Task CancelledImport_LeavesNoPartialRowsAndRetryIsIdempotent()
    {
        var path = WriteDocument("cancel-session", 12000);
        var service = new ImportService(_factory);
        using var cancellation = new CancellationTokenSource();
        var progress = new Progress<ImportProgress>(update =>
        {
            if (update.Stage == ImportStage.Storing &&
                update.ProcessedObservations >= 1000)
            {
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ImportFileWithProgressAsync(
                path, progress, cancellation.Token));

        await using (var store = await _factory.CreateAsync())
        {
            Assert.Empty(await store.GetSessionsAsync());
            Assert.Empty(await store.GetImportRecordsAsync());
            Assert.Empty(await store.LoadObservationsAsync());
        }

        // A retry after cancellation succeeds exactly once; a third call is
        // a duplicate that stores nothing again.
        var retry = await service.ImportFileWithProgressAsync(path, null);
        var duplicate = await service.ImportFileWithProgressAsync(path, null);
        Assert.Equal(ImportOutcome.Imported, retry.Outcome);
        Assert.Equal(12000, retry.SavedCount);
        Assert.Equal(ImportOutcome.Duplicate, duplicate.Outcome);
        Assert.Equal(0, duplicate.SavedCount);

        await using (var store = await _factory.CreateAsync())
        {
            Assert.Equal(12000, (await store.LoadObservationsAsync()).Count);
            Assert.Single(await store.GetImportRecordsAsync());
        }
    }

    [Fact]
    public async Task IntegrationsViewModel_ShowsProgressAndWarmsCacheAfterImport()
    {
        var path = WriteDocument("vm-session", 40);
        var warmed = 0;
        var warmStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var lab = new LabSessionService(new ImportService(_factory));
        var vm = new IntegrationsViewModel(
            lab,
            null,
            new StubStudySessionAttemptService(),
            importService: new ImportService(_factory),
            warmCache: async _ =>
            {
                Interlocked.Increment(ref warmed);
                warmStarted.TrySetResult();
                await release.Task;
            });

        await vm.ImportFileAsync(path);

        Assert.False(vm.HasError);
        Assert.False(vm.IsImporting);
        Assert.Equal(1, vm.ImportProgressFraction);
        Assert.Contains("Imported 40", vm.ImportStatusMessage);
        await warmStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, warmed);
        Assert.Contains("Warming", vm.CacheWarmStatus);
        release.SetResult();
        await vm.CacheWarmTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Analysis cache is warm.", vm.CacheWarmStatus);
    }

    [Fact]
    public async Task IntegrationsViewModel_CancelImportRollsBackAndReportsIt()
    {
        var path = WriteDocument("vm-cancel", 5000);
        var lab = new LabSessionService(new ImportService(_factory));
        var vm = new IntegrationsViewModel(
            lab,
            null,
            new StubStudySessionAttemptService(),
            importService: new BlockingImportService());

        var run = vm.ImportFileAsync(path);
        vm.CancelImportCommand.Execute(null);
        await run;

        Assert.False(vm.IsImporting);
        Assert.Contains("cancelled", vm.ImportStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rolled back", vm.ImportStatusMessage);
        Assert.Empty(await new DataManagementService(_factory).GetSessionsAsync());
    }

    [Fact]
    public async Task WarmObservationsCache_PreparesSharedSnapshot()
    {
        var path = WriteDocument("warm-session", 20);
        await new ImportService(_factory).ImportFileAsync(path);

        await _factory.WarmObservationsCacheAsync();

        // Second warm call is cheap and both produce cached results without
        // touching an uninitialized database.
        await _factory.WarmObservationsCacheAsync();
        var sessions = await new DataManagementService(_factory).GetSessionsAsync();
        Assert.Single(sessions);
    }

    private sealed class BlockingImportService : IImportService
    {
        public Task<ImportResult> ImportFileAsync(
            string filePath,
            CancellationToken cancellationToken = default) =>
            ImportFileWithProgressAsync(filePath, null, cancellationToken);

        public async Task<ImportResult> ImportFileWithProgressAsync(
            string filePath,
            IProgress<ImportProgress>? progress,
            CancellationToken cancellationToken = default)
        {
            progress?.Report(new ImportProgress
            {
                Stage = ImportStage.Reading,
                Message = "Reading"
            });
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }

        public Task<ImportResult> ImportContentAsync(
            string content,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ImportResult> ImportDocumentAsync(
            TrainingDocument document,
            string contentHash,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ImportRecord>> GetImportsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ImportRecord>>([]);
    }
}
