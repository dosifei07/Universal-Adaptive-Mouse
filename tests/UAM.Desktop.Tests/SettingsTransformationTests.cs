using UAM.Application;
using UAM.Desktop.ViewModels;
using UAM.Input;

namespace UAM.Desktop.Tests;

/// <summary>
/// The Settings page is the in-app start and stop for the Windows
/// transformation. These tests use a fake adapter, so they cover the page's
/// gating and lifecycle, not the Windows hook itself.
/// </summary>
public sealed class SettingsTransformationTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-transform-tests",
        Guid.NewGuid().ToString("N"));

    public SettingsTransformationTests()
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
    public async Task StartIsDisabledUntilABoundaryIsTyped()
    {
        var viewModel = await CreateAsync(new FakeAdapter(available: true));

        Assert.False(viewModel.CanStartTransformation);

        viewModel.TransformationBoundary = "notepad.exe";

        Assert.True(viewModel.CanStartTransformation);
    }

    [Fact]
    public async Task ExperimentalModeOffRefusesToStart()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter, experimentalEnabled: false);
        viewModel.TransformationBoundary = "notepad.exe";

        await viewModel.StartTransformationAsync();

        Assert.False(viewModel.IsTransforming);
        Assert.True(viewModel.HasError);
        Assert.Contains("Experimental Mode", viewModel.ErrorMessage);
        Assert.Null(adapter.Started);
    }

    [Fact]
    public async Task StartAndStopDriveTheSession()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "notepad.exe";
        viewModel.HorizontalGainText = "1.25";
        viewModel.VerticalGainText = "1.10";

        await viewModel.StartTransformationAsync();

        Assert.True(viewModel.IsTransforming);
        Assert.NotNull(adapter.Started);
        Assert.Equal("notepad.exe", adapter.Started!.ApplicationBoundary);
        Assert.Equal(1.25, adapter.Started.HorizontalGain);
        Assert.True(adapter.Started.UserActivated);
        Assert.Contains("Running", viewModel.TransformationStatusText);

        await viewModel.StopTransformationAsync();

        Assert.False(viewModel.IsTransforming);
        Assert.True(adapter.Session!.Disposed);
        Assert.Contains("42 movements replaced", viewModel.StatusMessage);
    }

    [Fact]
    public async Task InvalidGainsAreReportedAndNothingStarts()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "notepad.exe";
        viewModel.HorizontalGainText = "fast";

        await viewModel.StartTransformationAsync();

        Assert.True(viewModel.HasError);
        Assert.False(viewModel.IsTransforming);
        Assert.Null(adapter.Started);
    }

    [Fact]
    public async Task IdentityGainsAreRefused()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "notepad.exe";
        viewModel.HorizontalGainText = "1.0";
        viewModel.VerticalGainText = "1.0";

        await viewModel.StartTransformationAsync();

        Assert.True(viewModel.HasError);
        Assert.Contains("nothing to transform", viewModel.ErrorMessage);
        Assert.Null(adapter.Started);
    }

    [Fact]
    public async Task DisablingExperimentalModeStopsARunningSession()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "notepad.exe";

        await viewModel.StartTransformationAsync();
        Assert.True(viewModel.IsTransforming);

        await viewModel.DisableExperimentalModeAsync();

        Assert.False(viewModel.IsTransforming);
        Assert.True(adapter.Session!.Disposed);
    }

    [Fact]
    public async Task AnUnavailableAdapterIsReportedAndCannotStart()
    {
        var adapter = new FakeAdapter(available: false);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "notepad.exe";

        Assert.False(viewModel.IsTransformationAvailable);
        Assert.Contains("No adapter", viewModel.TransformationPlatformDetail);

        await viewModel.StartTransformationAsync();

        Assert.True(viewModel.HasError);
        Assert.False(viewModel.IsTransforming);
        Assert.Null(adapter.Started);
    }

    [Fact]
    public async Task StartIsRefusedWhileAStudySessionIsRunning()
    {
        var adapter = new FakeAdapter(available: true);
        var guard = new FileHostActivityGuard(
            Path.Combine(_directory, FileHostActivityGuard.FileName));

        Assert.True(
            guard.Acquire(
                HostInputActivity.StudySession,
                "calibration-1").Acquired);

        var viewModel = await CreateAsync(adapter, activityGuard: guard);
        viewModel.TransformationBoundary = "notepad.exe";

        Assert.False(viewModel.CanStartTransformation);

        await viewModel.StartTransformationAsync();

        Assert.True(viewModel.HasError);
        Assert.Contains(
            "study session",
            viewModel.ErrorMessage,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("calibration-1", viewModel.ErrorMessage, StringComparison.Ordinal);
        Assert.False(viewModel.IsTransforming);
        Assert.Null(adapter.Started);
    }

    [Fact]
    public async Task StoppingTransformationReleasesTheLease()
    {
        var adapter = new FakeAdapter(available: true);
        var guard = new FileHostActivityGuard(
            Path.Combine(_directory, FileHostActivityGuard.FileName));
        var viewModel = await CreateAsync(adapter, activityGuard: guard);
        viewModel.TransformationBoundary = "notepad.exe";

        await viewModel.StartTransformationAsync();

        Assert.Equal(HostInputActivity.InputTransformation, guard.Read().Activity);

        await viewModel.StopTransformationAsync();

        Assert.False(guard.Read().IsActive);

        Assert.True(
            guard.Acquire(
                HostInputActivity.StudySession,
                "calibration-1").Acquired);
    }

    [Fact]
    public async Task ABoundaryNamingUamItselfIsRefused()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "UAM.Desktop.exe";

        await viewModel.StartTransformationAsync();

        Assert.True(viewModel.HasError);
        Assert.Contains("UAM", viewModel.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(viewModel.IsTransforming);
        Assert.Null(adapter.Started);
    }

    [Fact]
    public async Task CountersRefreshWhileThePageIsOpen()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "notepad.exe";

        await viewModel.StartTransformationAsync();

        Assert.Contains("42 movements replaced", viewModel.TransformationCountersText);

        adapter.Session!.TransformedEvents = 6882;
        adapter.Session.PassedThroughEvents = 41;
        viewModel.RefreshTransformationState();

        Assert.Contains("6882 movements replaced", viewModel.TransformationCountersText);
        Assert.Contains("41 passed through", viewModel.TransformationCountersText);
    }

    [Fact]
    public async Task TheBlockedReasonFollowsTheStudySession()
    {
        // A disabled Start with no explanation is the bug this covers: the
        // card must say which session holds the host, and clear again when it
        // ends, without a reload.
        var adapter = new FakeAdapter(available: true);
        var guard = new FileHostActivityGuard(
            Path.Combine(_directory, FileHostActivityGuard.FileName));
        var viewModel = await CreateAsync(adapter, activityGuard: guard);
        viewModel.TransformationBoundary = "notepad.exe";

        Assert.False(viewModel.HasTransformationBlockedReason);
        Assert.True(viewModel.CanStartTransformation);

        Assert.True(
            guard.Acquire(
                HostInputActivity.StudySession,
                "calibration-1").Acquired);

        var raised = new List<string?>();
        viewModel.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        viewModel.RefreshTransformationState();

        Assert.Contains(
            nameof(SettingsViewModel.TransformationBlockedReason),
            raised);
        Assert.True(viewModel.HasTransformationBlockedReason);
        Assert.Contains("calibration-1", viewModel.TransformationBlockedReason);
        Assert.False(viewModel.CanStartTransformation);

        guard.Release(HostInputActivity.StudySession, "calibration-1");
        viewModel.RefreshTransformationState();

        Assert.False(viewModel.HasTransformationBlockedReason);
        Assert.Equal(string.Empty, viewModel.TransformationBlockedReason);
        Assert.True(viewModel.CanStartTransformation);
    }

    private async Task<SettingsViewModel> CreateAsync(
        FakeAdapter adapter,
        bool experimentalEnabled = true,
        IHostActivityGuard? activityGuard = null)
    {
        var mode = new FileExperimentalModeService(
            Path.Combine(_directory, "uam-experimental.json"));

        await mode.LoadAsync();

        if (experimentalEnabled)
        {
            await mode.SetEnabledAsync(
                enabled: true,
                acknowledgement: "test acknowledgement",
                utcNow: DateTime.UtcNow);
        }

        var viewModel = new SettingsViewModel(
            new UamApplicationOptions(),
            new FakeDashboardService(),
            mode,
            maintenance: null,
            transformation: new ExperimentalInputTransformationService(
                mode,
                adapter),
            activityGuard: activityGuard);

        await viewModel.RefreshAsync();

        return viewModel;
    }

    private sealed class FakeAdapter(bool available) : IInputTransformationAdapter
    {
        public InputTransformationStatus Status { get; } = new()
        {
            Platform = "test",
            IsAvailable = available,
            Detail = available ? "Test adapter." : "No adapter on this host."
        };

        public InputTransformationRequest? Started { get; private set; }

        public FakeSession? Session { get; private set; }

        public Task<IInputTransformationSession> StartAsync(
            InputTransformationRequest request,
            CancellationToken cancellationToken = default)
        {
            Started = request;
            Session = new FakeSession(request);

            return Task.FromResult<IInputTransformationSession>(Session);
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

        public long TransformedEvents { get; set; } = 42;

        public long PassedThroughEvents { get; set; } = 7;

        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            IsActive = false;
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
