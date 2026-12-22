using System.Collections.ObjectModel;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Formatting;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;

namespace UAM.Desktop.ViewModels;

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

/// <summary>
/// The Data &amp; Backup page: local database location and status, live counts,
/// backup, export and restore, health checks and maintenance, and data
/// management (import provenance, exclusions, archive and deletion). Counts
/// come from the dashboard service, so the view model never touches the
/// database itself.
/// </summary>
public sealed class DataViewModel : PageViewModelBase
{
    private readonly UamApplicationOptions _options;
    private readonly IDashboardService _dashboardService;
    private readonly IDatabaseMaintenanceService? _maintenance;
    private readonly IDataManagementService? _dataManagement;
    private readonly BackupPreferences _backupPreferences;
    private decimal? _automaticBackupRetention;

    private DashboardCounts? _counts;
    private DatabaseHealthReport? _health;
    private string _bulkExcludeSessionIdsText = string.Empty;
    private string _exclusionReasonText = "operator-interrupted";
    private string _archiveCutoffText =
        DateTime.UtcNow.AddYears(-1).ToString("yyyy-MM-dd");
    private string _archiveDestinationPath = string.Empty;
    private string? _pendingConfirmationText;
    private Func<CancellationToken, Task>? _pendingConfirmationAction;
    private bool _isDataBusy;
    private string? _statusMessage;

