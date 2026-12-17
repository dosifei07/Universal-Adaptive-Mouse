using System.Collections.ObjectModel;
using System.Globalization;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Formatting;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;
using UAM.Input;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// One input operating mode as shown in Settings. The description comes from
/// <see cref="InputModePolicy"/> so the UI cannot claim a mode modifies input
/// when the policy refuses it.
/// </summary>
public sealed class InputModeInfo : ObservableObject
{
    private string _statusText = string.Empty;
    private string _statusDetail = string.Empty;

    public required string Title { get; init; }

    public required string ModeName { get; init; }

    /// <summary>The mode this card describes, for live status lookups.</summary>
    public required InputOperatingMode Mode { get; init; }

    public required string Description { get; init; }

    public required bool ModifiesInput { get; init; }

    public string ModificationText => ModifiesInput
        ? "Modifies input only when explicitly activated"
        : "Never modifies mouse behavior";

    /// <summary>Live state, such as Idle or Active on the boundary.</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>One short line that explains the live state.</summary>
    public string StatusDetail
    {
        get => _statusDetail;
        private set => SetProperty(ref _statusDetail, value);
    }

    /// <summary>
    /// The one action this card offers, when a real action exists. Passive
    /// monitoring has no on/off switch in the backend, so it has no action and
    /// never shows a dead button.
    /// </summary>
    public string ActionText { get; set; } = string.Empty;

    public RelayCommand? Command { get; set; }

    public bool HasAction => Command is not null;

    public void SetStatus(string status, string detail)
    {
        StatusText = status;
        StatusDetail = detail;
    }
}

/// <summary>
/// Read-only view of the application configuration, a live check that the
/// local database can be opened, the experimental-mode opt-in, and the three
/// input operating modes. Counts come from the dashboard service, so the view
/// model never touches the database itself.
/// </summary>
/// <summary>
/// One clickable boundary suggestion, either a recently used boundary or a
/// running process name. Choosing it only fills the boundary box; Start still
/// has to be pressed explicitly.
/// </summary>
public sealed class BoundarySuggestion
{
    public BoundarySuggestion(string name, Action<string> apply)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(apply);

        Name = name;
        UseCommand = new RelayCommand(() => apply(name));
    }

    public string Name { get; }

    public RelayCommand UseCommand { get; }
}

/// <summary>One gain model as shown in the mode picker.</summary>
public sealed record GainModeOption(InputGainMode Mode, string Label);

/// <summary>One import provenance row with live counts and a delete action.</summary>
public sealed class ImportHistoryItemViewModel
{
    public ImportHistoryItemViewModel(
        ImportHistoryItem item,
        Func<Task> requestDelete)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(requestDelete);

        Item = item;
        DeleteCommand = new AsyncRelayCommand(requestDelete);
    }

    public ImportHistoryItem Item { get; }

    public string Id => Item.Record.Id;

    public string SourceSessionId => Item.Record.SourceSessionId;

    public string Provider => Item.Record.Provider;

    public string BlockText =>
        $"{Item.Record.Condition} · {Item.Record.StudyPhase} · block " +
        $"{Item.Record.BlockIndex}";

    public int StoredCount => Item.StoredObservationCount;

    public int ExcludedCount => Item.ExcludedObservationCount;

    public string CountsText =>
        $"{Item.StoredObservationCount} stored, " +
        $"{Item.ExcludedObservationCount} excluded, " +
        $"{Item.IncludedObservationCount} included";

    public string ImportedText =>
        $"{Item.Record.FirstImportedAtUtc:yyyy-MM-dd HH:mm} UTC " +
        $"({Item.Record.ImportCount} import attempt(s))";

    public string ContentHash => Item.Record.ContentHash;

    public AsyncRelayCommand DeleteCommand { get; }
}

/// <summary>One stored session with exclusion state and undo/exclude actions.</summary>
public sealed class SessionManagementItemViewModel
{
    public SessionManagementItemViewModel(
        TrainingSessionSummary session,
        Func<Task> toggleExclusion,
        Func<Task> requestDelete)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(toggleExclusion);
        ArgumentNullException.ThrowIfNull(requestDelete);

        Session = session;
        ToggleExclusionCommand = new AsyncRelayCommand(toggleExclusion);
        DeleteCommand = new AsyncRelayCommand(requestDelete);
    }

    public TrainingSessionSummary Session { get; }

    public string SessionId => Session.SessionId;

    public string GameId => Session.GameId;

    public string ScenarioId => Session.ScenarioId;

    public string CountsText =>
        $"{Session.ObservationCount} observation(s), " +
        $"{Session.ExcludedObservationCount} excluded";

    public string ExcludedText => Session.IsExcluded
        ? "Excluded"
        : Session.HasExclusions ? "Partly excluded" : "Included";

    public bool IsExcluded => Session.IsExcluded;

    public string ActionText => Session.HasExclusions
        ? "Undo exclusion"
        : "Exclude session";

    public AsyncRelayCommand ToggleExclusionCommand { get; }

    public AsyncRelayCommand DeleteCommand { get; }
}

public sealed class SettingsViewModel : PageViewModelBase
{
    private readonly UamApplicationOptions _options;
    private readonly IDashboardService _dashboardService;
    private readonly IExperimentalModeService? _experimentalMode;
    private readonly IDatabaseMaintenanceService? _maintenance;
    private readonly ExperimentalInputTransformationService? _transformation;
    private readonly IHostActivityGuard? _activityGuard;
    private readonly DiagnosticBundleService? _diagnostics;
    private readonly IProfileService? _profiles;
    private readonly IDataManagementService? _dataManagement;
    private readonly TrayPreferences _tray;
    private readonly IForegroundApplicationDetector? _foregroundDetector;
    private readonly IRunningApplicationCatalog? _runningApplications;
    private readonly TransformationBoundaryPreferences _boundaryPreferences;
    private readonly ITransformationRunSummaryService? _runSummaries;
    private readonly TransformationRunCheckpoint _runCheckpoint;
    private bool _isTrayAvailable;
    private string _boundaryDetectionMessage = string.Empty;
    private string _boundarySearchText = string.Empty;
    private IReadOnlyList<string> _runningProcessNames = [];
    private DatabaseHealthReport? _health;
    private string _bulkExcludeSessionIdsText = string.Empty;
    private string _exclusionReasonText = "operator-interrupted";
    private string _archiveCutoffText = DateTime.UtcNow.AddYears(-1).ToString("yyyy-MM-dd");
    private string _archiveDestinationPath = string.Empty;
    private string? _pendingConfirmationText;
    private Func<CancellationToken, Task>? _pendingConfirmationAction;
    private bool _isDataBusy;

