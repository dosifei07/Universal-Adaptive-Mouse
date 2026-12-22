using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Navigation;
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
        var context = await CreateContextAsync(adapter, experimentalEnabled: false);
        var viewModel = context.Input;
        var settings = context.Settings;
        viewModel.TransformationBoundary = "notepad.exe";

        await viewModel.StartTransformationAsync();

        Assert.False(viewModel.IsTransforming);
        Assert.False(viewModel.HasError);
        Assert.True(viewModel.HasTransformationErrorMessage);
        Assert.Contains(
            "Experimental Mode",
            viewModel.TransformationErrorMessage);
        Assert.Null(adapter.Started);
        Assert.True(viewModel.ShowsExperimentalGate);

        // Turning Experimental Mode on in Settings clears the refusal.
        settings.AcknowledgeAimlabsWarning = true;
        await settings.EnableExperimentalModeAsync();

        Assert.False(viewModel.HasTransformationErrorMessage);
        Assert.False(viewModel.ShowsExperimentalGate);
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
        Assert.StartsWith("Transforming —", viewModel.TransformationStatusText);

        await viewModel.StopTransformationAsync();

        Assert.False(viewModel.IsTransforming);
        Assert.True(adapter.Session!.Disposed);
        Assert.Contains("42 movements replaced", viewModel.StatusMessage);
    }

    [Fact]
    public async Task AStopClearsAStageRefusal()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "UAM.Desktop.exe";

        await viewModel.StartTransformationAsync();
        Assert.True(viewModel.HasTransformationErrorMessage);

        await viewModel.StopTransformationAsync();

        Assert.False(viewModel.HasTransformationErrorMessage);
    }

    [Fact]
    public async Task ExtremeGainsNeedConfirmationAndAreClamped()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "notepad.exe";
        viewModel.HorizontalGainText = "11.0";

        // A typo such as 11.0 for 1.10 must not start a run silently.
        Assert.True(viewModel.HasGainNotice);
        Assert.True(viewModel.NeedsExtremeGainConfirmation);
        Assert.False(viewModel.CanStartTransformation);
        Assert.Contains("clamped", viewModel.GainNoticeText);

        await viewModel.StartTransformationAsync();

        Assert.True(viewModel.HasTransformationErrorMessage);
        Assert.False(viewModel.IsTransforming);
        Assert.Null(adapter.Started);

        viewModel.AllowExtremeGains = true;
        Assert.True(viewModel.CanStartTransformation);

        await viewModel.StartTransformationAsync();

        Assert.True(viewModel.IsTransforming);
        Assert.Equal(InputViewModel.MaximumGain, adapter.Started!.HorizontalGain);
    }

    [Fact]
    public async Task PanicAndResumeDriveTheSession()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "notepad.exe";

        await viewModel.StartTransformationAsync();

        Assert.True(viewModel.CanPanicTransformation);
        Assert.False(viewModel.CanResumeTransformation);

        await viewModel.PanicTransformationAsync();

        Assert.True(adapter.Session!.IsBypassed);
        Assert.True(viewModel.IsPanicBypassed);
        Assert.Contains("1.0x", viewModel.PanicStateText);
        Assert.True(viewModel.CanResumeTransformation);

        await viewModel.ResumeTransformationAsync();

        Assert.False(adapter.Session.IsBypassed);
        Assert.False(viewModel.IsPanicBypassed);
    }

    [Fact]
    public async Task LiveStatusNamesTheModeAndTheBoundaryMatch()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "notepad.exe";

        await viewModel.StartTransformationAsync();
        adapter.Session!.BoundaryMatched = true;
        viewModel.RefreshTransformationState();

        Assert.Equal(
            InputTransformationRequest.SimpleGainModeDescription,
            viewModel.TransformationModeText);
        Assert.Contains("Boundary match: yes", viewModel.BoundaryMatchText);
        Assert.Contains("42", viewModel.TransformedEventsText);
        Assert.True(viewModel.CanPanicTransformation);

        adapter.Session.BoundaryMatched = false;
        viewModel.RefreshTransformationState();

        Assert.Contains("Boundary match: no", viewModel.BoundaryMatchText);
    }

    [Fact]
    public async Task AnApprovedProfileFillsTheEightSectorGains()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(
            adapter,
            profiles: new FakeProfileService([ApprovedProfile()]));
        viewModel.TransformationBoundary = "notepad.exe";

        await viewModel.LoadApprovedProfileAsync();

        Assert.True(viewModel.IsEightSectorMode);
        Assert.Equal(InputGainMode.EightSector, viewModel.SelectedGainModeOption.Mode);
        Assert.Contains("Upper right 1.020x", viewModel.SectorGainSummary);
        Assert.Contains("Lower left 0.980x", viewModel.SectorGainSummary);
        Assert.True(viewModel.HasLoadedGainProfile);
        Assert.Contains("valorant", viewModel.LoadedGainProfileText);

        await viewModel.StartTransformationAsync();

        Assert.True(viewModel.IsTransforming);
        Assert.Equal(InputGainMode.EightSector, adapter.Started!.GainMode);
        Assert.NotNull(adapter.Started.SectorGains);
        Assert.Equal(8, adapter.Started.SectorGains!.Count);
        Assert.Equal(1.02, adapter.Started.SectorGains[1]);
        Assert.Equal(0.98, adapter.Started.SectorGains[5]);
    }

    [Fact]
    public async Task EightSectorModeWithNeutralGainsIsRefused()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "notepad.exe";
        viewModel.SelectedGainModeOption =
            viewModel.GainModeOptions.Single(x => x.Mode == InputGainMode.EightSector);

        Assert.True(viewModel.IsEightSectorMode);
        Assert.False(viewModel.HasGainNotice);

        await viewModel.StartTransformationAsync();

        // The refusal sits in the Input Transformation card, not the page bar.
        Assert.False(viewModel.HasError);
        Assert.True(viewModel.HasTransformationErrorMessage);
        Assert.Contains("Every sector gain is 1.0", viewModel.TransformationErrorMessage);
        Assert.Null(adapter.Started);
    }

    [Fact]
    public async Task TheSimpleModeIgnoresASectorSummary()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "notepad.exe";

        Assert.True(viewModel.IsSimpleGainMode);

        await viewModel.StartTransformationAsync();

        Assert.Equal(InputGainMode.Simple, adapter.Started!.GainMode);
        Assert.Null(adapter.Started.SectorGains);
    }

    [Fact]
    public async Task ADiagnosticBundleIsWrittenAndReported()
    {
        var adapter = new FakeAdapter(available: true);
        var context = await CreateContextAsync(
            adapter,
            diagnostics: new DiagnosticBundleService());
        var viewModel = context.Settings;

        var path = await viewModel.ExportDiagnosticBundleAsync("test-theme");

        Assert.NotNull(path);
        Assert.True(File.Exists(path));
        Assert.Contains("diagnostics", path, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(path, viewModel.LastDiagnosticBundlePath);
        Assert.True(viewModel.HasDiagnosticBundle);

        var text = await File.ReadAllTextAsync(path!);

        Assert.Contains("UAM diagnostic bundle", text);
        Assert.Contains("Theme: test-theme", text);
        Assert.Contains("Input transformation: not running", text);
    }

    [Fact]
    public async Task InvalidGainsAreReportedAndNothingStarts()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        viewModel.TransformationBoundary = "notepad.exe";
        viewModel.HorizontalGainText = "fast";

        await viewModel.StartTransformationAsync();

        Assert.False(viewModel.HasError);
        Assert.True(viewModel.HasTransformationErrorMessage);
        Assert.False(viewModel.IsTransforming);
        Assert.Null(adapter.Started);

        // A corrected value clears the stale refusal.
        viewModel.HorizontalGainText = "1.10";
        Assert.False(viewModel.HasTransformationErrorMessage);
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

        Assert.True(viewModel.HasTransformationErrorMessage);
        Assert.Contains("nothing to transform", viewModel.TransformationErrorMessage);
        Assert.Null(adapter.Started);
    }

    [Fact]
    public async Task DisablingExperimentalModeStopsARunningSession()
    {
        var adapter = new FakeAdapter(available: true);
        var context = await CreateContextAsync(adapter);
        var viewModel = context.Input;
        viewModel.TransformationBoundary = "notepad.exe";

        await viewModel.StartTransformationAsync();
        Assert.True(viewModel.IsTransforming);

        await context.Settings.DisableExperimentalModeAsync();

        Assert.False(viewModel.IsTransforming);
        Assert.True(adapter.Session!.Disposed);
        Assert.True(viewModel.ShowsExperimentalGate);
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

        // No adapter is a refusal in the card, not on the page bar.
        Assert.False(viewModel.HasError);
        Assert.True(viewModel.HasTransformationErrorMessage);
        Assert.Contains("adapter", viewModel.TransformationErrorMessage);
        Assert.False(viewModel.IsTransforming);
        Assert.Null(adapter.Started);

        // A corrected boundary clears the refusal.
        viewModel.TransformationBoundary = "mspaint.exe";
        Assert.False(viewModel.HasTransformationErrorMessage);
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

        Assert.True(viewModel.HasTransformationErrorMessage);
        Assert.Contains(
            "study session",
            viewModel.TransformationErrorMessage,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "calibration-1",
            viewModel.TransformationErrorMessage,
            StringComparison.Ordinal);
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

        Assert.True(viewModel.HasTransformationErrorMessage);
        Assert.Contains(
            "UAM",
            viewModel.TransformationErrorMessage,
            StringComparison.OrdinalIgnoreCase);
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
            nameof(InputViewModel.TransformationBlockedReason),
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

    [Fact]
    public async Task ModeCardsShowLiveStateAndOnlyRealActions()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);

        var passive = ModeCard(viewModel, InputOperatingMode.PassiveMonitoring);
        var calibration = ModeCard(viewModel, InputOperatingMode.ControlledCalibration);
        var transformation = ModeCard(viewModel, InputOperatingMode.InputTransformation);

        Assert.Equal("Not available on this host", passive.StatusText);
        Assert.Contains("not configured in this build", passive.StatusDetail);
        // The start and stop controls live in the passive monitoring card
        // below, so the mode card must not show a second button.
        Assert.False(passive.HasAction);

        Assert.Equal("Ready in UAM Lab", calibration.StatusText);
        Assert.True(calibration.HasAction);
        Assert.Equal("Open UAM Lab", calibration.ActionText);

        PageKey? requested = null;
        viewModel.NavigationRequested += (_, key) => requested = key;
        calibration.Command!.Execute(null);

        Assert.Equal(PageKey.Integrations, requested);

        Assert.Equal("Idle", transformation.StatusText);
        Assert.Equal("Jump to controls", transformation.ActionText);

        var jumped = 0;
        viewModel.TransformationControlsRequested += (_, _) => jumped++;
        transformation.Command!.Execute(null);

        Assert.Equal(1, jumped);
    }

    [Fact]
    public async Task TheTransformationCardFollowsTheRunningBoundary()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        var card = ModeCard(viewModel, InputOperatingMode.InputTransformation);
        viewModel.TransformationBoundary = "notepad.exe";

        await viewModel.StartTransformationAsync();

        Assert.Equal("Active on 'notepad.exe'", card.StatusText);
        Assert.Contains("Transformed events: 42", card.StatusDetail);

        await viewModel.PanicTransformationAsync();

        Assert.Contains("Instant restore", card.StatusText);

        await viewModel.StopTransformationAsync();

        Assert.Equal("Idle", card.StatusText);
    }

    [Fact]
    public async Task ARecordingSessionShowsOnThePassiveAndCalibrationCards()
    {
        var adapter = new FakeAdapter(available: true);
        var guard = new FileHostActivityGuard(
            Path.Combine(_directory, FileHostActivityGuard.FileName));
        var viewModel = await CreateAsync(adapter, activityGuard: guard);

        Assert.True(
            guard.Acquire(
                HostInputActivity.StudySession,
                "calibration-1").Acquired);

        viewModel.RefreshTransformationState();

        var passive = ModeCard(viewModel, InputOperatingMode.PassiveMonitoring);
        var calibration = ModeCard(viewModel, InputOperatingMode.ControlledCalibration);

        Assert.Equal("Recording", passive.StatusText);
        Assert.Contains("calibration-1", passive.StatusDetail);
        Assert.Equal("Recording", calibration.StatusText);

        guard.Release(HostInputActivity.StudySession, "calibration-1");
        viewModel.RefreshTransformationState();

        Assert.Equal("Not available on this host", passive.StatusText);
        Assert.Equal("Ready in UAM Lab", calibration.StatusText);
    }

    [Fact]
    public async Task TransformationCardSaysArmedUntilTheBoundaryIsInFront()
    {
        var adapter = new FakeAdapter(available: true);
        var viewModel = await CreateAsync(adapter);
        var card = ModeCard(viewModel, InputOperatingMode.InputTransformation);
        viewModel.TransformationBoundary = "notepad.exe";

        await viewModel.StartTransformationAsync();
        adapter.Session!.BoundaryMatched = false;
        viewModel.RefreshTransformationState();

        Assert.Equal("Armed — waiting for 'notepad.exe'", card.StatusText);
        Assert.DoesNotContain("Active on", card.StatusText);
        Assert.StartsWith(
            "Armed — waiting for 'notepad.exe'",
            viewModel.TransformationStatusText);
        Assert.Contains("another window is in front", card.StatusDetail);
        Assert.Contains("Transformed events: 42", card.StatusDetail);

        adapter.Session.BoundaryMatched = true;
        viewModel.RefreshTransformationState();

        Assert.Equal("Active on 'notepad.exe'", card.StatusText);
        Assert.StartsWith("Transforming —", viewModel.TransformationStatusText);
    }

    [Fact]
    public async Task ForegroundDetectionFillsTheBoundaryWithoutStarting()
    {
        var adapter = new FakeAdapter(available: true);
        var detector = new FakeForegroundDetector(new ForegroundApplicationDetection
        {
            Application = new ForegroundApplicationInfo
            {
                AppId = "org.vinegarhq.Sober",
                ProcessName = "sober",
                ProcessId = 123
            }
        });
        var viewModel = await CreateAsync(
            adapter,
            foregroundDetector: detector);

        Assert.True(viewModel.CanDetectForegroundWindow);

        viewModel.UseCurrentWindowCommand.Execute(null);

        Assert.Equal("org.vinegarhq.Sober", viewModel.TransformationBoundary);
        Assert.Contains(
            "org.vinegarhq.Sober (sober)",
            viewModel.BoundaryDetectionMessage);
        Assert.False(viewModel.IsTransforming);
        Assert.Null(adapter.Started);
        Assert.True(viewModel.CanStartTransformation);

        // Typing over the detected value clears the old note.
        viewModel.TransformationBoundary = "notepad.exe";
        Assert.False(viewModel.HasBoundaryDetectionMessage);
    }

    [Fact]
    public async Task ForegroundDetectionFailureLeavesTheBoundaryForManualEntry()
    {
        var adapter = new FakeAdapter(available: true);
        var detector = new FakeForegroundDetector(new ForegroundApplicationDetection
        {
            FailureReason = "The compositor did not report a foreground window."
        });
        var viewModel = await CreateAsync(
            adapter,
            foregroundDetector: detector);
        viewModel.TransformationBoundary = "notepad.exe";

        viewModel.UseCurrentWindowCommand.Execute(null);

        Assert.Equal("notepad.exe", viewModel.TransformationBoundary);
        Assert.True(viewModel.HasBoundaryDetectionMessage);
        Assert.Contains(
            "compositor did not report",
            viewModel.BoundaryDetectionMessage);
        Assert.True(viewModel.CanStartTransformation);
    }

    [Fact]
    public async Task StartedBoundariesAreRememberedMostRecentFirst()
    {
        var adapter = new FakeAdapter(available: true);
        var preferences = TransformationBoundaryPreferences.ForDatabase(
            Path.Combine(_directory, "uam.db"));
        var viewModel = await CreateAsync(
            adapter,
            boundaryPreferences: preferences);

        viewModel.TransformationBoundary = "notepad.exe";
        await viewModel.StartTransformationAsync();
        await viewModel.StopTransformationAsync();

        viewModel.TransformationBoundary = "sober";
        await viewModel.StartTransformationAsync();
        await viewModel.StopTransformationAsync();

        viewModel.TransformationBoundary = "notepad.exe";
        await viewModel.StartTransformationAsync();

        Assert.Equal(
            ["notepad.exe", "sober"],
            viewModel.RecentBoundaries.Select(x => x.Name).ToArray());

        var reloaded = TransformationBoundaryPreferences.ForDatabase(
            Path.Combine(_directory, "uam.db"));
        Assert.Equal(["notepad.exe", "sober"], reloaded.Recent);

        await viewModel.StopTransformationAsync();
        viewModel.TransformationBoundary = string.Empty;
        viewModel.RecentBoundaries[1].UseCommand.Execute(null);

        Assert.Equal("sober", viewModel.TransformationBoundary);
        Assert.True(viewModel.CanStartTransformation);
    }

    [Fact]
    public async Task RunningApplicationSearchFiltersAndFillsTheBoundary()
    {
        var adapter = new FakeAdapter(available: true);
        var catalog = new FakeRunningApplicationCatalog(
            ["chrome", "notepad", "sober"]);
        var viewModel = await CreateAsync(
            adapter,
            runningApplications: catalog);

        Assert.True(viewModel.HasRunningApplicationCatalog);
        Assert.Equal(3, viewModel.FilteredRunningApplications.Count);

        viewModel.BoundarySearchText = "note";

        var match = Assert.Single(viewModel.FilteredRunningApplications);
        Assert.Equal("notepad", match.Name);

        match.UseCommand.Execute(null);

        Assert.Equal("notepad", viewModel.TransformationBoundary);
        Assert.True(viewModel.CanStartTransformation);
        Assert.Null(adapter.Started);

        viewModel.BoundarySearchText = "missing";
        Assert.Empty(viewModel.FilteredRunningApplications);
        Assert.False(viewModel.HasRunningApplicationMatches);
    }

    private static InputModeInfo ModeCard(
        InputViewModel viewModel,
        InputOperatingMode mode) =>
        viewModel.InputModes.Single(x => x.Mode == mode);

    private async Task<InputViewModel> CreateAsync(
        FakeAdapter adapter,
        bool experimentalEnabled = true,
        IHostActivityGuard? activityGuard = null,
        DiagnosticBundleService? diagnostics = null,
        IProfileService? profiles = null,
        IForegroundApplicationDetector? foregroundDetector = null,
        IRunningApplicationCatalog? runningApplications = null,
        TransformationBoundaryPreferences? boundaryPreferences = null)
    {
        var context = await CreateContextAsync(
            adapter,
            experimentalEnabled,
            activityGuard,
            diagnostics,
            profiles,
            foregroundDetector,
            runningApplications,
            boundaryPreferences);

        return context.Input;
    }

    private async Task<(InputViewModel Input, SettingsViewModel Settings)> CreateContextAsync(
        FakeAdapter adapter,
        bool experimentalEnabled = true,
        IHostActivityGuard? activityGuard = null,
        DiagnosticBundleService? diagnostics = null,
        IProfileService? profiles = null,
        IForegroundApplicationDetector? foregroundDetector = null,
        IRunningApplicationCatalog? runningApplications = null,
        TransformationBoundaryPreferences? boundaryPreferences = null)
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

        var options = new UamApplicationOptions
        {
            DatabasePath = Path.Combine(_directory, "uam.db")
        };
        var coordinator = new TransformationCoordinator(
            new ExperimentalInputTransformationService(mode, adapter),
            activityGuard,
            databasePath: options.DatabasePath);
        var input = new InputViewModel(
            coordinator,
            mode,
            profiles,
            activityGuard,
            foregroundDetector,
            runningApplications,
            boundaryPreferences);
        var settings = new SettingsViewModel(
            options,
            new FakeDashboardService(),
            mode,
            diagnostics: diagnostics,
            coordinator: coordinator);

        await input.RefreshAsync();
        await settings.RefreshAsync();

        return (input, settings);
    }

    private static ApprovedProfile ApprovedProfile()
    {
        return new ApprovedProfile
        {
            Id = "prf_test",
            GameId = "valorant",
            RecommendationId = "rec-1",
            Profile = new GameProfile
            {
                GameId = "valorant",
                DirectionalGains = new Dictionary<int, double>
                {
                    [0] = 1.0,
                    [1] = 1.02,
                    [2] = 1.0,
                    [3] = 1.03,
                    [4] = 1.0,
                    [5] = 0.98,
                    [6] = 1.0,
                    [7] = 0.99
                },
                SpeedGains = new Dictionary<SpeedBand, double>
                {
                    [SpeedBand.Slow] = 1.0,
                    [SpeedBand.Medium] = 1.0,
                    [SpeedBand.Fast] = 1.0
                }
            },
            ApprovedAtUtc = DateTime.UtcNow
        };
    }

    private sealed class FakeProfileService(IReadOnlyList<ApprovedProfile> profiles)
        : IProfileService
    {
        public Task<IReadOnlyList<ApprovedProfile>> GetProfilesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(profiles);

        public Task<ApprovedProfile?> GetProfileAsync(
            string gameId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(profiles.FirstOrDefault(x => x.GameId == gameId));

        public Task<ApprovedProfile> SaveEditedProfileAsync(
            string gameId,
            GameProfile editedProfile,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> ExportAsync(
            string gameId,
            string destinationPath,
            CancellationToken cancellationToken = default,
            UAM.Core.Serialization.ProfileExportFormat format =
                UAM.Core.Serialization.ProfileExportFormat.Json) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ProfileRevision>> GetRevisionsAsync(
            string gameId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProfileRevision>>([]);

        public Task<ApprovedProfile> RestoreRevisionAsync(
            string gameId,
            string revisionId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ApprovedProfile> CloneProfileAsync(
            string sourceGameId,
            string newGameId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ApprovedProfile> MixProfilesAsync(
            string firstGameId,
            string secondGameId,
            double firstWeight,
            string newGameId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeForegroundDetector(
        ForegroundApplicationDetection detection) : IForegroundApplicationDetector
    {
        public string Description => "Test foreground detector.";

        public ForegroundApplicationDetection Detect() => detection;
    }

    private sealed class FakeRunningApplicationCatalog(
        IReadOnlyList<string> names) : IRunningApplicationCatalog
    {
        public IReadOnlyList<string> ListProcessNames() => names;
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

        public bool BoundaryMatched { get; set; } = true;

        public bool IsBypassed { get; private set; }

        public InputTransformationDiagnostics Diagnostics => new()
        {
            BoundaryMatched = BoundaryMatched,
            GainModeDescription = InputTransformationRequest.SimpleGainModeDescription,
            IsBypassed = IsBypassed,
            PanicHotkey = null,
            TransformedEvents = TransformedEvents,
            PassedThroughEvents = PassedThroughEvents
        };

        public void Panic() => IsBypassed = true;

        public void Resume() => IsBypassed = false;

        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            IsActive = false;
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
