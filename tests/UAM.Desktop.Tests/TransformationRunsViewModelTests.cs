using System.Reflection;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// The dedicated Transformation runs review page: list, detail, empty and
/// partial states, delete/clear confirmation, descriptive wording and the
/// absence of any profile-adjustment action.
/// </summary>
public sealed class TransformationRunsViewModelTests
{
    [Fact]
    public async Task EmptyStateExplainsTheOptIn()
    {
        var service = new FakeSummaryService();
        var viewModel = new TransformationRunsViewModel(service);

        await viewModel.RefreshAsync();

        Assert.True(viewModel.HasLoaded);
        Assert.True(viewModel.IsEmpty);
        Assert.False(viewModel.HasRuns);
        Assert.False(viewModel.HasSelectedRun);
        Assert.Contains("before starting", viewModel.EmptyStateText);
        Assert.Contains("Save a private summary of this run", viewModel.EmptyStateText);
    }

    [Fact]
    public async Task ListShowsDateBoundaryStatusAndFactualSummary()
    {
        var service = new FakeSummaryService();
        service.Items.AddRange(new[]
        {
            Summary("run_completed", boundary: "notepad.exe", transformed: 1204),
            ZeroSummary("run_zero", "sober"),
            Summary(
                "run_disabled",
                status: TransformationRunStatus.ExperimentalModeDisabled),
            Summary("run_quit", status: TransformationRunStatus.ApplicationQuit),
            Summary(
                "run_interrupted",
                status: TransformationRunStatus.Interrupted),
            Summary("run_truncated", status: TransformationRunStatus.Truncated),
            Summary(
                "run_failed",
                status: TransformationRunStatus.CaptureFailed,
                isPartial: true)
        });

        var viewModel = new TransformationRunsViewModel(service);
        await viewModel.RefreshAsync();

        Assert.True(viewModel.HasLoaded);
        Assert.False(viewModel.IsEmpty);
        Assert.Equal(7, viewModel.Runs.Count);

        var completed = Row(viewModel, "run_completed");
        Assert.Equal("Completed", completed.StatusText);
        Assert.Equal("2026-12-17 09:00 UTC", completed.StartedText);
        Assert.Equal("12m 04s", completed.DurationText);
        Assert.Equal("notepad.exe", completed.BoundaryText);
        Assert.Equal(
            "notepad.exe · 12m 04s · 1,204 movements transformed",
            completed.ShortSummary);
        Assert.Equal("1,204", completed.TransformedCountText);

        var zero = Row(viewModel, "run_zero");
        Assert.Contains("no transformed movement observed", zero.ShortSummary);
        Assert.False(zero.HasTransformedMovement);

        var disabled = Row(viewModel, "run_disabled");
        Assert.Equal("Stopped", disabled.StatusText);
        Assert.Contains("Experimental Mode was turned off", disabled.LifecycleDetailText);

        var quit = Row(viewModel, "run_quit");
        Assert.Equal("Stopped", quit.StatusText);
        Assert.Contains("app quit", quit.LifecycleDetailText);

        Assert.Equal("Interrupted", Row(viewModel, "run_interrupted").StatusText);
        Assert.Equal("Truncated", Row(viewModel, "run_truncated").StatusText);
        Assert.Equal("Capture failed", Row(viewModel, "run_failed").StatusText);

        // The first run is selected after a load so a detail view is visible.
        Assert.NotNull(viewModel.SelectedRun);
    }

