using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Mvvm;
using UAM.GameFeedback;
using UAM.Input;
using UAM.Desktop.Shared.Navigation;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// The Settings page: appearance, tutorial, window and system tray, the
/// Experimental Mode opt-in, updates, diagnostics and identity. Input
/// transformation lives on the Input page, Game Feedback on its own page, and
/// database, backup, health and data management on the Data &amp; Backup page.
/// </summary>
public sealed class SettingsViewModel : PageViewModelBase
{
    private readonly UamApplicationOptions _options;
    private readonly IDashboardService _dashboardService;
    private readonly IExperimentalModeService? _experimentalMode;
    private readonly DiagnosticBundleService? _diagnostics;
    private readonly TrayPreferences _tray;
    private readonly TransformationCoordinator? _coordinator;
    private bool _isTrayAvailable;
    private bool _acknowledgeAimlabsWarning;
    private bool _redactDiagnosticPaths;
    private string? _lastDiagnosticBundlePath;
    private string? _statusMessage;
    private DashboardCounts? _counts;

    public SettingsViewModel(
        UamApplicationOptions options,
        IDashboardService dashboardService,
        IExperimentalModeService? experimentalMode = null,
        IDatabaseMaintenanceService? maintenance = null,
        ExperimentalInputTransformationService? transformation = null,
        IHostActivityGuard? activityGuard = null,
        DiagnosticBundleService? diagnostics = null,
        IProfileService? profiles = null,
        TrayPreferences? tray = null,
        IDataManagementService? dataManagement = null,
        IForegroundApplicationDetector? foregroundDetector = null,
        IRunningApplicationCatalog? runningApplications = null,
        TransformationBoundaryPreferences? boundaryPreferences = null,
        ITransformationRunSummaryService? runSummaries = null,
        IGameFeedbackService? gameFeedback = null,
        IGameFeedbackModule? gameFeedbackModule = null,
        TransformationCoordinator? coordinator = null)
        : base(PageKey.Settings)
    {
        _ = maintenance;
        _ = transformation;
        _ = activityGuard;
        _ = profiles;
        _ = dataManagement;
        _ = foregroundDetector;
        _ = runningApplications;
        _ = boundaryPreferences;
        _ = runSummaries;
        _ = gameFeedback;
        _ = gameFeedbackModule;

        _options = options ?? throw new ArgumentNullException(nameof(options));
        _dashboardService = dashboardService
            ?? throw new ArgumentNullException(nameof(dashboardService));
        _experimentalMode = experimentalMode;
        _diagnostics = diagnostics;
        _tray = tray ?? TrayPreferences.CreateInMemory();
        _coordinator = coordinator;

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => !IsBusy);
        EnableExperimentalModeCommand = new AsyncRelayCommand(
            () => EnableExperimentalModeAsync(),
            () => !IsBusy &&
                  !IsExperimentalModeEnabled &&
                  _experimentalMode is not null &&
                  AcknowledgeAimlabsWarning);
        DisableExperimentalModeCommand = new AsyncRelayCommand(
            () => DisableExperimentalModeAsync(),
            () => !IsBusy &&
                  IsExperimentalModeEnabled &&
                  _experimentalMode is not null);
        QuitCommand = new RelayCommand(
            () => QuitRequested?.Invoke(this, EventArgs.Empty));
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand EnableExperimentalModeCommand { get; }

    public AsyncRelayCommand DisableExperimentalModeCommand { get; }

    /// <summary>
    /// Asks the host to quit. The window may be hidden in the tray, so the
    /// shell owns the shutdown and stops a running transformation first.
    /// </summary>
    public RelayCommand QuitCommand { get; }

    /// <summary>Raised when the user asks to quit from this page.</summary>
    public event EventHandler? QuitRequested;

    /// <summary>Absolute path of the local SQLite database.</summary>
    public string DatabasePath => Path.GetFullPath(_options.DatabasePath);

    /// <summary>The folder holding the database.</summary>
    public string DatabaseFolder =>
        Path.GetDirectoryName(DatabasePath) ?? DatabasePath;

