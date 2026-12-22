using UAM.Application;
using UAM.Desktop.Controls;
using UAM.Desktop.Platform;
using UAM.Desktop.ViewModels;
using UAM.GameFeedback;
using UAM.GameFeedback.Linux;
using UAM.GameFeedback.Windows;
using UAM.Input;
using UAM.Input.Linux;
using UAM.Input.Windows;

namespace UAM.Desktop;

/// <summary>
/// The composition root: the only place that knows the concrete application
/// services. View models receive interfaces and never see the database.
/// </summary>
internal static class AppComposition
{
    public static DesktopComposition Create(UamApplicationOptions? options = null)
    {
        options ??= new UamApplicationOptions();

        var storeFactory = new TrainingStoreFactory(options.DatabasePath);

        // Experimental mode is a local, explicit opt-in stored beside the
        // database. It never rewrites provider terms; it only supplies a
        // narrow Aimlabs import policy and an audited authorization override
        // while the user has acknowledged the warning.
        var experimentalMode = new FileExperimentalModeService(
            ExperimentalModePaths.ForDatabase(options.DatabasePath));

        try
        {
            experimentalMode.Load();
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or
            UnauthorizedAccessException)
        {
            // A broken settings file leaves experimental mode off. The
            // Settings page reports the failure when it is opened.
        }

        // The removable module owns the Aimlabs import policy, authorization
        // override and the single canonical import service. The stable fallback
        // exposes the same interfaces with default policy and no Aimlabs code.
        var aimlabs = AimlabsExperimentalComposition.Create(
            experimentalMode,
            storeFactory);
        var authorizations = aimlabs.AuthorizationStore;

        var analysisService = new AnalysisService(storeFactory, options);
        var dashboardService = new DashboardService(storeFactory, options);
        var historyService = new HistoryService(storeFactory);
        var progressService = new ProgressService(storeFactory);
        var optimizationService = new OptimizationService(
            storeFactory,
            analysisService,
            options);
        var profileService = new ProfileService(storeFactory, options);
        var maintenanceService = new DatabaseMaintenanceService(options);
        var dataManagementService = new DataManagementService(storeFactory);
        var runSummaryService = new TransformationRunSummaryService(storeFactory);
        var gameFeedbackService = new GameFeedbackService(storeFactory);
        var gameFeedbackModule = CreateGameFeedbackModule();
        var importService = aimlabs.ImportService;
        var healthService = new ProviderHealthService(
            storeFactory,
            authorizations);
        var labService = new LabSessionService(importService);
        var attemptService = new StudySessionAttemptService(storeFactory);
        var crosshairPreferences = CrosshairPreferences.ForDatabase(
            options.DatabasePath);
        var assistantPreferences = AssistantPreferences.ForDatabase(
            options.DatabasePath);
        var assistantVoice = new AssistantVoiceService();
        var crosshairOverlay = new CrosshairOverlayHost();

        // One lease file decides which of the two input-transforming activities
        // may run: a study session or an input transformation, never both.
        var activityGuard = new FileHostActivityGuard(
            FileHostActivityGuard.ForDatabase(options.DatabasePath));

        // The freezer's stored output. Missing files are normal before the
        // freeze and before registration; a present but inconsistent file
        // throws rather than letting an unverified gain set reach a session.
        var frozenGainsPath = LabGainFiles.FindDefaultPath(
            LabGainFiles.FrozenRelativePath);
        var pilotGainsPath = LabGainFiles.FindDefaultPath(
            LabGainFiles.PilotRelativePath);
        var frozenGains = LabGainFiles.TryLoadFrozen(frozenGainsPath);
        var pilotGains = LabGainFiles.TryLoadPilot(pilotGainsPath);

        var watcher = options.WatchImports
            ? new WatchedFolderImportService(importService, options.ImportFolderPath)
            : null;

        var boundaryPreferences = TransformationBoundaryPreferences.ForDatabase(
            options.DatabasePath);
        var coordinator = new TransformationCoordinator(
            new ExperimentalInputTransformationService(
                experimentalMode,
                CreateInputTransformationAdapter()),
            activityGuard,
            runSummaryService,
            gameFeedbackService,
            gameFeedbackModule,
            new GameFeedbackCaptureSettings(),
            options.DatabasePath);

        var main = new MainViewModel(
        [
            new DashboardViewModel(dashboardService),
            new AnalysisViewModel(analysisService),
            new OptimizationViewModel(
                optimizationService,
                analysisService,
                profileService),
            new ProfilesViewModel(profileService),
            new HistoryViewModel(historyService, progressService),
            new TransformationRunsViewModel(
                runSummaryService,
                gameFeedback: gameFeedbackService),
            new IntegrationsViewModel(
                labService,
                healthService,
                attemptService,
                frozenGains,
                pilotGains,
                frozenGainsPath: frozenGainsPath,
                pilotGainsPath: pilotGainsPath,
                authorizationStore: authorizations,
                aimlabs: aimlabs,
                activityGuard: activityGuard,
                importService: importService,
                importFolderPath: options.ImportFolderPath,
                warmCache: token => storeFactory.WarmObservationsCacheAsync(token),
                crosshairPreferences: crosshairPreferences),
            new CrosshairViewModel(
                crosshairPreferences,
                new CrosshairImageExporter(),
                crosshairOverlay),
            new AssistantViewModel(
                assistantPreferences,
                assistantVoice,
                dashboardService,
                gameFeedbackService,
                runSummaryService),
            new InputViewModel(
                coordinator,
                experimentalMode,
                profileService,
                activityGuard,
                new DesktopForegroundApplicationDetector(),
                new DesktopRunningApplicationCatalog(),
                boundaryPreferences,
                CreatePassiveMouseSourceFactory()),
            new GameFeedbackViewModel(
                coordinator,
                experimentalMode,
                new DesktopForegroundApplicationDetector()),
            new DataViewModel(
                options,
                dashboardService,
                maintenanceService,
                dataManagementService),
            new SettingsViewModel(
                options,
                dashboardService,
                experimentalMode,
                diagnostics: new DiagnosticBundleService(),
                tray: TrayPreferences.ForDatabase(options.DatabasePath),
                coordinator: coordinator)
        ]);

        return new DesktopComposition(
            main,
            watcher,
            importService,
            assistantVoice,
            coordinator,
            crosshairOverlay);
    }