    [Fact]
    public async Task DetailSectionsDescribeConfigurationActivityAndBuckets()
    {
        var service = new FakeSummaryService();
        service.Items.Add(Summary("run_detail"));
        var viewModel = new TransformationRunsViewModel(service);
        await viewModel.RefreshAsync();

        viewModel.SelectedRun = Row(viewModel, "run_detail");

        Assert.Equal("notepad.exe", viewModel.ConfigurationBoundaryText);
        Assert.Equal("linux", viewModel.ConfigurationPlatformText);
        Assert.Contains("Simple", viewModel.ConfigurationGainModeText);
        Assert.Contains("1.2x", viewModel.ConfigurationGainsText);
        Assert.Contains("1x", viewModel.ConfigurationGainsText);
        Assert.Equal("1.2.7", viewModel.ConfigurationAppVersionText);
        Assert.Equal("evdev/uinput test adapter", viewModel.ConfigurationAdapterText);

        Assert.Equal("10m 00s", viewModel.MatchedTimeText);
        Assert.Equal("2m 04s", viewModel.WaitingTimeText);
        Assert.Contains("2 matched transition(s)", viewModel.BoundaryMatchCountText);
        Assert.Equal("1,204", viewModel.TransformedCountText);
        Assert.Equal("900", viewModel.PassedThroughCountText);
        Assert.Contains("1 panic activation(s)", viewModel.PanicResumeText);
        Assert.Contains("1 resume(s)", viewModel.PanicResumeText);
        Assert.Contains("5s in bypass", viewModel.PanicResumeText);

        Assert.True(viewModel.HasMovementObserved);
        Assert.Equal(8, viewModel.DirectionBuckets.Count);
        Assert.Equal(6, viewModel.MagnitudeBuckets.Count);
        Assert.Equal("Right", viewModel.DirectionBuckets[0].Label);
        Assert.Equal("Up", viewModel.DirectionBuckets[2].Label);
        Assert.Equal("under 1 px", viewModel.MagnitudeBuckets[0].Label);
        Assert.Equal("over 150 px", viewModel.MagnitudeBuckets[5].Label);
        Assert.Equal("1", viewModel.DirectionBuckets[0].CountText);
        Assert.Equal("1", viewModel.DirectionBuckets[2].CountText);
        Assert.Equal("1", viewModel.MagnitudeBuckets[2].CountText);
        Assert.Equal("1", viewModel.MagnitudeBuckets[3].CountText);
        Assert.Equal("1", viewModel.MagnitudeBuckets[5].CountText);

        Assert.Contains("Capture completed", viewModel.CompletenessText);
        Assert.Equal("No quality notes were recorded.", viewModel.QualityNotesText);
        Assert.Contains("game outcomes", viewModel.LimitsText);
        Assert.Contains("aim error", viewModel.LimitsText);
        Assert.Contains("hit rate", viewModel.LimitsText);
        Assert.Contains("3D sensitivity", viewModel.LimitsText);
        Assert.Contains("does not", viewModel.LimitsText);
        Assert.Contains("input device", viewModel.PlatformCaveatText);
        Assert.Contains("compositor reporting the front window", viewModel.PlatformCaveatText);
    }