    /// <summary>Result of the last action on this page.</summary>
    public string StatusMessage
    {
        get => _statusMessage ?? string.Empty;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatusMessage));
            }
        }
    }

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(_statusMessage);

    /// <summary>Shows a short confirmation for an action the view performed.</summary>
    public void ReportStatus(string message)
    {
        StatusMessage = message;
    }

    /// <summary>Shows why an action the view performed could not complete.</summary>
    public void ReportActionFailure(string message)
    {
        StatusMessage = string.Empty;
        ErrorMessage = message;
    }

    public string PlayerId => _options.PlayerId;

    public string ApprovedBy => _options.ApprovedBy;

    public string DatabaseStatus => _counts is not null
        ? "Connected"
        : HasError
            ? "Unavailable"
            : HasLoaded ? "Unknown" : "Checking…";

    public string ExperimentalModeWarning => ExperimentalModeNotice.GeneralWarning;

    public string AimlabsWarning => ExperimentalModeNotice.AimlabsWarning;

    public bool IsExperimentalModeAvailable => _experimentalMode is not null;

    /// <summary>True while experimental mode is enabled for this local user.</summary>
    public bool IsExperimentalModeEnabled =>
        _experimentalMode?.Current.Enabled ?? false;

    /// <summary>
    /// True only when the user enabled experimental mode and acknowledged the
    /// Aimlabs warning. It is never inferred from another provider.
    /// </summary>
    public bool IsAimlabsImportEnabled =>
        _experimentalMode?.Current.AllowsAimlabsImport ?? false;

    public string ExperimentalModeStatus => IsAimlabsImportEnabled
        ? "Experimental Mode: on — Aimlabs replay imports are enabled locally"
        : IsExperimentalModeEnabled
            ? "Experimental Mode: on — Aimlabs imports are not acknowledged"
            : "Experimental Mode: off";

    public string AimlabsAcknowledgementText =>
        _experimentalMode?.Current.AcknowledgedAtUtc is { } at
            ? $"Acknowledged {at:yyyy-MM-dd HH:mm} UTC"
            : "Not acknowledged";

    /// <summary>
    /// Set by the user before enabling experimental mode. Enabling without it
    /// is refused by the service and by this view model.
    /// </summary>
    public bool AcknowledgeAimlabsWarning
    {
        get => _acknowledgeAimlabsWarning;
        set
        {
            if (SetProperty(ref _acknowledgeAimlabsWarning, value))
            {
                EnableExperimentalModeCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>
    /// True when this desktop showed a tray icon. A desktop with no tray
    /// cannot hide the window, so the option stays off and disabled.
    /// </summary>
    public bool IsTrayAvailable
    {
        get => _isTrayAvailable;
        set
        {
            if (SetProperty(ref _isTrayAvailable, value))
            {
                OnPropertyChanged(nameof(IsTrayUnavailable));
                OnPropertyChanged(nameof(KeepRunningInTray));
            }
        }
    }

    public bool IsTrayUnavailable => !_isTrayAvailable;

    /// <summary>
    /// The user's choice to keep UAM in the tray on close. Off by default and
    /// ignored on a desktop without a tray.
    /// </summary>
    public bool KeepRunningInTray
    {
        get => _isTrayAvailable && _tray.KeepRunningInTray;
        set
        {
            if (!_isTrayAvailable || value == _tray.KeepRunningInTray)
            {
                return;
            }

            _tray.SetKeepRunningInTray(value);
            OnPropertyChanged();
        }
    }

    public string TrayOptionText =>
        "Closing the window quits UAM and releases the input hook. Turn " +
        "this on to keep UAM in the system tray instead, for example to keep " +
        "the imports folder watched.";

    public override Task OnActivatedAsync(CancellationToken cancellationToken = default)
    {
        return RefreshAsync(cancellationToken);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        string? settingsError = null;

        if (_experimentalMode is not null)
        {
            try
            {
                await _experimentalMode.LoadAsync(cancellationToken);
            }
            catch (Exception exception) when (
                exception is IOException or InvalidOperationException or
                UnauthorizedAccessException)
            {
                // A broken settings file must not crash Settings. It stays
                // disabled and the failure is reported after the dashboard
                // load, which has its own error handling.
                settingsError = exception.Message;
            }
        }

        var applied = await LoadLatestAsync(
            token => _dashboardService.GetCountsAsync(token),
            counts => _counts = counts,
            cancellationToken);

        if (!applied && HasError)
        {
            _counts = null;
        }

        if (settingsError is not null)
        {
            ErrorMessage = settingsError;
        }

        OnPropertyChanged(string.Empty);
        RaiseExperimentalCanExecute();
    }

    /// <summary>
    /// Enables experimental mode after an explicit acknowledgement. This is
    /// the only UI path that turns on Aimlabs imports.
    /// </summary>
    public async Task EnableExperimentalModeAsync(
        CancellationToken cancellationToken = default)
    {
        if (_experimentalMode is null)
        {
            throw new InvalidOperationException(
                "Experimental mode is not available in this build.");
        }

        if (!AcknowledgeAimlabsWarning)
        {
            throw new InvalidOperationException(
                "Acknowledge the Aimlabs warning before enabling experimental " +
                "mode.");
        }

        await RunSafeAsync(async () =>
        {
            await _experimentalMode.SetEnabledAsync(
                enabled: true,
                acknowledgement: ExperimentalModeNotice.AimlabsWarning,
                utcNow: DateTime.UtcNow,
                cancellationToken: cancellationToken);

            AcknowledgeAimlabsWarning = false;
            OnPropertyChanged(string.Empty);
            RaiseExperimentalCanExecute();
            _coordinator?.NotifyStateChanged();
        });
    }

    public async Task DisableExperimentalModeAsync(
        CancellationToken cancellationToken = default)
    {
        if (_experimentalMode is null)
        {
            return;
        }

        // A running hook must never outlive the opt-in that allowed it.
        if (_coordinator is not null)
        {
            await _coordinator.StopAsync(TransformationRunStatus.ExperimentalModeDisabled);
        }

        await RunSafeAsync(async () =>
        {
            await _experimentalMode.SetEnabledAsync(
                enabled: false,
                acknowledgement: null,
                utcNow: DateTime.UtcNow,
                cancellationToken: cancellationToken);

            OnPropertyChanged(string.Empty);
            RaiseExperimentalCanExecute();
            _coordinator?.NotifyStateChanged();
        });
    }

    // ---- Diagnostics ----

    /// <summary>True when this build can write a diagnostic bundle.</summary>
    public bool CanExportDiagnostics => _diagnostics is not null;

    /// <summary>
    /// Off by default: a bundle is for troubleshooting and a full path helps.
    /// The user can opt to hide the home folder and full paths.
    /// </summary>
    public bool RedactDiagnosticPaths
    {
        get => _redactDiagnosticPaths;
        set => SetProperty(ref _redactDiagnosticPaths, value);
    }

    public string? LastDiagnosticBundlePath
    {
        get => _lastDiagnosticBundlePath;
        private set
        {
            if (SetProperty(ref _lastDiagnosticBundlePath, value))
            {
                OnPropertyChanged(nameof(HasDiagnosticBundle));
            }
        }
    }

    public bool HasDiagnosticBundle =>
        !string.IsNullOrWhiteSpace(_lastDiagnosticBundlePath);

    /// <summary>
    /// Writes a diagnostic bundle beside the database and returns its path, or
    /// null when it could not be written. The view copies the path for the user.
    /// </summary>
    public async Task<string?> ExportDiagnosticBundleAsync(
        string? themeName = null,
        CancellationToken cancellationToken = default)
    {
        if (_diagnostics is null)
        {
            ReportActionFailure(
                "Diagnostic export is not configured in this build.");
            return null;
        }

        string? path = null;

        await RunSafeAsync(async () =>
        {
            var facts = new List<KeyValuePair<string, string>>
            {
                new("Version", typeof(SettingsViewModel).Assembly
                    .GetName().Version?.ToString() ?? "unknown"),
                new("Theme", themeName ?? "unknown"),
                new("Player id", PlayerId),
                new("Database path", DatabasePath),
                new("Database status", DatabaseStatus),
                new("Experimental mode", ExperimentalModeStatus),
                new("Input transformation",
                    _coordinator?.DiagnosticSummary ?? "not running")
            };

            var written = await _diagnostics.ExportAsync(
                Path.Combine(DatabaseFolder, "diagnostics"),
                facts,
                RedactDiagnosticPaths,
                cancellationToken: cancellationToken);

            path = written;
            LastDiagnosticBundlePath = written;
            StatusMessage = $"Wrote a diagnostic bundle to {written}.";
        });

        return path;
    }

    protected override void OnBusyChanged()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        RaiseExperimentalCanExecute();
    }

    private void RaiseExperimentalCanExecute()
    {
        EnableExperimentalModeCommand.RaiseCanExecuteChanged();
        DisableExperimentalModeCommand.RaiseCanExecuteChanged();
    }
}