    public DataViewModel(
        UamApplicationOptions options,
        IDashboardService dashboardService,
        IDatabaseMaintenanceService? maintenance = null,
        IDataManagementService? dataManagement = null,
        BackupPreferences? backupPreferences = null)
        : base(PageKey.Data)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _dashboardService = dashboardService
            ?? throw new ArgumentNullException(nameof(dashboardService));
        _maintenance = maintenance;
        _dataManagement = dataManagement;
        _backupPreferences = backupPreferences ??
            BackupPreferences.ForDatabase(_options.DatabasePath);
        _automaticBackupRetention = _backupPreferences.RetentionLimit;
        _archiveDestinationPath = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(_options.DatabasePath)) ?? ".",
            $"uam-archive-{DateTime.UtcNow:yyyyMMdd}.json");

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => !IsBusy);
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
    }

    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Absolute path of the local SQLite database.</summary>
    public string DatabasePath => Path.GetFullPath(_options.DatabasePath);

    /// <summary>The folder holding the database, for the open-folder action.</summary>
    public string DatabaseFolder =>
        Path.GetDirectoryName(DatabasePath) ?? DatabasePath;

    /// <summary>
    /// Whether UAM writes one dated automatic copy per day beside the database
    /// on start-up. Turning this off also stops retention cleanup.
    /// </summary>
    public bool AutomaticBackupsEnabled
    {
        get => _backupPreferences.AutomaticBackupsEnabled;
        set
        {
            if (_backupPreferences.AutomaticBackupsEnabled == value)
            {
                return;
            }

            _backupPreferences.SetAutomaticBackupsEnabled(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(AutomaticBackupSummaryText));
            OnPropertyChanged(nameof(AutomaticBackupLimitText));
            StatusMessage = string.Empty;
            ErrorMessage = string.Empty;
            ReportStatus(value
                ? "Automatic backups are on. One dated automatic copy is " +
                  "written per day beside the database, and older automatic " +
                  $"copies beyond the newest {RetentionLimit} are removed."
                : "Automatic backups are off. No automatic copy will be " +
                  "written and no backup will be removed.");
        }
    }

    /// <summary>
    /// The visible retention limit: how many dated automatic copies are kept.
    /// Only files named as automatic backups can be removed by this limit.
    /// </summary>
    public decimal? AutomaticBackupRetention
    {
        get => _automaticBackupRetention;
        set
        {
            if (value is null)
            {
                return;
            }

            var rounded = (int)Math.Round(value.Value);
            var clamped = BackupPreferences.ClampLimit(rounded);

            if (_backupPreferences.RetentionLimit == clamped &&
                _automaticBackupRetention == clamped)
            {
                return;
            }

            _backupPreferences.SetRetentionLimit(clamped);
            _automaticBackupRetention = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RetentionLimit));
            OnPropertyChanged(nameof(AutomaticBackupSummaryText));
            OnPropertyChanged(nameof(AutomaticBackupLimitText));
            StatusMessage = string.Empty;
            ErrorMessage = string.Empty;
            ReportStatus(
                $"Automatic backups keep the newest {clamped} dated " +
                "copies beside the database. Older automatic copies beyond " +
                "that limit are removed; manual and upgrade backups are not.");
        }
    }

    public int RetentionLimit => _backupPreferences.RetentionLimit;

    public string AutomaticBackupLimitText =>
        $"Limit: keep {RetentionLimit} automatic " +
        $"cop{(RetentionLimit == 1 ? "y" : "ies")} (allowed: " +
        $"{BackupPreferences.MinimumRetentionLimit}-" +
        $"{BackupPreferences.MaximumRetentionLimit}).";

    public string AutomaticBackupSummaryText => AutomaticBackupsEnabled
        ? "Automatic backups are on. UAM writes at most one dated automatic " +
          $"copy per day beside the database and keeps the newest {RetentionLimit}. " +
          "Older automatic copies beyond that limit are removed. Manual " +
          "backups, upgrade copies and restore safety copies are never removed."
        : "Automatic backups are off. UAM writes no automatic copies and " +
          "removes no backups.";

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

        await RestoreCoreAsync(sourcePath, cancellationToken);
    }

    /// <summary>
    /// The view's restore entry point: the file picker only chooses a file.
    /// Replacing the live database asks for an explicit confirmation in the
    /// page's review banner first, so a wrong pick can still be cancelled.
    /// </summary>
    public Task RequestRestoreDataAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        if (_maintenance is null)
        {
            ReportActionFailure("Restore is not configured in this build.");
            return Task.CompletedTask;
        }

        return SetPendingConfirmationAsync(
            $"Replace the local database with '{sourcePath}'? The data it " +
            "currently holds is kept as a safety copy beside the database, " +
            "and the restored data loads at the next start.",
            cancellationToken => RestoreCoreAsync(sourcePath, cancellationToken));
    }

    private async Task RestoreCoreAsync(
        string sourcePath,
        CancellationToken cancellationToken)
    {
        await RunSafeAsync(async () =>
        {
            var result = await _maintenance!.RestoreAsync(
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

    public override Task OnActivatedAsync(CancellationToken cancellationToken = default)
    {
        return RefreshAsync(cancellationToken);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var applied = await LoadLatestAsync(
            token => _dashboardService.GetCountsAsync(token),
            counts => _counts = counts,
            cancellationToken);

        if (!applied && HasError)
        {
            // A failed check must not leave stale counts that look current.
            _counts = null;
        }

        await LoadHealthAsync(cancellationToken);
        await LoadDataManagementAsync(cancellationToken);

        OnPropertyChanged(string.Empty);
        RaiseCommands();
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
                OnPropertyChanged(nameof(CanMaintainDatabase));
                RaiseCommands();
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

    protected override void OnBusyChanged()
    {
        RaiseCommands();
    }

    protected override void OnOperationFailed()
    {
        // A failed action must not leave the previous success message visible
        // beside the new error.
        StatusMessage = string.Empty;
    }

    private void RaiseCommands()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        CheckpointWalCommand.RaiseCanExecuteChanged();
        VacuumCommand.RaiseCanExecuteChanged();
        AnalyzeCommand.RaiseCanExecuteChanged();
        OptimizeDatabaseCommand.RaiseCanExecuteChanged();
        ConfirmPendingCommand.RaiseCanExecuteChanged();
        RequestArchiveOldDataCommand.RaiseCanExecuteChanged();
        BulkExcludeCommand.RaiseCanExecuteChanged();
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

    private static string Count(int? value)
    {
        return value is null ? "—" : UamFormat.Count(value.Value);
    }
}