    [Fact]
    public async Task ZeroMovementPartialFailedAndQualityStatesAreHonest()
    {
        var service = new FakeSummaryService();
        service.Items.Add(ZeroSummary("run_zero", "sober"));
        service.Items.Add(Summary(
            "run_partial",
            status: TransformationRunStatus.Interrupted,
            isPartial: true,
            probeUnavailable: true,
            injectionFailures: 2,
            capReached: true));
        service.Items.Add(Summary(
            "run_failed",
            status: TransformationRunStatus.CaptureFailed,
            isPartial: true));

        var viewModel = new TransformationRunsViewModel(service);
        await viewModel.RefreshAsync();

        viewModel.SelectedRun = Row(viewModel, "run_zero");
        Assert.False(viewModel.HasMovementObserved);
        Assert.Equal(
            "No transformed movement observed in this run.",
            viewModel.MovementNote);

        viewModel.SelectedRun = Row(viewModel, "run_partial");
        Assert.True(viewModel.HasMovementObserved);
        Assert.Contains("Interrupted", viewModel.CompletenessText);
        Assert.Contains("partial", viewModel.CompletenessText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("global mode", viewModel.QualityNotesText);
        Assert.Contains("2 injected movement write(s) failed", viewModel.QualityNotesText);
        Assert.Contains("documented limit", viewModel.QualityNotesText);
        Assert.Contains("incomplete", viewModel.QualityNotesText);

        viewModel.SelectedRun = Row(viewModel, "run_failed");
        Assert.Contains("Capture failed", viewModel.CompletenessText);
        Assert.Contains("could not be recorded completely", viewModel.QualityNotesText);
    }

    [Fact]
    public async Task DeleteOneAndConfirmedClearAllUpdateTheList()
    {
        var service = new FakeSummaryService();
        service.Items.Add(Summary("run_a"));
        service.Items.Add(Summary("run_b"));
        var viewModel = new TransformationRunsViewModel(service);
        await viewModel.RefreshAsync();

        viewModel.SelectedRun = Row(viewModel, "run_a");
        await viewModel.DeleteSelectedRunAsync();

        Assert.Equal(["run_a"], service.DeleteCalls);
        Assert.Single(viewModel.Runs);
        Assert.Equal("run_b", viewModel.Runs[0].Id);
        Assert.Contains("Deleted the summary", viewModel.StatusMessage);

        // Clear all needs the explicit confirmation step first.
        viewModel.RequestClearAll();
        Assert.True(viewModel.HasPendingClearAll);
        Assert.Equal(0, service.ClearCalls);
        Assert.Single(viewModel.Runs);

        await viewModel.ConfirmClearAllCommand.ExecuteAsync(null);

        Assert.Equal(1, service.ClearCalls);
        Assert.False(viewModel.HasPendingClearAll);
        Assert.Empty(viewModel.Runs);
        Assert.True(viewModel.IsEmpty);
        Assert.Contains("Deleted 1 stored run summary", viewModel.StatusMessage);

        // A second confirmation without a pending prompt changes nothing.
        await viewModel.ConfirmClearAllAsync();
        Assert.Equal(1, service.ClearCalls);
    }

    [Fact]
    public async Task ClearAllCanBeCancelledAndDoesNotDelete()
    {
        var service = new FakeSummaryService();
        service.Items.Add(Summary("run_a"));
        var viewModel = new TransformationRunsViewModel(service);
        await viewModel.RefreshAsync();

        viewModel.RequestClearAll();
        Assert.True(viewModel.HasPendingClearAll);
        Assert.Contains("Delete all 1 stored", viewModel.PendingClearAllText);

        viewModel.CancelClearAllCommand.Execute(null);

        Assert.False(viewModel.HasPendingClearAll);
        Assert.Equal(0, service.ClearCalls);
        Assert.Single(viewModel.Runs);
    }

    [Fact]
    public async Task UnconfirmedClearAllDoesNothing()
    {
        var service = new FakeSummaryService();
        service.Items.Add(Summary("run_a"));
        var viewModel = new TransformationRunsViewModel(service);
        await viewModel.RefreshAsync();

        await viewModel.ConfirmClearAllAsync();

        Assert.Equal(0, service.ClearCalls);
        Assert.Single(viewModel.Runs);
    }

    [Fact]
    public async Task DisplayedWordingStaysDescriptive()
    {
        var service = new FakeSummaryService();
        service.Items.Add(Summary("run_descriptive"));
        service.Items.Add(ZeroSummary("run_zero_descriptive", "sober"));
        service.Items.Add(Summary(
            "run_partial_descriptive",
            status: TransformationRunStatus.CaptureFailed,
            isPartial: true,
            probeUnavailable: true,
            injectionFailures: 1,
            capReached: true));

        var viewModel = new TransformationRunsViewModel(service);
        await viewModel.RefreshAsync();

        var banned = new[]
        {
            "performance", "improvement", "best", "score", "confidence",
            "recommend", "optimize", "apply"
        };

        var texts = new List<string>
        {
            viewModel.Title,
            viewModel.Description,
            viewModel.EmptyStateText
        };

        foreach (var row in viewModel.Runs)
        {
            viewModel.SelectedRun = row;
            Assert.Null(viewModel.ErrorMessage);

            texts.AddRange(row.GetType()
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.PropertyType == typeof(string))
                .Select(property => property.GetValue(row) as string)
                .Where(value => value is not null)!);

            texts.AddRange(typeof(TransformationRunsViewModel)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.PropertyType == typeof(string))
                .Select(property => property.GetValue(viewModel) as string)
                .Where(value => value is not null)!);

            texts.AddRange(viewModel.DirectionBuckets.Select(bucket => bucket.Label));
            texts.AddRange(viewModel.MagnitudeBuckets.Select(bucket => bucket.Label));
        }

