using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.ViewModels;
using UAM.Input;

namespace UAM.Desktop.Tests;

/// <summary>
/// The Settings opt-in, capture wiring and honest lifecycle records. A fake
/// adapter drives the observer directly, so these tests cover the page and
/// storage path rather than an OS hook.
/// </summary>
public sealed class TransformationRunCaptureTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-run-capture-tests",
        Guid.NewGuid().ToString("N"));

    public TransformationRunCaptureTests()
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
            // A locked temp file must not fail the test run.
        }
    }

    [Fact]
    public async Task CaptureIsOffByDefaultAndStoresNothing()
    {
        var service = new RecordingSummaryService();
        var adapter = new FakeAdapter();
        var viewModel = await CreateAsync(adapter, service);

        Assert.False(viewModel.SaveRunSummary);

        viewModel.TransformationBoundary = "notepad.exe";
        await viewModel.StartTransformationAsync();

        Assert.True(viewModel.IsTransforming);
        Assert.False(viewModel.HasActiveCapture);
        Assert.Null(adapter.Started!.RunObserver);
        Assert.Equal(1.1, adapter.Started.HorizontalGain);

        await viewModel.StopTransformationAsync();

        Assert.Empty(service.Saved);
        Assert.Empty(await service.GetSummariesAsync());
        Assert.False(viewModel.HasRunSummaryErrorMessage);
    }

    [Fact]
    public async Task EnabledCaptureShowsTheIndicatorAndSavesOneCompletedRun()
    {
        var service = new RecordingSummaryService();
        var adapter = new FakeAdapter();
        var viewModel = await CreateAsync(adapter, service);

        viewModel.SaveRunSummary = true;
        viewModel.TransformationBoundary = "notepad.exe";
        viewModel.HorizontalGainText = "1.25";
        viewModel.VerticalGainText = "1.10";

        await viewModel.StartTransformationAsync();

        Assert.True(viewModel.HasActiveCapture);
        Assert.Equal("Summary capture is on for this run", viewModel.CaptureStatusText);
        Assert.False(viewModel.CanChangeRunSummaryOptIn);

        var observer = adapter.Started!.RunObserver;
        Assert.NotNull(observer);

        observer!.RecordBoundary(false);
        observer.RecordBoundary(true);
        observer.RecordTransformed(30, 0);
        observer.RecordTransformed(0, -200);
        observer.RecordTransformed(3, 4);
        observer.RecordPassedThrough();
        observer.RecordPassedThrough();
        observer.RecordPanic();
        observer.RecordResume();

        await viewModel.StopTransformationAsync();

        Assert.False(viewModel.IsTransforming);
        Assert.False(viewModel.HasActiveCapture);
        Assert.False(viewModel.HasRunSummaryErrorMessage);
        Assert.False(viewModel.SaveRunSummary);
        Assert.True(viewModel.CanChangeRunSummaryOptIn);

        var summary = Assert.Single(service.Saved);
        Assert.Equal(TransformationRunStatus.Completed, summary.Status);
        Assert.Equal("notepad.exe", summary.ApplicationBoundary);
        Assert.Equal(1.25, summary.HorizontalGain);
        Assert.Equal(1.10, summary.VerticalGain);
        Assert.Equal("test", summary.Platform);
        Assert.Equal("Test adapter.", summary.AdapterDescription);
        Assert.Equal(3, summary.TransformedEvents);
        Assert.Equal(2, summary.PassedThroughEvents);
        Assert.Equal(1, summary.PanicActivations);
        Assert.Equal(1, summary.ResumeActivations);
        Assert.Equal(1, summary.BoundaryMatchCount);
        Assert.Equal([1, 1, 1], new[]
        {
            summary.DirectionSectorCounts[0],
            summary.DirectionSectorCounts[2],
            summary.DirectionSectorCounts[7]
        });
        Assert.Equal(1, summary.MagnitudeBucketCounts[3]);
        Assert.Equal(1, summary.MagnitudeBucketCounts[5]);
        Assert.Equal(1, summary.MagnitudeBucketCounts[2]);
        Assert.Equal(
            UAM.Core.AppVersion.Of(typeof(TransformationCoordinator).Assembly),
            summary.AppVersion);
        Assert.False(File.Exists(
            Path.Combine(_directory, TransformationRunCheckpoint.FileName)));
    }

    [Fact]
    public async Task PanicAndResumeStayOneRun()
    {
        var service = new RecordingSummaryService();
        var adapter = new FakeAdapter();
        var viewModel = await CreateAsync(adapter, service);

        viewModel.SaveRunSummary = true;
        viewModel.TransformationBoundary = "notepad.exe";
        await viewModel.StartTransformationAsync();

        var observer = adapter.Started!.RunObserver!;
        observer.RecordBoundary(true);
        observer.RecordTransformed(10, 0);
        await viewModel.PanicTransformationAsync();
        observer.RecordPanic();
        observer.RecordTransformed(500, 0);
        await viewModel.ResumeTransformationAsync();
        observer.RecordResume();
        observer.RecordTransformed(10, 0);

        await viewModel.StopTransformationAsync();

        var summary = Assert.Single(service.Saved);
        Assert.Equal(TransformationRunStatus.Completed, summary.Status);
        Assert.Equal(1, summary.PanicActivations);
        Assert.Equal(1, summary.ResumeActivations);
        Assert.Equal(3, summary.TransformedEvents);
    }

    [Fact]
    public async Task CaptureSaveFailureDoesNotFailTransformation()
    {
        var service = new RecordingSummaryService
        {
            SaveFailure = new IOException("disk full")
        };
        var adapter = new FakeAdapter();
        var viewModel = await CreateAsync(adapter, service);

        viewModel.SaveRunSummary = true;
        viewModel.TransformationBoundary = "notepad.exe";
        await viewModel.StartTransformationAsync();

        adapter.Started!.RunObserver!.RecordTransformed(10, 0);

        await viewModel.StopTransformationAsync();

        Assert.False(viewModel.IsTransforming);
        Assert.False(viewModel.HasError);
        Assert.Contains("Transformation stopped", viewModel.StatusMessage);
        Assert.True(viewModel.HasRunSummaryErrorMessage);
        Assert.Contains(
            "summary could not be saved",
            viewModel.RunSummaryErrorMessage,
            StringComparison.OrdinalIgnoreCase);
        Assert.Empty(service.Saved);
        Assert.False(File.Exists(
            Path.Combine(_directory, TransformationRunCheckpoint.FileName)));
    }

    [Fact]
    public async Task DisablingExperimentalModeRecordsThatStatus()
    {
        var service = new RecordingSummaryService();
        var adapter = new FakeAdapter();
        var context = await CreateContextAsync(adapter, service);
        var viewModel = context.Input;

        viewModel.SaveRunSummary = true;
        viewModel.TransformationBoundary = "notepad.exe";
        await viewModel.StartTransformationAsync();

        await context.Settings.DisableExperimentalModeAsync();

        var summary = Assert.Single(service.Saved);
        Assert.Equal(
            TransformationRunStatus.ExperimentalModeDisabled,
            summary.Status);
    }

    [Fact]
    public async Task QuitRecordsThatStatus()
    {
        var service = new RecordingSummaryService();
        var adapter = new FakeAdapter();
        var viewModel = await CreateAsync(adapter, service);

        viewModel.SaveRunSummary = true;
        viewModel.TransformationBoundary = "notepad.exe";
        await viewModel.StartTransformationAsync();

        await viewModel.StopTransformationAsync(
            TransformationRunStatus.ApplicationQuit);

        var summary = Assert.Single(service.Saved);
        Assert.Equal(TransformationRunStatus.ApplicationQuit, summary.Status);
    }

    [Fact]
    public async Task UnfinishedMarkerBecomesAnInterruptedPartialRecord()
    {
        var service = new RecordingSummaryService();
        var checkpoint = TransformationRunCheckpoint.ForDatabase(
            Path.Combine(_directory, "uam.db"));

        checkpoint.Write(new TransformationRunCaptureContext
        {
            Id = "run_interrupted",
            StartedAtUtc = new DateTime(2026, 12, 17, 8, 0, 0, DateTimeKind.Utc),
            AppVersion = "1.2.7",
            Platform = "linux",
            ApplicationBoundary = "sober",
            GainModeDescription = InputTransformationRequest.SimpleGainModeDescription,
            HorizontalGain = 1.1,
            VerticalGain = 1.0,
            AdapterDescription = "test adapter"
        });

        var adapter = new FakeAdapter();
        var viewModel = await CreateAsync(adapter, service);

        var summary = Assert.Single(service.Saved);
        Assert.Equal("run_interrupted", summary.Id);
        Assert.Equal(TransformationRunStatus.Interrupted, summary.Status);
        Assert.True(summary.IsPartial);
        Assert.Equal(0, summary.TransformedEvents);
        Assert.Equal("sober", summary.ApplicationBoundary);
        Assert.False(File.Exists(
            Path.Combine(_directory, TransformationRunCheckpoint.FileName)));
    }

    [Fact]
    public void StatusLabelsCoverEveryLifecycleValue()
    {
        Assert.Equal(
            "Completed",
            TransformationRunRowViewModel.StatusLabel(TransformationRunStatus.Completed));
        Assert.Equal(
            "Stopped",
            TransformationRunRowViewModel.StatusLabel(
                TransformationRunStatus.ExperimentalModeDisabled));
        Assert.Equal(
            "Stopped",
            TransformationRunRowViewModel.StatusLabel(
                TransformationRunStatus.ApplicationQuit));
        Assert.Equal(
            "Interrupted",
            TransformationRunRowViewModel.StatusLabel(
                TransformationRunStatus.Interrupted));
        Assert.Equal(
            "Truncated",
            TransformationRunRowViewModel.StatusLabel(
                TransformationRunStatus.Truncated));
        Assert.Equal(
            "Capture failed",
            TransformationRunRowViewModel.StatusLabel(
                TransformationRunStatus.CaptureFailed));
    }

    private async Task<InputViewModel> CreateAsync(
        FakeAdapter adapter,
        ITransformationRunSummaryService service)
    {
        return (await CreateContextAsync(adapter, service)).Input;
    }

    private async Task<(InputViewModel Input, SettingsViewModel Settings)> CreateContextAsync(
        FakeAdapter adapter,
        ITransformationRunSummaryService service)
    {
        var mode = new FileExperimentalModeService(
            Path.Combine(_directory, "uam-experimental.json"));

        await mode.LoadAsync();
        await mode.SetEnabledAsync(
            enabled: true,
            acknowledgement: "test acknowledgement",
            utcNow: DateTime.UtcNow);

        var options = new UamApplicationOptions
        {
            DatabasePath = Path.Combine(_directory, "uam.db")
        };
        var coordinator = new TransformationCoordinator(
            new ExperimentalInputTransformationService(mode, adapter),
            runSummaries: service,
            databasePath: options.DatabasePath);
        var input = new InputViewModel(coordinator, mode);
        var settings = new SettingsViewModel(
            options,
            new FakeDashboardService(),
            mode,
            coordinator: coordinator);

        await input.RefreshAsync();
        await settings.RefreshAsync();

        return (input, settings);
    }

    private sealed class RecordingSummaryService : ITransformationRunSummaryService
    {
        public List<TransformationRunSummary> Saved { get; } = [];

        public Exception? SaveFailure { get; set; }

        public Task SaveAsync(
            TransformationRunSummary summary,
            CancellationToken cancellationToken = default)
        {
            if (SaveFailure is not null)
            {
                return Task.FromException(SaveFailure);
            }

            Saved.Add(summary);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<TransformationRunSummary>> GetSummariesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TransformationRunSummary>>(
                Saved.OrderByDescending(x => x.StartedAtUtc).ToList());

        public Task<TransformationRunSummary?> GetSummaryAsync(
            string id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Saved.FirstOrDefault(x => x.Id == id));

        public Task<bool> DeleteAsync(
            string id,
            CancellationToken cancellationToken = default)
        {
            var removed = Saved.RemoveAll(x => x.Id == id) > 0;
            return Task.FromResult(removed);
        }

        public Task<int> ClearAsync(CancellationToken cancellationToken = default)
        {
            var count = Saved.Count;
            Saved.Clear();
            return Task.FromResult(count);
        }
    }

    private sealed class FakeAdapter : IInputTransformationAdapter
    {
        public InputTransformationStatus Status { get; } = new()
        {
            Platform = "test",
            IsAvailable = true,
            Detail = "Test adapter."
        };

        public InputTransformationRequest? Started { get; private set; }

        public Task<IInputTransformationSession> StartAsync(
            InputTransformationRequest request,
            CancellationToken cancellationToken = default)
        {
            Started = request;
            return Task.FromResult<IInputTransformationSession>(
                new FakeSession(request));
        }
    }

    private sealed class FakeSession(InputTransformationRequest request) :
        IInputTransformationSession
    {
        public string ApplicationBoundary => request.ApplicationBoundary;

        public string Platform => "test";

        public double HorizontalGain => request.HorizontalGain;

        public double VerticalGain => request.VerticalGain;

        public bool IsActive { get; private set; } = true;

        public long TransformedEvents => 0;

        public long PassedThroughEvents => 0;

        public InputTransformationDiagnostics Diagnostics => new()
        {
            BoundaryMatched = true,
            GainModeDescription = request.GainModeDescription,
            IsBypassed = false,
            TransformedEvents = 0,
            PassedThroughEvents = 0
        };

        public void Panic()
        {
        }

        public void Resume()
        {
        }

        public ValueTask DisposeAsync()
        {
            IsActive = false;
            return ValueTask.CompletedTask;
        }
    }
}