    public static MainViewModel CreateMainViewModel(
        UamApplicationOptions? options = null)
    {
        return Create(options).Main;
    }

    /// <summary>
    /// The read-only passive monitoring source for this host. Windows uses a
    /// low-level hook that always passes events through; Linux reads evdev
    /// without grabbing the device. Any other host reports why it cannot
    /// monitor instead of pretending to record.
    /// </summary>
    private static IPassiveMouseSourceFactory CreatePassiveMouseSourceFactory()
    {
        if (OperatingSystem.IsLinux())
        {
            return new LinuxPassiveMouseSourceFactory();
        }

        if (OperatingSystem.IsWindows())
        {
            return new WindowsPassiveMouseSourceFactory();
        }

        return new UnavailablePassiveMouseSourceFactory(
            "other",
            "Passive monitoring is implemented for Windows and Linux only " +
            "in this build.");
    }

    /// <summary>
    /// The adapter for this host. Linux uses evdev and uinput; Windows uses a
    /// low-level hook. Any other host gets an adapter that reports why it
    /// cannot transform instead of pretending to be ready.
    /// </summary>
    private static IInputTransformationAdapter CreateInputTransformationAdapter()
    {
        if (OperatingSystem.IsLinux())
        {
            return new LinuxInputTransformationAdapter();
        }

        if (OperatingSystem.IsWindows())
        {
            return new WindowsInputTransformationAdapter();
        }

        return new UnavailableInputTransformationAdapter(
            "other",
            "Input transformation is implemented for Windows and Linux only " +
            "in this build.");
    }

    /// <summary>
    /// The optional game feedback module. A host with no audio capture gets
    /// the disabled implementation, which opens no audio source and exposes
    /// no capture.
    /// </summary>
    private static IGameFeedbackModule CreateGameFeedbackModule()
    {
        if (OperatingSystem.IsLinux())
        {
            return new LinuxGameFeedbackModule();
        }

        if (OperatingSystem.IsWindows())
        {
            return new WindowsGameFeedbackModule();
        }

        return new DisabledGameFeedbackModule(
            "other",
            "Game feedback audio capture is implemented for Windows and Linux " +
            "only in this build.");
    }
}

internal sealed record DesktopComposition(
    MainViewModel Main,
    WatchedFolderImportService? Watcher,
    IImportService ImportService,
    IDisposable? AssistantVoice = null,
    TransformationCoordinator? Transformation = null,
    CrosshairOverlayHost? CrosshairOverlay = null) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        CrosshairOverlay?.Hide();
        AssistantVoice?.Dispose();

        if (Watcher is not null)
        {
            await Watcher.DisposeAsync();
        }
    }
}