        foreach (var text in texts.Where(value => !string.IsNullOrWhiteSpace(value)))
        {
            foreach (var word in banned)
            {
                Assert.DoesNotContain(
                    word,
                    text,
                    StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void PageExposesNoProfileAdjustmentAction()
    {
        var forbidden = new[]
        {
            "Apply", "Optimize", "Recommend", "Approve", "Profile",
            "Analysis", "Analyze", "Send", "Export", "Import"
        };

        var viewModelNames = typeof(TransformationRunsViewModel)
            .GetMembers(BindingFlags.Public | BindingFlags.Instance |
                BindingFlags.DeclaredOnly)
            .Select(member => member.Name)
            .Concat(typeof(TransformationRunRowViewModel)
                .GetMembers(BindingFlags.Public | BindingFlags.Instance |
                    BindingFlags.DeclaredOnly)
                .Select(member => member.Name))
            .Concat(typeof(TransformationRunBucketCount)
                .GetMembers(BindingFlags.Public | BindingFlags.Instance |
                    BindingFlags.DeclaredOnly)
                .Select(member => member.Name));

        foreach (var name in viewModelNames)
        {
            foreach (var word in forbidden)
            {
                Assert.DoesNotContain(
                    word,
                    name,
                    StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task SelectedRunChangeRefreshesDetailWithoutReload()
    {
        var service = new FakeSummaryService();
        service.Items.Add(Summary("run_a", boundary: "notepad.exe"));
        service.Items.Add(Summary("run_b", boundary: "sober"));
        var viewModel = new TransformationRunsViewModel(service);
        await viewModel.RefreshAsync();

        viewModel.SelectedRun = Row(viewModel, "run_a");
        Assert.Equal("notepad.exe", viewModel.ConfigurationBoundaryText);

        viewModel.SelectedRun = Row(viewModel, "run_b");
        Assert.Equal("sober", viewModel.ConfigurationBoundaryText);
        Assert.Equal(1, service.ListCalls);
    }

    private static TransformationRunRowViewModel Row(
        TransformationRunsViewModel viewModel,
        string id)
    {
        return viewModel.Runs.Single(x => x.Id == id);
    }

    private static TransformationRunSummary Summary(
        string id,
        string boundary = "notepad.exe",
        TransformationRunStatus status = TransformationRunStatus.Completed,
        long transformed = 1204,
        bool isPartial = false,
        bool probeUnavailable = false,
        long injectionFailures = 0,
        bool capReached = false)
    {
        return new TransformationRunSummary
        {
            Id = id,
            StartedAtUtc = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc),
            EndedAtUtc = new DateTime(2026, 12, 17, 9, 12, 4, DateTimeKind.Utc),
            AppVersion = "1.2.7",
            Platform = "linux",
            ApplicationBoundary = boundary,
            GainModeDescription = "Simple X/Y (horizontal and vertical gain)",
            HorizontalGain = 1.2,
            VerticalGain = 1.0,
            AdapterDescription = "evdev/uinput test adapter",
            Status = status,
            BoundaryMatchedMilliseconds = 600_000,
            BoundaryWaitingMilliseconds = 124_000,
            BoundaryMatchCount = 2,
            TransformedEvents = transformed,
            PassedThroughEvents = 900,
            PanicActivations = 1,
            ResumeActivations = 1,
            BypassMilliseconds = 5_000,
            DirectionSectorCounts = transformed > 0
                ? [1, 0, 1, 0, 1, 0, 0, 0]
                : [0, 0, 0, 0, 0, 0, 0, 0],
            MagnitudeBucketCounts = transformed > 0
                ? [0, 0, 1, 1, 0, 1]
                : [0, 0, 0, 0, 0, 0],
            BoundaryProbeUnavailable = probeUnavailable,
            InjectionFailureCount = injectionFailures,
            CapReached = capReached,
            IsPartial = isPartial
        };
    }

    private static TransformationRunSummary ZeroSummary(
        string id,
        string boundary)
    {
        return Summary(
            id,
            boundary: boundary,
            transformed: 0) with
        {
            PassedThroughEvents = 0,
            PanicActivations = 0,
            ResumeActivations = 0,
            BypassMilliseconds = 0
        };
    }

    private sealed class FakeSummaryService : ITransformationRunSummaryService
    {
        public List<TransformationRunSummary> Items { get; } = [];

        public List<string> DeleteCalls { get; } = [];

        public int ClearCalls { get; private set; }

        public int ListCalls { get; private set; }

        public Task SaveAsync(
            TransformationRunSummary summary,
            CancellationToken cancellationToken = default)
        {
            Items.RemoveAll(x => x.Id == summary.Id);
            Items.Add(summary);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<TransformationRunSummary>> GetSummariesAsync(
            CancellationToken cancellationToken = default)
        {
            ListCalls++;
            return Task.FromResult<IReadOnlyList<TransformationRunSummary>>(
                Items.OrderByDescending(x => x.StartedAtUtc).ToList());
        }

        public Task<TransformationRunSummary?> GetSummaryAsync(
            string id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.FirstOrDefault(x => x.Id == id));

        public Task<bool> DeleteAsync(
            string id,
            CancellationToken cancellationToken = default)
        {
            DeleteCalls.Add(id);
            return Task.FromResult(Items.RemoveAll(x => x.Id == id) > 0);
        }

        public Task<int> ClearAsync(CancellationToken cancellationToken = default)
        {
            ClearCalls++;
            var count = Items.Count;
            Items.Clear();
            return Task.FromResult(count);
        }
    }
}