    private DashboardCounts? _counts;
    private bool _acknowledgeAimlabsWarning;
    private string? _statusMessage;
    private IInputTransformationSession? _transformationSession;
    private string _transformationBoundary = string.Empty;
    private string _lastBlockedReason = string.Empty;
    private string _transformationErrorMessage = string.Empty;
    private string? _transformationLeaseOwner;
    private string _horizontalGainText = "1.10";
    private string _verticalGainText = "1.10";
    private bool _allowExtremeGains;
    private bool _redactDiagnosticPaths;
    private string? _lastDiagnosticBundlePath;
    private InputGainMode _gainMode = InputGainMode.Simple;
    private double[] _sectorGains =
        Enumerable.Repeat(1.0, SectorGainProfile.SectorCount).ToArray();
    private string? _selectedApprovedProfile;
    private string _loadedGainProfile = string.Empty;
    private bool _saveRunSummary;
    private TransformationRunCollector? _activeCollector;
    private TransformationRunCaptureContext? _activeCaptureContext;
    private string _runSummaryErrorMessage = string.Empty;
    private bool _runSummaryRecoveryChecked;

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
        ITransformationRunSummaryService? runSummaries = null)
        : base(PageKey.Settings)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _dashboardService = dashboardService
            ?? throw new ArgumentNullException(nameof(dashboardService));
        _experimentalMode = experimentalMode;
        _maintenance = maintenance;
        _transformation = transformation;
        _activityGuard = activityGuard;
        _diagnostics = diagnostics;
        _profiles = profiles;
        _dataManagement = dataManagement;
        _foregroundDetector = foregroundDetector;
        _runningApplications = runningApplications;
        _boundaryPreferences =
            boundaryPreferences ?? TransformationBoundaryPreferences.CreateInMemory();
        _runSummaries = runSummaries;
        _runCheckpoint = TransformationRunCheckpoint.ForDatabase(_options.DatabasePath);
        _archiveDestinationPath = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(_options.DatabasePath)) ?? ".",
            $"uam-archive-{DateTime.UtcNow:yyyyMMdd}.json");
        _tray = tray ?? TrayPreferences.CreateInMemory();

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
        StartTransformationCommand = new AsyncRelayCommand(
            () => StartTransformationAsync(),
            () => !IsBusy && CanStartTransformation);
        StopTransformationCommand = new AsyncRelayCommand(
            () => StopTransformationAsync(),
            () => !IsBusy && IsTransforming);
        PanicTransformationCommand = new AsyncRelayCommand(
            () => PanicTransformationAsync(),
            () => !IsBusy && CanPanicTransformation);
        ResumeTransformationCommand = new AsyncRelayCommand(
            () => ResumeTransformationAsync(),
            () => !IsBusy && CanResumeTransformation);
        LoadApprovedProfileCommand = new AsyncRelayCommand(
            () => LoadApprovedProfileAsync(),
            () => !IsBusy && _profiles is not null);
        CheckpointWalCommand = new AsyncRelayCommand(
            () => RunMaintenanceAsync(token => _maintenance!.CheckpointWalAsync(token)),
            () => !IsBusy && _maintenance is not null);
        VacuumCommand = new AsyncRelayCommand(
            () => RunMaintenanceAsync(token => _maintenance!.VacuumAsync(token)),
            () => !IsBusy && _maintenance is not null);
        AnalyzeCommand = new AsyncRelayCommand(
            () => RunMaintenanceAsync(token => _maintenance!.AnalyzeAsync(token)),
            () => !IsBusy && _maintenance is not null);
        OptimizeDatabaseCommand = new AsyncRelayCommand(
            () => RunMaintenanceAsync(token => _maintenance!.OptimizeAsync(true, token)),
            () => !IsBusy && _maintenance is not null);
        ConfirmPendingCommand = new AsyncRelayCommand(
            () => ConfirmPendingAsync(),
            () => !IsBusy && HasPendingConfirmation);
        CancelPendingCommand = new RelayCommand(
            CancelPending,
            () => HasPendingConfirmation);
        RequestArchiveOldDataCommand = new AsyncRelayCommand(
            () => RequestArchiveOldDataAsync(),
            () => !IsBusy && _dataManagement is not null);
        BulkExcludeCommand = new AsyncRelayCommand(
            () => RequestBulkExcludeAsync(),
            () => !IsBusy && _dataManagement is not null);

        OpenLabCommand = new RelayCommand(
            () => RequestNavigation(PageKey.Integrations));

        QuitCommand = new RelayCommand(
            () => QuitRequested?.Invoke(this, EventArgs.Empty));

        UseCurrentWindowCommand = new RelayCommand(
            () => UseCurrentWindow(),
            () => _foregroundDetector is not null);

        RefreshRunningApplicationsCommand = new RelayCommand(
            () => RefreshRunningApplications(),
            () => _runningApplications is not null);

        var skipToControls = new RelayCommand(
            () => TransformationControlsRequested?.Invoke(this, EventArgs.Empty));

        var passive = DescribeMode(
            "Passive monitoring",
            InputOperatingMode.PassiveMonitoring,
            "Recommended first step. Record movement telemetry without " +
            "altering mouse behavior. This build has no separate capture " +
            "switch: rows come from a Lab session or an import.");

        var calibration = DescribeMode(
            "Controlled calibration",
            InputOperatingMode.ControlledCalibration,
            "Run dedicated UAM Lab exercises and compare physical mouse " +
            "movement with target movement. Produces controlled observations " +
            "without changing input.");

        calibration.ActionText = "Open UAM Lab";
        calibration.Command = OpenLabCommand;

        var transformMode = DescribeMode(
            "Input transformation",
            InputOperatingMode.InputTransformation,
            "Optional sensitivity transformation. It is explicitly activated " +
            "by the user, limited to a named application boundary and only " +
            "run while Experimental Mode is on. Available on Windows and " +
            "Linux; the panel below reports whether this host can run it.");

        transformMode.ActionText = "Jump to controls";
        transformMode.Command = skipToControls;

        InputModes = [passive, calibration, transformMode];

        RefreshRecentBoundaries();
        RefreshRunningApplications();
        RefreshInputModeStatus();
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand EnableExperimentalModeCommand { get; }

    public AsyncRelayCommand DisableExperimentalModeCommand { get; }

    /// <summary>Absolute path of the local SQLite database.</summary>
    public string DatabasePath => Path.GetFullPath(_options.DatabasePath);

    /// <summary>The folder holding the database, for the open-folder action.</summary>
    public string DatabaseFolder =>
        Path.GetDirectoryName(DatabasePath) ?? DatabasePath;

    /// <summary>True when a backup can be written from this build.</summary>
    public bool CanBackUpDatabase => _maintenance is not null;

    /// <summary>True when a backup file can be restored in this build.</summary>
    public bool CanRestoreDatabase => _maintenance is not null;

    /// <summary>
    /// The copy UAM wrote before this version opened the database. Empty when
    /// this start needed no copy, for example on a first install.
    /// </summary>
    public string UpgradeBackupPath => _options.UpgradeBackupPath ?? string.Empty;

    public bool HasUpgradeBackup =>
        !string.IsNullOrWhiteSpace(_options.UpgradeBackupPath);

    /// <summary>Names the upgrade copy, so the user knows where their data is.</summary>
    public string UpgradeBackupMessage => HasUpgradeBackup
        ? "UAM copied your data before this version opened it: " +
          UpgradeBackupPath
        : string.Empty;

    /// <summary>Result of the last maintenance action on this page.</summary>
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

    /// <summary>
    /// Copies the live database to a timestamped file beside it. The copy is
    /// made by SQLite itself, so it is consistent even while the app is open.
    /// Switching databases is a configuration change, not a runtime one.
    /// </summary>
    public async Task BackupDatabaseAsync(CancellationToken cancellationToken = default)
    {
        if (_maintenance is null)
        {
            ReportActionFailure("Database backup is not configured in this build.");
            return;
        }

        var destination = Path.Combine(
            DatabaseFolder,
            $"{Path.GetFileNameWithoutExtension(DatabasePath)}-backup-" +
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}.db");

        await RunSafeAsync(async () =>
        {
            var path = await _maintenance.BackupAsync(destination, cancellationToken);
            StatusMessage = $"Backed up the local database to {path}.";
        });
    }

    /// <summary>
    /// Writes a copy of the local database to a path the user chose, so the
    /// data can be kept outside the app folder. It is a copy, never a move.
    /// </summary>
    public async Task ExportDataAsync(
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        if (_maintenance is null)
        {
            ReportActionFailure("Data export is not configured in this build.");
            return;
        }

        await RunSafeAsync(async () =>
        {
            var path = await _maintenance.BackupAsync(
                destinationPath,
                cancellationToken);

            StatusMessage =
                $"Exported your data to {path}. The local database is unchanged.";
        });
    }

    /// <summary>
    /// Replaces the local database with a file the user chose. The file that is
    /// replaced is kept, so a wrong choice can be undone, and the restored data
    /// loads at the next start.
    /// </summary>
    public async Task RestoreDataAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        if (_maintenance is null)
        {
            ReportActionFailure("Restore is not configured in this build.");
            return;
        }

        await RunSafeAsync(async () =>
        {
            var result = await _maintenance.RestoreAsync(
                sourcePath,
                cancellationToken);

            StatusMessage = result.ReplacedCopyPath is { Length: > 0 } kept
                ? $"Restored your data from {result.RestoredFrom}. The data " +
                  $"it replaced is kept as {kept}. Restart UAM to load the " +
                  "restored data."
                : $"Restored your data from {result.RestoredFrom}. Restart " +
                  "UAM to load the restored data.";
        });
    }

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

    /// <summary>
    /// Why the last start attempt was refused. It sits in the Input
    /// Transformation card, next to the button that asked for it.
    /// </summary>
    public string TransformationErrorMessage => _transformationErrorMessage;

    public bool HasTransformationErrorMessage =>
        _transformationErrorMessage.Length > 0;

    public string PlayerId => _options.PlayerId;

    public string ApprovedBy => _options.ApprovedBy;

    public bool IsDatabaseReachable => _counts is not null;

    public string DatabaseStatus => _counts is not null
        ? "Connected"
        : HasError
            ? "Unavailable"
            : HasLoaded ? "Unknown" : "Checking…";

    public string SessionCountText => Count(_counts?.SessionCount);

    public string ObservationCountText => Count(_counts?.ObservationCount);

    public string GameCountText => Count(_counts?.GameCount);

    public string ProfileCountText => Count(_counts?.ApprovedProfileCount);

    public string PendingApprovalCountText => Count(_counts?.PendingRecommendationCount);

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

    public IReadOnlyList<InputModeInfo> InputModes { get; }

    /// <summary>A card asked the page to scroll to the transformation controls.</summary>
    public event EventHandler? TransformationControlsRequested;

    /// <summary>Shows the Lab grid, which lives on the Integrations page.</summary>
    public RelayCommand OpenLabCommand { get; }

    /// <summary>
    /// Asks the host to quit. The window may be hidden in the tray, so the
    /// shell owns the shutdown and stops a running transformation first.
    /// </summary>
    public RelayCommand QuitCommand { get; }

    /// <summary>Raised when the user asks to quit from this page.</summary>
    public event EventHandler? QuitRequested;

    // ---- Transformation boundary picker ----

    /// <summary>Recently started boundaries, most recent first.</summary>
    public ObservableCollection<BoundarySuggestion> RecentBoundaries { get; } = [];

    public bool HasRecentBoundaries => RecentBoundaries.Count > 0;

    /// <summary>Running process names filtered by the search box.</summary>
    public ObservableCollection<BoundarySuggestion> FilteredRunningApplications { get; } = [];

    public bool HasRunningApplicationCatalog => _runningApplications is not null;

    public bool HasRunningApplicationMatches =>
        FilteredRunningApplications.Count > 0;

    public bool CanDetectForegroundWindow => _foregroundDetector is not null;

    public string ForegroundDetectionHint =>
        _foregroundDetector?.Description
        ?? "Current-window detection is not configured in this build.";

    public string BoundaryDetectionMessage
    {
        get => _boundaryDetectionMessage;
        private set
        {
            if (SetProperty(ref _boundaryDetectionMessage, value))
            {
                OnPropertyChanged(nameof(HasBoundaryDetectionMessage));
            }
        }
    }

    public bool HasBoundaryDetectionMessage =>
        _boundaryDetectionMessage.Length > 0;

    public RelayCommand UseCurrentWindowCommand { get; }

    public RelayCommand RefreshRunningApplicationsCommand { get; }

    /// <summary>Filters the running-application list as the user types.</summary>
    public string BoundarySearchText
    {
        get => _boundarySearchText;
        set
        {
            if (SetProperty(ref _boundarySearchText, value ?? string.Empty))
            {
                ApplyRunningApplicationFilter();
            }
        }
    }

    /// <summary>
    /// Fills the boundary box with the foreground application the host
    /// reports. It is only a convenience for typing the name: nothing starts
    /// until the explicit Start press, and a host that cannot read the front
    /// window says why instead of guessing.
    /// </summary>
    public void UseCurrentWindow()
    {
        if (_foregroundDetector is null)
        {
            BoundaryDetectionMessage =
                "Current-window detection is not configured in this build. " +
                "Enter the process or app id by hand.";
            return;
        }

        ForegroundApplicationDetection detection;

        try
        {
            detection = _foregroundDetector.Detect();
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or NotSupportedException)
        {
            BoundaryDetectionMessage =
                $"Current-window detection failed: {exception.Message} " +
                "Enter the process or app id by hand.";
            return;
        }

        if (detection.Application is not { } application ||
            string.IsNullOrWhiteSpace(application.Boundary))
        {
            BoundaryDetectionMessage =
                detection.FailureReason ??
                "No foreground application was reported. Open the game or " +
                "application, then try again.";
            return;
        }

        ApplyBoundary(application.Boundary);

        BoundaryDetectionMessage =
            $"Using the current foreground window: {application.Summary}.";
    }

    /// <summary>Re-reads the running process list for the picker.</summary>
    public void RefreshRunningApplications()
    {
        if (_runningApplications is null)
        {
            _runningProcessNames = [];
        }
        else
        {
            try
            {
                _runningProcessNames = _runningApplications.ListProcessNames();
            }
            catch (Exception exception) when (
                exception is InvalidOperationException or NotSupportedException)
            {
                _runningProcessNames = [];
            }
        }

        ApplyRunningApplicationFilter();
    }

    private void ApplyRunningApplicationFilter()
    {
        var query = BoundarySearchText.Trim();
        var matches = _runningProcessNames
            .Where(name => query.Length == 0 ||
                name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(80)
            .ToList();

        FilteredRunningApplications.Clear();

        foreach (var name in matches)
        {
            FilteredRunningApplications.Add(
                new BoundarySuggestion(name, ApplyBoundary));
        }

        OnPropertyChanged(nameof(HasRunningApplicationMatches));
    }

    private void RefreshRecentBoundaries()
    {
        RecentBoundaries.Clear();

        foreach (var boundary in _boundaryPreferences.Recent)
        {
            RecentBoundaries.Add(
                new BoundarySuggestion(boundary, ApplyBoundary));
        }

        OnPropertyChanged(nameof(HasRecentBoundaries));
    }

    private void ApplyBoundary(string boundary)
    {
        TransformationBoundary = boundary;
        BoundaryDetectionMessage = string.Empty;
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
            // A failed check must not leave stale counts that look current.
            _counts = null;
        }

        if (settingsError is not null)
        {
            ErrorMessage = settingsError;
        }

        await LoadApprovedProfileListAsync(cancellationToken);
        await LoadHealthAsync(cancellationToken);
        await LoadDataManagementAsync(cancellationToken);

        if (!_runSummaryRecoveryChecked)
        {
            _runSummaryRecoveryChecked = true;
            await RecoverInterruptedRunAsync(cancellationToken);
        }

        RefreshInputModeStatus();
        RefreshRunningApplications();
        OnPropertyChanged(string.Empty);
        RaiseExperimentalCanExecute();
        RaiseTransformationCanExecute();
    }

    /// <summary>
    /// Puts the live state in each operating-mode card. Passive monitoring
    /// and calibration share the Lab session, so the host activity is the
    /// single source for both.
    /// </summary>
    private void RefreshInputModeStatus()
    {
        var activity = _activityGuard?.Read();
        var studyOwner = activity is { Activity: HostInputActivity.StudySession }
            ? activity.OwnerId
            : null;
        var isStudy = studyOwner is not null;

        SetModeStatus(
            InputOperatingMode.PassiveMonitoring,
            isStudy ? "Recording" : "Manual capture only",
            isStudy
                ? $"The Lab session '{studyOwner}' is recording observations."
                : "No capture is running. This build has no separate " +
                  "monitoring switch: rows come from a UAM Lab session or an import.");

        SetModeStatus(
            InputOperatingMode.ControlledCalibration,
            IsTransforming
                ? "Blocked"
                : isStudy
                    ? "Recording"
                    : "Ready in UAM Lab",
            IsTransforming
                ? "A transformation owns the input layer, so a grid session cannot start."
                : isStudy
                    ? "The grid is busy with a session."
                    : "The grid is on the Integrations page.");

        var boundary = _transformationSession?.ApplicationBoundary;

        if (IsTransforming)
        {
            var matched = Live?.BoundaryMatched ?? false;

            SetModeStatus(
                InputOperatingMode.InputTransformation,
                IsPanicBypassed
                    ? $"Instant restore on '{boundary}'"
                    : matched
                        ? $"Active on '{boundary}'"
                        : $"Armed — waiting for '{boundary}'",
                IsPanicBypassed
                    ? "Movement passes through at 1.0x until you resume the gains."
                    : matched
                        ? $"{TransformedEventsText}. The hook runs only while that " +
                          "process is in front."
                        : "The hook is installed, but another window is in front. " +
                          $"Movement passes through unchanged until '{boundary}' " +
                          $"is in front. {TransformedEventsText}.");
        }
        else if (!IsTransformationAvailable)
        {
            SetModeStatus(
                InputOperatingMode.InputTransformation,
                "Not available in this build",
                TransformationPlatformDetail);
        }
        else
        {
            SetModeStatus(
                InputOperatingMode.InputTransformation,
                "Idle",
                "The controls are in the Input transformation card below.");
        }
    }

    private void SetModeStatus(
        InputOperatingMode mode,
        string status,
        string detail)
    {
        InputModes.FirstOrDefault(x => x.Mode == mode)?.SetStatus(status, detail);
    }

    /// <summary>
    /// Refreshes the approved-profile choices. A failure leaves the list as it
    /// was: the card can still ask the user to approve a recommendation first.
    /// </summary>
    private async Task LoadApprovedProfileListAsync(
        CancellationToken cancellationToken)
    {
        if (_profiles is null)
        {
            return;
        }

        try
        {
            var profiles = await _profiles.GetProfilesAsync(cancellationToken);

            ApprovedProfiles.Clear();

            foreach (var profile in profiles)
            {
                ApprovedProfiles.Add(profile.GameId);
            }

            SelectedApprovedProfile ??= ApprovedProfiles.FirstOrDefault();
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException)
        {
            // The picker stays empty; starting a session does not need it.
        }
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
            // Turning Experimental Mode on answers the refusal that named it.
            ClearTransformationFailure();
            OnPropertyChanged(string.Empty);
            RaiseExperimentalCanExecute();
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
        await StopTransformationAsync(TransformationRunStatus.ExperimentalModeDisabled);

        await RunSafeAsync(async () =>
        {
            await _experimentalMode.SetEnabledAsync(
                enabled: false,
                acknowledgement: null,
                utcNow: DateTime.UtcNow,
                cancellationToken: cancellationToken);

            OnPropertyChanged(string.Empty);
            RaiseExperimentalCanExecute();
        });
    }

    // ---- Input transformation (Experimental Mode, Windows and Linux) ----

    public AsyncRelayCommand StartTransformationCommand { get; }

    public AsyncRelayCommand StopTransformationCommand { get; }

    /// <summary>True when this host has a transformation adapter.</summary>
    public bool IsTransformationAvailable =>
        _transformation?.AdapterStatus.IsAvailable == true;

    /// <summary>The adapter's own statement of what it can and cannot do.</summary>
    public string TransformationPlatformDetail =>
        _transformation?.AdapterStatus.Detail
        ?? "Input transformation is not configured in this build.";

    public string TransformationRequirementText =>
        "Experimental Mode must be on, the boundary is required, and the " +
        "gains must not both be 1.0. On Windows the hook only runs while the " +
        "named process is in front. On Linux every application is " +
        "transformed, and the boundary only narrows which window gets the " +
        "gains when the compositor reports the front window.";

    /// <summary>
    /// The boundary box was edited by hand or by a suggestion: any old
    /// detection note no longer describes the value, so it is cleared.
    /// </summary>
    public string TransformationBoundary
    {
        get => _transformationBoundary;
        set
        {
            if (SetProperty(ref _transformationBoundary, value ?? string.Empty))
            {
                // A corrected boundary makes the old refusal stale.
                ClearTransformationFailure();
                BoundaryDetectionMessage = string.Empty;
                RaiseTransformationCanExecute();
            }
        }
    }

    /// <summary>The largest gain the input layer accepts.</summary>
    public const double MaximumGain = TransformationGainLimits.Maximum;

    /// <summary>The smallest gain the input layer accepts.</summary>
    public const double MinimumGain = TransformationGainLimits.Minimum;

    /// <summary>
    /// A gain above this value, or below <see cref="MinimumPlausibleGain"/>,
    /// is treated as a possible typo (11.0 for 1.10) and needs confirmation
    /// before the hook starts. The rule itself lives in the input layer so the
    /// CLI applies the same one.
    /// </summary>
    public const double MaximumPlausibleGain =
        TransformationGainLimits.MaximumPlausible;

    public const double MinimumPlausibleGain =
        TransformationGainLimits.MinimumPlausible;

    public string HorizontalGainText
    {
        get => _horizontalGainText;
        set
        {
            if (SetProperty(ref _horizontalGainText, value ?? string.Empty))
            {
                OnGainTextChanged();
            }
        }
    }

    public string VerticalGainText
    {
        get => _verticalGainText;
        set
        {
            if (SetProperty(ref _verticalGainText, value ?? string.Empty))
            {
                OnGainTextChanged();
            }
        }
    }

    /// <summary>
    /// Explains a clamped or extreme gain before the hook starts. Empty when
    /// both values are plausible, and empty in 8-sector mode where the two-axis
    /// boxes are not applied.
    /// </summary>
    public string GainNoticeText =>
        IsSimpleGainMode ? DescribeGains().Notice : string.Empty;

    public bool HasGainNotice => GainNoticeText.Length > 0;

    /// <summary>True when a value is clamped or outside the plausible band.</summary>
    public bool NeedsExtremeGainConfirmation =>
        IsSimpleGainMode && DescribeGains().NeedsConfirmation;

    /// <summary>The gain models the card offers.</summary>
    public IReadOnlyList<GainModeOption> GainModeOptions { get; } =
    [
        new(InputGainMode.Simple, "Simple: X/Y (one gain per axis)"),
        new(InputGainMode.EightSector,
            "8-Sector: one gain per direction, blended by angle")
    ];

    /// <summary>The gain model the next session will apply.</summary>
    public GainModeOption SelectedGainModeOption
    {
        get => GainModeOptions.First(x => x.Mode == _gainMode);
        set
        {
            var mode = value?.Mode ?? InputGainMode.Simple;

            if (_gainMode == mode)
            {
                return;
            }

            _gainMode = mode;
            ClearTransformationFailure();

            OnPropertyChanged(nameof(SelectedGainModeOption));
            OnPropertyChanged(nameof(IsSimpleGainMode));
            OnPropertyChanged(nameof(IsEightSectorMode));
            OnPropertyChanged(nameof(GainNoticeText));
            OnPropertyChanged(nameof(HasGainNotice));
            OnPropertyChanged(nameof(NeedsExtremeGainConfirmation));
            RaiseTransformationCanExecute();
        }
    }

    public bool IsSimpleGainMode => _gainMode == InputGainMode.Simple;

    public bool IsEightSectorMode => _gainMode == InputGainMode.EightSector;

    /// <summary>Approved profiles that can supply the eight sector gains.</summary>
    public ObservableCollection<string> ApprovedProfiles { get; } = [];

    public string? SelectedApprovedProfile
    {
        get => _selectedApprovedProfile;
        set
        {
            if (SetProperty(ref _selectedApprovedProfile, value))
            {
                LoadApprovedProfileCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public AsyncRelayCommand LoadApprovedProfileCommand { get; }

    /// <summary>The eight gains the 8-sector model will apply.</summary>
    public string SectorGainSummary
    {
        get
        {
            var names = new[]
            {
                "Right", "Upper right", "Up", "Upper left",
                "Left", "Lower left", "Down", "Lower right"
            };

            return string.Join(
                " · ",
                _sectorGains.Select((gain, sector) =>
                    $"{names[sector]} {gain:0.000}x"));
        }
    }

    public string LoadedGainProfileText => _loadedGainProfile.Length == 0
        ? string.Empty
        : $"Sector gains loaded from the approved profile '{_loadedGainProfile}'.";

    public bool HasLoadedGainProfile => _loadedGainProfile.Length > 0;

    /// <summary>
    /// Copies the directional gains of an approved profile into the 8-sector
    /// model, so the user does not retype eight numbers. A missing sector stays
    /// at 1.0; the approval boundary is not bypassed, because only an approved
    /// profile is readable here.
    /// </summary>
    public async Task LoadApprovedProfileAsync(
        CancellationToken cancellationToken = default)
    {
        if (_profiles is null)
        {
            ReportActionFailure(
                "Approved profiles are not configured in this build.");
            return;
        }

        await RunSafeAsync(async () =>
        {
            var profiles = await _profiles.GetProfilesAsync(cancellationToken);

            if (profiles.Count == 0)
            {
                ReportActionFailure(
                    "No approved profile exists yet. Approve a recommendation on " +
                    "the Optimization page first; a pending recommendation has no " +
                    "route to this card.");
                return;
            }

            var chosen = SelectedApprovedProfile is { Length: > 0 } gameId
                ? profiles.FirstOrDefault(x =>
                    string.Equals(x.GameId, gameId, StringComparison.Ordinal))
                : profiles[0];

            if (chosen is null)
            {
                ReportActionFailure(
                    $"The approved profile '{SelectedApprovedProfile}' was not " +
                    "found any more.");
                return;
            }

            var profile = SectorGainProfile.FromSectors(
                chosen.Profile.DirectionalGains);

            try
            {
                profile.Validate();
            }
            catch (ArgumentOutOfRangeException exception)
            {
                ReportActionFailure(
                    $"The approved gains for {chosen.GameId} are outside the " +
                    $"accepted range: {exception.Message}");
                return;
            }

            _sectorGains = [.. profile.SectorGains];
            _loadedGainProfile = chosen.GameId;
            SelectedApprovedProfile = chosen.GameId;

            _gainMode = InputGainMode.EightSector;
            ClearTransformationFailure();
            OnPropertyChanged(nameof(SelectedGainModeOption));
            OnPropertyChanged(nameof(IsSimpleGainMode));
            OnPropertyChanged(nameof(IsEightSectorMode));
            OnPropertyChanged(nameof(GainNoticeText));
            OnPropertyChanged(nameof(HasGainNotice));
            OnPropertyChanged(nameof(NeedsExtremeGainConfirmation));
            OnPropertyChanged(nameof(SectorGainSummary));
            OnPropertyChanged(nameof(LoadedGainProfileText));
            OnPropertyChanged(nameof(HasLoadedGainProfile));
            RaiseTransformationCanExecute();

            StatusMessage =
                $"Loaded the approved directional gains for {chosen.GameId} " +
                "into the 8-sector model.";
        });
    }

    /// <summary>
    /// The user accepted a clamped or extreme gain for this run. The choice is
    /// not stored and does not survive a stop.
    /// </summary>
    public bool AllowExtremeGains
    {
        get => _allowExtremeGains;
        set
        {
            if (SetProperty(ref _allowExtremeGains, value))
            {
                RaiseTransformationCanExecute();
            }
        }
    }

    /// <summary>The gain model the running session applies.</summary>
    public string TransformationModeText => Live?.GainModeDescription ?? "—";

    /// <summary>
    /// Whether the named process is in front right now. False also means the
    /// hook is installed but movement passes through unchanged.
    /// </summary>
    public bool IsBoundaryMatchedNow => Live?.BoundaryMatched ?? false;

    public string BoundaryMatchText => Live is null
        ? "Boundary match: —"
        : Live.BoundaryMatched
            ? "Boundary match: yes — the named process is in front, so movement is transformed"
            : "Boundary match: no — another window is in front, so movement passes through unchanged";

    public bool IsPanicBypassed => Live?.IsBypassed ?? false;

    public string PanicStateText => Live is null
        ? "Instant restore: —"
        : Live.IsBypassed
            ? "Instant restore active — every direction is 1.0x until you resume"
            : "Instant restore ready — one press passes movement through at 1.0x";

    public string PanicHotkeyText => Live?.PanicHotkey is { } hotkey
        ? $"Global panic hotkey: {hotkey}"
        : "Global panic hotkey: not registered on this host — use the button";

    public string TransformedEventsText => Live is null
        ? "Transformed events: —"
        : "Transformed events: " +
          Live.TransformedEvents.ToString(
              "N0",
              System.Globalization.CultureInfo.InvariantCulture);

    public bool CanPanicTransformation => IsTransforming && !IsPanicBypassed;

    public bool CanResumeTransformation => IsTransforming && IsPanicBypassed;

    public AsyncRelayCommand PanicTransformationCommand { get; }

    public AsyncRelayCommand ResumeTransformationCommand { get; }

    public bool IsTransforming => _transformationSession is { IsActive: true };

    /// <summary>
    /// Why Start is refused right now, for the card to show beside the disabled
    /// button. Empty when the host activity is free.
    /// </summary>
    public string TransformationBlockedReason =>
        _activityGuard?.Read() is
        { Activity: HostInputActivity.StudySession } study
            ? $"A study session ({study.OwnerId}) is running. Finish or abort " +
              "it before starting a transformation."
            : string.Empty;

    public bool HasTransformationBlockedReason =>
        TransformationBlockedReason.Length > 0;

    /// <summary>
    /// A running study session owns the host, so the button is disabled and
    /// <see cref="TransformationBlockedReason"/> says why.
    /// </summary>
    public bool CanStartTransformation =>
        !IsTransforming &&
        _transformation is not null &&
        !string.IsNullOrWhiteSpace(TransformationBoundary) &&
        !HasTransformationBlockedReason &&
        (!NeedsExtremeGainConfirmation || AllowExtremeGains);

    public string TransformationStatusText => IsTransforming
        ? IsBoundaryMatchedNow
            ? $"Transforming — {TransformationCountersText}"
            : $"Armed — waiting for '{_transformationSession?.ApplicationBoundary}'. " +
              $"{TransformationCountersText}"
        : "Not running";

    /// <summary>
    /// Opt-in for the next run only. It is off at every launch and is not
    /// saved anywhere.
    /// </summary>
    public bool SaveRunSummary
    {
        get => _saveRunSummary;
        set => SetProperty(ref _saveRunSummary, value);
    }

    /// <summary>
    /// The opt-in applies to one run. It cannot be changed once a run has
    /// started, and it resets to off when that run ends so the next run needs
    /// a fresh explicit choice.
    /// </summary>
    public bool CanChangeRunSummaryOptIn => !IsTransforming;

    public string RunSummaryHelpText =>
        "A summary holds aggregate counts and coarse direction and size " +
        "buckets for movement that was transformed. It holds no raw movement, " +
        "cursor position, per-event times, window titles, keystrokes or game " +
        "outcomes. It is never used for analysis or profile changes.";

    public bool HasActiveCapture => IsTransforming && _activeCaptureContext is not null;

    public string CaptureStatusText => "Summary capture is on for this run";

    public string RunSummaryErrorMessage => _runSummaryErrorMessage;

    public bool HasRunSummaryErrorMessage => _runSummaryErrorMessage.Length > 0;

    private void ReportTransformationFailure(string message)
    {
        _transformationErrorMessage = message;
        StatusMessage = string.Empty;
        ErrorMessage = null;
        OnPropertyChanged(nameof(TransformationErrorMessage));
        OnPropertyChanged(nameof(HasTransformationErrorMessage));
    }

    private void ClearTransformationFailure()
    {
        if (_transformationErrorMessage.Length == 0)
        {
            return;
        }

        _transformationErrorMessage = string.Empty;
        OnPropertyChanged(nameof(TransformationErrorMessage));
        OnPropertyChanged(nameof(HasTransformationErrorMessage));
    }

    public string TransformationCountersText => _transformationSession is { } session
        ? $"{session.TransformedEvents} movements replaced, " +
          $"{session.PassedThroughEvents} passed through"
        : string.Empty;

    /// <summary>
    /// Starts a transformation through the experimental gate. Every refusal
    /// (experimental mode off, no boundary, no adapter, bad gains) is reported
    /// in the Input Transformation card and nothing is started.
    /// </summary>
    public async Task StartTransformationAsync(
        CancellationToken cancellationToken = default)
    {
        if (_transformation is null)
        {
            ReportTransformationFailure(
                "Input transformation is not configured in this build.");
            return;
        }

        ClearRunSummaryFailure();

        var gains = DescribeGains();

        if (IsEightSectorMode)
        {
            if (_sectorGains.All(gain => gain == 1.0))
            {
                ReportTransformationFailure(
                    "Every sector gain is 1.0, so there is nothing to " +
                    "transform. Load an approved profile, or switch to " +
                    "Simple X/Y.");
                return;
            }
        }
        else
        {
            if (!gains.Ok)
            {
                ReportTransformationFailure(
                    "Enter a gain between 0.1 and 10 for both axes.");
                return;
            }

            if (gains.NeedsConfirmation && !AllowExtremeGains)
            {
                ReportTransformationFailure(
                    "The gains are clamped or extreme, so nothing was started. " +
                    gains.Notice);
                return;
            }

            if (gains.Horizontal == 1.0 && gains.Vertical == 1.0)
            {
                ReportTransformationFailure(
                    "Both gains are 1.0, so there is nothing to transform.");
                return;
            }
        }

        if (TransformationBoundaryPolicy.NamesUamItself(TransformationBoundary))
        {
            ReportTransformationFailure(
                "The boundary may not name UAM's own process: the hook would " +
                "transform UAM's own pointer input and feed the study back " +
                "into itself.");
            return;
        }

        var request = new InputTransformationRequest
        {
            ApplicationBoundary = TransformationBoundary.Trim(),
            HorizontalGain = gains.Horizontal,
            VerticalGain = gains.Vertical,
            GainMode = _gainMode,
            SectorGains = IsEightSectorMode ? [.. _sectorGains] : null,
            UserActivated = true
        };

        if (_activityGuard is not null)
        {
            var reservation = _activityGuard.Acquire(
                HostInputActivity.InputTransformation,
                request.ApplicationBoundary);

            if (!reservation.Acquired)
            {
                // A study session owns the host: refuse and name it.
                ReportTransformationFailure(reservation.Message);
                OnTransformationChanged();
                return;
            }

            _transformationLeaseOwner = request.ApplicationBoundary;
        }

        try
        {
            await RunSafeAsync(async () =>
            {
                ClearTransformationFailure();

                var collector = TryCreateRunCollector(
                    request,
                    out var captureContext);
                var startRequest = collector is not null
                    ? request with { RunObserver = collector }
                    : request;

                IInputTransformationSession session;

                try
                {
                    session = await _transformation.StartAsync(
                        startRequest,
                        cancellationToken);
                }
                catch (InputModeRefusedException exception)
                {
                    // Experimental Mode off or no adapter: the reason belongs
                    // in the card, next to the button, not in the page bar.
                    ReportTransformationFailure(exception.Message);
                    return;
                }
                catch (InputTransformationUnavailableException exception)
                {
                    ReportTransformationFailure(exception.Message);
                    return;
                }

                _transformationSession = session;
                _activeCollector = collector;
                _activeCaptureContext = captureContext;

                if (collector is not null && captureContext is not null)
                {
                    _runCheckpoint.Write(captureContext);
                }

                _boundaryPreferences.Record(request.ApplicationBoundary);
                RefreshRecentBoundaries();
                StatusMessage = IsEightSectorMode
                    ? $"Transforming '{request.ApplicationBoundary}' while it " +
                      "is the foreground application (8-sector gains)."
                    : $"Transforming '{request.ApplicationBoundary}' while it " +
                      $"is the foreground application (x " +
                      $"{request.HorizontalGain:0.###} / y " +
                      $"{request.VerticalGain:0.###}).";
                OnTransformationChanged();
            });
        }
        finally
        {
            if (!IsTransforming)
            {
                ReleaseTransformationActivity();
            }
        }
    }

    /// <summary>Frees the host activity so a study session can start.</summary>
    private void ReleaseTransformationActivity()
    {
        if (_transformationLeaseOwner is not { } owner)
        {
            return;
        }

        _activityGuard?.Release(HostInputActivity.InputTransformation, owner);
        _transformationLeaseOwner = null;
    }

    /// <summary>
    /// Stops the session and unhooks the adapter. <paramref name="status"/> is
    /// the explicit run lifecycle for an opted-in summary; the default is a
    /// normal stop by the user.
    /// </summary>
    public async Task StopTransformationAsync(
        TransformationRunStatus status = TransformationRunStatus.Completed)
    {
        // A stop ends the run, so an old refusal no longer applies.
        ClearTransformationFailure();

        var session = _transformationSession;

        if (session is null)
        {
            return;
        }

        _transformationSession = null;
        var collector = _activeCollector;
        var captureContext = _activeCaptureContext;
        _activeCollector = null;
        _activeCaptureContext = null;
        var replaced = session.TransformedEvents;
        var passed = session.PassedThroughEvents;

        await session.DisposeAsync();
        ReleaseTransformationActivity();

        if (collector is not null && captureContext is not null)
        {
            await FinalizeRunCaptureAsync(collector, captureContext, status);
        }

        // A per-run opt-in does not carry into the next run.
        SaveRunSummary = false;

        StatusMessage =
            $"Transformation stopped: {replaced} movements replaced, " +
            $"{passed} passed through.";
        OnTransformationChanged();
    }

    /// <summary>
    /// Builds the aggregate collector only when the user opted in for this
    /// run. A setup failure is reported in the summary area and the
    /// transformation still starts without capture.
    /// </summary>
    private TransformationRunCollector? TryCreateRunCollector(
        InputTransformationRequest request,
        out TransformationRunCaptureContext? context)
    {
        context = null;

        if (!SaveRunSummary || _transformation is null)
        {
            return null;
        }

        try
        {
            var status = _transformation.AdapterStatus;
            var boundary = request.ApplicationBoundary;
            var platform = string.IsNullOrWhiteSpace(status.Platform)
                ? "unknown"
                : status.Platform.Trim();
            var adapter = string.IsNullOrWhiteSpace(status.Detail)
                ? "platform adapter"
                : status.Detail.Trim();

            context = new TransformationRunCaptureContext
            {
                Id = "run_" + Guid.NewGuid().ToString("N"),
                StartedAtUtc = DateTime.UtcNow,
                AppVersion = UAM.Core.AppVersion.Of(
                    typeof(SettingsViewModel).Assembly),
                Platform = platform,
                ApplicationBoundary = boundary,
                GainModeDescription = DescribeCapturedGainMode(request),
                HorizontalGain = request.HorizontalGain,
                VerticalGain = request.VerticalGain,
                AdapterDescription = adapter
            };

            return new TransformationRunCollector(context);
        }
        catch (Exception)
        {
            context = null;
            ReportRunSummaryFailure(
                "Summary capture could not be set up. The transformation " +
                "still runs, but no summary will be saved for this run.");
            return null;
        }
    }

    private static string DescribeCapturedGainMode(
        InputTransformationRequest request)
    {
        if (request.GainMode != InputGainMode.EightSector)
        {
            return request.GainModeDescription;
        }

        var gains = request.SectorGains ?? [];
        var values = string.Join(
            ", ",
            gains.Select(gain => gain.ToString("0.###", CultureInfo.InvariantCulture)));
        var text = $"8-Sector gains: {values}";

        return text.Length <= 200 ? text : text[..200];
    }

    /// <summary>
    /// Writes the final aggregate summary once. A failure of the collector or
    /// the store is reported in the summary area and never stops or fails the
    /// stopped transformation.
    /// </summary>
    private async Task FinalizeRunCaptureAsync(
        TransformationRunCollector collector,
        TransformationRunCaptureContext context,
        TransformationRunStatus status)
    {
        TransformationRunSummary summary;

        try
        {
            summary = collector.Complete(status);
        }
        catch (Exception)
        {
            summary = TransformationRunCollector.CreateCaptureFailed(context);
        }

        try
        {
            if (_runSummaries is null)
            {
                ReportRunSummaryFailure(
                    "The transformation run ended, but its summary could not be saved.");
                return;
            }

            await _runSummaries.SaveAsync(summary, CancellationToken.None);
        }
        catch (Exception)
        {
            ReportRunSummaryFailure(
                "The transformation run ended, but its summary could not be saved.");
        }
        finally
        {
            _runCheckpoint.Clear();
        }
    }

    /// <summary>
    /// Turns a marker left by an unfinished run into an Interrupted partial
    /// summary at the next start. It contains only run metadata and zero
    /// counts, so it claims nothing that was not observed.
    /// </summary>
    private async Task RecoverInterruptedRunAsync(
        CancellationToken cancellationToken)
    {
        if (_runSummaries is null)
        {
            return;
        }

        var context = _runCheckpoint.TryRead();

        if (context is null)
        {
            return;
        }

        try
        {
            var summary = TransformationRunCollector.CreateInterrupted(context);
            await _runSummaries.SaveAsync(summary, cancellationToken);
            _runCheckpoint.Clear();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Recovery must not break Settings; the marker stays for the next
            // start so the partial record is not lost.
            ReportRunSummaryFailure(
                "An unfinished transformation run summary could not be saved.");
        }
    }

    private void ReportRunSummaryFailure(string message)
    {
        _runSummaryErrorMessage = message;
        OnPropertyChanged(nameof(RunSummaryErrorMessage));
        OnPropertyChanged(nameof(HasRunSummaryErrorMessage));
    }

    private void ClearRunSummaryFailure()
    {
        if (_runSummaryErrorMessage.Length == 0)
        {
            return;
        }

        _runSummaryErrorMessage = string.Empty;
        OnPropertyChanged(nameof(RunSummaryErrorMessage));
        OnPropertyChanged(nameof(HasRunSummaryErrorMessage));
    }

    /// <summary>
    /// The session counters only move on the hook thread, so the page refresh
    /// is what makes them visible.
    /// </summary>
    private void RaiseTransformationCanExecute()
    {
        OnPropertyChanged(nameof(CanStartTransformation));
        OnPropertyChanged(nameof(CanPanicTransformation));
        OnPropertyChanged(nameof(CanResumeTransformation));
        StartTransformationCommand.RaiseCanExecuteChanged();
        StopTransformationCommand.RaiseCanExecuteChanged();
        PanicTransformationCommand.RaiseCanExecuteChanged();
        ResumeTransformationCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// Instant restore. Nothing is unhooked, so the pointer keeps moving at the
    /// physical rate and the gains can come back with one press.
    /// </summary>
    public Task PanicTransformationAsync()
    {
        if (_transformationSession is not { } session || !CanPanicTransformation)
        {
            return Task.CompletedTask;
        }

        session.Panic();

        StatusMessage =
            "Instant restore: movement now passes through at 1.0x in every " +
            "direction. Resume gains applies the gains again.";
        OnTransformationChanged();

        return Task.CompletedTask;
    }

    public Task ResumeTransformationAsync()
    {
        if (_transformationSession is not { } session || !CanResumeTransformation)
        {
            return Task.CompletedTask;
        }

        session.Resume();

        StatusMessage = "Instant restore is off; the gains apply again.";
        OnTransformationChanged();

        return Task.CompletedTask;
    }

    /// <summary>
    /// Re-reads the host activity and the live counters. The counters move on
    /// the hook thread and a study session can start or end on another page, so
    /// the view calls this on a timer while the page is open. The reason is only
    /// announced when it changes, to keep the binding quiet.
    /// </summary>
    public void RefreshTransformationState()
    {
        RefreshInputModeStatus();

        var reason = TransformationBlockedReason;

        if (!string.Equals(reason, _lastBlockedReason, StringComparison.Ordinal))
        {
            _lastBlockedReason = reason;
            OnPropertyChanged(nameof(TransformationBlockedReason));
            OnPropertyChanged(nameof(HasTransformationBlockedReason));
            RaiseTransformationCanExecute();
        }

        if (!IsTransforming)
        {
            return;
        }

        OnPropertyChanged(nameof(TransformationCountersText));
        OnPropertyChanged(nameof(TransformationStatusText));
        OnPropertyChanged(nameof(TransformationModeText));
        OnPropertyChanged(nameof(BoundaryMatchText));
        OnPropertyChanged(nameof(IsBoundaryMatchedNow));
        OnPropertyChanged(nameof(PanicStateText));
        OnPropertyChanged(nameof(PanicHotkeyText));
        OnPropertyChanged(nameof(IsPanicBypassed));
        OnPropertyChanged(nameof(TransformedEventsText));
        PanicTransformationCommand.RaiseCanExecuteChanged();
        ResumeTransformationCommand.RaiseCanExecuteChanged();
    }

    private void OnTransformationChanged()
    {
        RefreshInputModeStatus();
        _lastBlockedReason = TransformationBlockedReason;
        OnPropertyChanged(nameof(IsTransforming));
        OnPropertyChanged(nameof(CanChangeRunSummaryOptIn));
        OnPropertyChanged(nameof(HasActiveCapture));
        OnPropertyChanged(nameof(TransformationStatusText));
        OnPropertyChanged(nameof(TransformationCountersText));
        OnPropertyChanged(nameof(TransformationModeText));
        OnPropertyChanged(nameof(BoundaryMatchText));
        OnPropertyChanged(nameof(IsBoundaryMatchedNow));
        OnPropertyChanged(nameof(PanicStateText));
        OnPropertyChanged(nameof(PanicHotkeyText));
        OnPropertyChanged(nameof(IsPanicBypassed));
        OnPropertyChanged(nameof(TransformedEventsText));
        OnPropertyChanged(nameof(TransformationBlockedReason));
        OnPropertyChanged(nameof(HasTransformationBlockedReason));
        RaiseTransformationCanExecute();
    }

    private InputTransformationDiagnostics? Live =>
        _transformationSession?.Diagnostics;

    private void OnGainTextChanged()
    {
        // A corrected gain makes the old refusal stale.
        ClearTransformationFailure();
        OnPropertyChanged(nameof(GainNoticeText));
        OnPropertyChanged(nameof(HasGainNotice));
        OnPropertyChanged(nameof(NeedsExtremeGainConfirmation));
        RaiseTransformationCanExecute();
    }

    /// <summary>
    /// Reads both gain boxes once and says what will happen: a value above the
    /// accepted range is clamped, a value far from 1.0 is treated as a possible
    /// typo, and both need the user's confirmation before the hook starts.
    /// </summary>
    private (bool Ok, double Horizontal, double Vertical, string Notice, bool NeedsConfirmation)
        DescribeGains()
    {
        if (!TryParseGainNumber(HorizontalGainText, out var horizontal) ||
            !TryParseGainNumber(VerticalGainText, out var vertical))
        {
            return (false, 0, 0, string.Empty, false);
        }

        var notes = new List<string>();
        var needsConfirmation = false;

        (string? Text, string Label)[] values =
            [(HorizontalGainText, "Horizontal"), (VerticalGainText, "Vertical")];

        foreach (var (text, label) in values)
        {
            var evaluation = TransformationGainLimits.Evaluate(text, label);

            if (evaluation.Notice is not null)
            {
                notes.Add(evaluation.Notice);
            }

            needsConfirmation |= evaluation.NeedsConfirmation;
        }

        if (needsConfirmation)
        {
            notes.Add("Tick \"Use these gains anyway\" to start.");
        }

        return (
            true,
            TransformationGainLimits.Clamp(horizontal),
            TransformationGainLimits.Clamp(vertical),
            string.Join(" ", notes),
            needsConfirmation);
    }

    private static bool TryParseGainNumber(string? text, out double gain)
    {
        return TransformationGainLimits.TryParse(text, out gain);
    }

    // ---- Database health and maintenance ----

    public DatabaseHealthReport? Health
    {
        get => _health;
        private set
        {
            if (SetProperty(ref _health, value))
            {
                OnPropertyChanged(nameof(HasHealth));
                OnPropertyChanged(nameof(HealthSummary));
                OnPropertyChanged(nameof(QuickCheckText));
                OnPropertyChanged(nameof(DatabaseSizeText));
                OnPropertyChanged(nameof(WalSizeText));
                OnPropertyChanged(nameof(LastBackupText));
                OnPropertyChanged(nameof(DiskSpaceText));
                OnPropertyChanged(nameof(HealthWarning));
                OnPropertyChanged(nameof(HasHealthWarning));
            }
        }
    }

    public bool HasHealth => _health is not null;

    public string HealthSummary => _health?.Summary ?? "Health has not been checked yet.";

    public string QuickCheckText => _health is null
        ? "—"
        : _health.QuickCheckOk
            ? "ok"
            : _health.QuickCheckMessage;

    public string DatabaseSizeText => _health is null
        ? "—"
        : FormatBytes(_health.DatabaseBytes);

    public string WalSizeText => _health is null
        ? "—"
        : FormatBytes(_health.WalBytes);

    public string LastBackupText => _health is null
        ? "—"
        : _health.LastBackupPath is { Length: > 0 } path
            ? $"{path} ({_health.LastBackupUtc:yyyy-MM-dd HH:mm} UTC)"
            : "No backup found beside the database.";

    public string DiskSpaceText => _health is null
        ? "—"
        : _health.AvailableFreeBytes is { } free
            ? $"{FormatBytes(free)} free"
            : "Unknown";

    public string HealthWarning => _health switch
    {
        { IsReadOnly: true } => "The database file is read-only. Changes such as imports, exclusions and profile edits cannot be saved until you remove the read-only attribute or fix folder permissions.",
        { IsLowDiskSpace: true } => "The disk holding the database is almost full. Free space before importing or optimizing, or export a backup to another drive.",
        { DatabaseExists: false } => "No local database exists yet. Import data or complete a Lab session to create one.",
        { QuickCheckOk: false } => $"The health check failed: {_health.QuickCheckMessage}. Restore a backup from a known-good file before continuing.",
        _ => string.Empty
    };

    public bool HasHealthWarning => HealthWarning.Length > 0;

    public bool CanMaintainDatabase =>
        _maintenance is not null && _health is { DatabaseExists: true, QuickCheckOk: true };

    public AsyncRelayCommand CheckpointWalCommand { get; }

    public AsyncRelayCommand VacuumCommand { get; }

    public AsyncRelayCommand AnalyzeCommand { get; }

    public AsyncRelayCommand OptimizeDatabaseCommand { get; }

    private async Task LoadHealthAsync(CancellationToken cancellationToken)
    {
        if (_maintenance is null)
        {
            return;
        }

        try
        {
            Health = await _maintenance.GetHealthAsync(cancellationToken);
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or
            UnauthorizedAccessException or DatabaseMaintenanceException)
        {
            // The page keeps showing the last report, and the message is shown
            // in the existing error area.
            if (!HasError)
            {
                ErrorMessage = exception.Message;
            }
        }
    }

    private async Task RunMaintenanceAsync(
        Func<CancellationToken, Task<DatabaseMaintenanceResult>> action,
        CancellationToken cancellationToken = default)
    {
        await RunSafeAsync(async () =>
        {
            var result = await action(cancellationToken);
            StatusMessage = result.Message;
            await LoadHealthAsync(cancellationToken);
        });
    }

    public async Task RefreshHealthAsync(CancellationToken cancellationToken = default)
    {
        if (_maintenance is null)
        {
            ReportActionFailure("Database maintenance is not configured in this build.");
            return;
        }

        await RunSafeAsync(async () =>
        {
            Health = await _maintenance.GetHealthAsync(cancellationToken);
            StatusMessage = Health.Summary;
        });
    }

    public async Task CheckpointWalAsync(CancellationToken cancellationToken = default)
    {
        if (_maintenance is null)
        {
            ReportActionFailure("Database maintenance is not configured in this build.");
            return;
        }

        await RunMaintenanceAsync(
            token => _maintenance.CheckpointWalAsync(token),
            cancellationToken);
    }

    public async Task VacuumAsync(CancellationToken cancellationToken = default)
    {
        if (_maintenance is null)
        {
            ReportActionFailure("Database maintenance is not configured in this build.");
            return;
        }

        await RunMaintenanceAsync(token => _maintenance.VacuumAsync(token), cancellationToken);
    }

    public async Task AnalyzeDatabaseAsync(CancellationToken cancellationToken = default)
    {
        if (_maintenance is null)
        {
            ReportActionFailure("Database maintenance is not configured in this build.");
            return;
        }

        await RunMaintenanceAsync(token => _maintenance.AnalyzeAsync(token), cancellationToken);
    }

    public async Task OptimizeDatabaseAsync(CancellationToken cancellationToken = default)
    {
        if (_maintenance is null)
        {
            ReportActionFailure("Database maintenance is not configured in this build.");
            return;
        }

        await RunMaintenanceAsync(
            token => _maintenance.OptimizeAsync(vacuum: true, token),
            cancellationToken);
    }

    // ---- Data management (import history, exclusion, archive, deletion) ----

    public ObservableCollection<ImportHistoryItemViewModel> ImportHistory { get; } = [];

    public ObservableCollection<SessionManagementItemViewModel> SessionHistory { get; } = [];

    public bool HasImportHistory => ImportHistory.Count > 0;

    public bool HasSessionHistory => SessionHistory.Count > 0;

    public bool CanManageData => _dataManagement is not null;

    public string BulkExcludeSessionIdsText
    {
        get => _bulkExcludeSessionIdsText;
        set => SetProperty(ref _bulkExcludeSessionIdsText, value ?? string.Empty);
    }

    public string ExclusionReasonText
    {
        get => _exclusionReasonText;
        set => SetProperty(ref _exclusionReasonText, value ?? string.Empty);
    }

    public string ArchiveCutoffText
    {
        get => _archiveCutoffText;
        set => SetProperty(ref _archiveCutoffText, value ?? string.Empty);
    }

    public string ArchiveDestinationPath
    {
        get => _archiveDestinationPath;
        set => SetProperty(ref _archiveDestinationPath, value ?? string.Empty);
    }

    public string? PendingConfirmationText
    {
        get => _pendingConfirmationText;
        private set
        {
            if (SetProperty(ref _pendingConfirmationText, value))
            {
                OnPropertyChanged(nameof(HasPendingConfirmation));
                OnPropertyChanged(nameof(PendingConfirmationVisibilityText));
                ConfirmPendingCommand.RaiseCanExecuteChanged();
                CancelPendingCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasPendingConfirmation => !string.IsNullOrWhiteSpace(_pendingConfirmationText);

    public string PendingConfirmationVisibilityText => PendingConfirmationText ?? string.Empty;

    public AsyncRelayCommand ConfirmPendingCommand { get; }

    public RelayCommand CancelPendingCommand { get; }

    public AsyncRelayCommand RequestArchiveOldDataCommand { get; }

    public AsyncRelayCommand BulkExcludeCommand { get; }

    public bool IsDataBusy
    {
        get => _isDataBusy;
        private set => SetProperty(ref _isDataBusy, value);
    }

    private async Task LoadDataManagementAsync(CancellationToken cancellationToken)
    {
        if (_dataManagement is null)
        {
            return;
        }

        try
        {
            var imports = await _dataManagement.GetImportsAsync(cancellationToken);
            var sessions = await _dataManagement.GetSessionsAsync(cancellationToken);

            ImportHistory.Clear();
            foreach (var import in imports)
            {
                var captured = import;
                ImportHistory.Add(new ImportHistoryItemViewModel(
                    import,
                    () => RequestDeleteImportAsync(captured)));
            }

            SessionHistory.Clear();
            foreach (var session in sessions)
            {
                var captured = session;
                SessionHistory.Add(new SessionManagementItemViewModel(
                    session,
                    () => ToggleSessionExclusionAsync(captured),
                    () => RequestDeleteSessionAsync(captured)));
            }

            OnPropertyChanged(nameof(HasImportHistory));
            OnPropertyChanged(nameof(HasSessionHistory));
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException)
        {
            if (!HasError)
            {
                ErrorMessage = exception.Message;
            }
        }
    }

    private Task RequestDeleteImportAsync(ImportHistoryItem item)
    {
        return SetPendingConfirmationAsync(
            $"Delete the import '{item.Record.SourceSessionId}' from " +
            $"{item.Record.Provider}? This removes " +
            $"{item.StoredObservationCount} observation(s) in this block and " +
            "its import record. Empty sessions are removed too. This cannot be " +
            "undone unless you restore a backup.",
            cancellationToken => DeleteImportCoreAsync(item.Record.Id, cancellationToken));
    }

    private Task RequestDeleteSessionAsync(TrainingSessionSummary session)
    {
        return SetPendingConfirmationAsync(
            $"Delete session '{session.SessionId}' for {session.GameId}? This " +
            $"removes {session.ObservationCount} observation(s) across every " +
            "game and block and its import provenance. This cannot be undone " +
            "unless you restore a backup.",
            cancellationToken => DeleteSessionCoreAsync(session.SessionId, cancellationToken));
    }

    private Task ToggleSessionExclusionAsync(TrainingSessionSummary session)
    {
        if (_dataManagement is null)
        {
            return Task.CompletedTask;
        }

        if (session.HasExclusions)
        {
            return RunDataActionAsync(async token =>
            {
                var updated = await _dataManagement.UndoExclusionAsync(
                    session.SessionId,
                    token);
                StatusMessage = $"Restored {updated} observation(s) in " +
                    $"'{session.SessionId}' to the analysis.";
                await LoadDataManagementAsync(token);
            });
        }

        var reason = string.IsNullOrWhiteSpace(ExclusionReasonText)
            ? "operator-excluded"
            : ExclusionReasonText.Trim();

        return RunDataActionAsync(async token =>
        {
            var updated = await _dataManagement.BulkExcludeAsync(
                [session.SessionId],
                reason,
                token);
            StatusMessage = $"Excluded '{session.SessionId}' ({updated} " +
                $"observation(s), reason '{reason}').";
            await LoadDataManagementAsync(token);
        });
    }

    private Task RequestBulkExcludeAsync()
    {
        if (_dataManagement is null)
        {
            return Task.CompletedTask;
        }

        var ids = BulkExcludeSessionIdsText
            .Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var reason = string.IsNullOrWhiteSpace(ExclusionReasonText)
            ? "operator-excluded"
            : ExclusionReasonText.Trim();

        if (ids.Count == 0)
        {
            ReportActionFailure(
                "Enter at least one session id (separated by commas or new lines) to exclude.");
            return Task.CompletedTask;
        }

        var matching = SessionHistory
            .Where(x => ids.Contains(x.SessionId, StringComparer.Ordinal))
            .Select(x => x.Session)
            .ToList();
        var rows = matching.Sum(x => x.ObservationCount);

        return SetPendingConfirmationAsync(
            $"Exclude {matching.Count} session(s) and {rows} observation(s) " +
            $"with reason '{reason}'? Excluded rows stay stored and can be " +
            "restored with Undo exclusion.",
            cancellationToken => BulkExcludeCoreAsync(ids, reason, cancellationToken));
    }

    private Task RequestArchiveOldDataAsync()
    {
        if (_dataManagement is null || !TryParseArchiveCutoff(out var cutoff))
        {
            return Task.CompletedTask;
        }

        var destination = string.IsNullOrWhiteSpace(ArchiveDestinationPath)
            ? Path.Combine(DatabaseFolder, $"uam-archive-{cutoff:yyyyMMdd}.json")
            : ArchiveDestinationPath.Trim();

        var matching = SessionHistory
            .Where(x => x.Session.LastObservationUtc < cutoff)
            .Select(x => x.Session)
            .ToList();
        var rows = matching.Sum(x => x.ObservationCount);

        return SetPendingConfirmationAsync(
            $"Archive {matching.Count} session(s) and {rows} observation(s) " +
            "whose last observation is before " +
            $"{cutoff:yyyy-MM-dd} UTC to '{destination}' and then remove them " +
            "from the live database? The archive is written completely before " +
            "any live row is deleted.",
            cancellationToken => ArchiveOldDataCoreAsync(cutoff, destination, cancellationToken));
    }

    private bool TryParseArchiveCutoff(out DateTime cutoff)
    {
        if (DateTime.TryParseExact(
                ArchiveCutoffText.Trim(),
                "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal |
                System.Globalization.DateTimeStyles.AdjustToUniversal,
                out cutoff))
        {
            return true;
        }

        ReportActionFailure("Archive cutoff must be a date in YYYY-MM-DD format.");
        return false;
    }

    private Task SetPendingConfirmationAsync(
        string text,
        Func<CancellationToken, Task> action)
    {
        CancelPending();
        PendingConfirmationText = text;
        _pendingConfirmationAction = action;
        return Task.CompletedTask;
    }

    private async Task ConfirmPendingAsync()
    {
        var action = _pendingConfirmationAction;
        var text = _pendingConfirmationText;
        PendingConfirmationText = null;
        _pendingConfirmationAction = null;

        if (action is null)
        {
            return;
        }

        await action(CancellationToken.None);
        if (!HasError && !string.IsNullOrWhiteSpace(StatusMessage))
        {
            StatusMessage = $"{text?.Split('?')[0]}? {StatusMessage}";
        }
    }

    private void CancelPending()
    {
        PendingConfirmationText = null;
        _pendingConfirmationAction = null;
    }

    private async Task RunDataActionAsync(Func<CancellationToken, Task> action)
    {
        IsDataBusy = true;
        try
        {
            await RunSafeAsync(() => action(CancellationToken.None));
        }
        finally
        {
            IsDataBusy = false;
        }
    }

    /// <summary>
    /// Deletes one import after explicit confirmation. Without confirmation the
    /// action is refused and nothing is changed.
    /// </summary>
    public async Task DeleteImportAsync(
        string importId,
        bool confirmed,
        CancellationToken cancellationToken = default)
    {
        if (!confirmed)
        {
            ReportActionFailure("Deleting an import requires explicit confirmation.");
            return;
        }

        await RunDataActionAsync(token => DeleteImportCoreAsync(importId, token));
    }

    private async Task DeleteImportCoreAsync(
        string importId,
        CancellationToken cancellationToken)
    {
        if (_dataManagement is null)
        {
            ReportActionFailure("Data management is not configured in this build.");
            return;
        }

        await RunSafeAsync(async () =>
        {
            var result = await _dataManagement.DeleteImportAsync(
                importId,
                cancellationToken);
            StatusMessage = result.Message;
            await LoadHealthAsync(cancellationToken);
            await LoadDataManagementAsync(cancellationToken);
        });
    }

    /// <summary>Deletes one session after explicit confirmation.</summary>
    public async Task DeleteSessionAsync(
        string sessionId,
        bool confirmed,
        CancellationToken cancellationToken = default)
    {
        if (!confirmed)
        {
            ReportActionFailure("Deleting a session requires explicit confirmation.");
            return;
        }

        await RunDataActionAsync(token => DeleteSessionCoreAsync(sessionId, token));
    }

    private async Task DeleteSessionCoreAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        if (_dataManagement is null)
        {
            ReportActionFailure("Data management is not configured in this build.");
            return;
        }

        await RunSafeAsync(async () =>
        {
            var result = await _dataManagement.DeleteSessionAsync(
                sessionId,
                cancellationToken);
            StatusMessage = result.Message;
            await LoadHealthAsync(cancellationToken);
            await LoadDataManagementAsync(cancellationToken);
        });
    }

    public async Task UndoExclusionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (_dataManagement is null)
        {
            ReportActionFailure("Data management is not configured in this build.");
            return;
        }

        await RunDataActionAsync(async token =>
        {
            var updated = await _dataManagement.UndoExclusionAsync(
                sessionId,
                token);
            StatusMessage = $"Restored {updated} observation(s) in '{sessionId}'.";
            await LoadHealthAsync(token);
            await LoadDataManagementAsync(token);
        });
    }

    public async Task BulkExcludeAsync(
        IReadOnlyCollection<string> sessionIds,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (_dataManagement is null)
        {
            ReportActionFailure("Data management is not configured in this build.");
            return;
        }

        await RunDataActionAsync(token => BulkExcludeCoreAsync(sessionIds, reason, token));
    }

    private async Task BulkExcludeCoreAsync(
        IReadOnlyCollection<string> sessionIds,
        string reason,
        CancellationToken cancellationToken)
    {
        if (_dataManagement is null)
        {
            ReportActionFailure("Data management is not configured in this build.");
            return;
        }

        await RunSafeAsync(async () =>
        {
            var updated = await _dataManagement.BulkExcludeAsync(
                sessionIds,
                reason,
                cancellationToken);
            StatusMessage = $"Excluded {updated} observation(s) across " +
                $"{sessionIds.Distinct(StringComparer.Ordinal).Count()} session(s).";
            await LoadDataManagementAsync(cancellationToken);
        });
    }

    public async Task ArchiveOldDataAsync(
        DateTime olderThanUtc,
        string destinationPath,
        bool confirmed,
        CancellationToken cancellationToken = default)
    {
        if (!confirmed)
        {
            ReportActionFailure("Archiving requires explicit confirmation.");
            return;
        }

        await RunDataActionAsync(token => ArchiveOldDataCoreAsync(
            olderThanUtc,
            destinationPath,
            token));
    }

    private async Task ArchiveOldDataCoreAsync(
        DateTime olderThanUtc,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        if (_dataManagement is null)
        {
            ReportActionFailure("Data management is not configured in this build.");
            return;
        }

        await RunSafeAsync(async () =>
        {
            var result = await _dataManagement.ArchiveOldDataAsync(
                olderThanUtc,
                destinationPath,
                cancellationToken);
            StatusMessage = result.Message;
            await LoadHealthAsync(cancellationToken);
            await LoadDataManagementAsync(cancellationToken);
        });
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024L * 1024)
        {
            return $"{bytes / 1024.0:0.0} KB";
        }

        return $"{bytes / (1024.0 * 1024):0.0} MB";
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
            var transformation = _transformationSession is { } session
                ? $"running in '{session.ApplicationBoundary}', mode " +
                  $"{session.Diagnostics.GainModeDescription}, " +
                  $"{session.TransformedEvents} movements replaced, " +
                  $"{session.PassedThroughEvents} passed through, " +
                  $"instant restore {(session.Diagnostics.IsBypassed ? "active" : "ready")}"
                : "not running";

            var facts = new List<KeyValuePair<string, string>>
            {
                new("Version", typeof(SettingsViewModel).Assembly
                    .GetName().Version?.ToString() ?? "unknown"),
                new("Theme", themeName ?? "unknown"),
                new("Player id", PlayerId),
                new("Database path", DatabasePath),
                new("Database status", DatabaseStatus),
                new("Experimental mode", ExperimentalModeStatus),
                new("Input transformation", transformation)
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
        CheckpointWalCommand.RaiseCanExecuteChanged();
        VacuumCommand.RaiseCanExecuteChanged();
        AnalyzeCommand.RaiseCanExecuteChanged();
        OptimizeDatabaseCommand.RaiseCanExecuteChanged();
        ConfirmPendingCommand.RaiseCanExecuteChanged();
        RequestArchiveOldDataCommand.RaiseCanExecuteChanged();
        BulkExcludeCommand.RaiseCanExecuteChanged();
        RaiseExperimentalCanExecute();
        RaiseTransformationCanExecute();
    }

    private void RaiseExperimentalCanExecute()
    {
        EnableExperimentalModeCommand.RaiseCanExecuteChanged();
        DisableExperimentalModeCommand.RaiseCanExecuteChanged();
    }

    private static InputModeInfo DescribeMode(
        string title,
        InputOperatingMode mode,
        string description)
    {
        var evaluation = InputModePolicy.Evaluate(new InputModeConfiguration
        {
            Mode = mode
        });

        return new InputModeInfo
        {
            Title = title,
            ModeName = mode.ToString(),
            Mode = mode,
            Description = description + " " + evaluation.Detail,
            ModifiesInput = evaluation.ModifiesInput
        };
    }

    private static string Count(int? value)
    {
        return value is null ? "—" : UamFormat.Count(value.Value);
    }
}
