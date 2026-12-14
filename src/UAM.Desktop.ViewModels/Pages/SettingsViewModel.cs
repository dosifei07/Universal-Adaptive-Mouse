using System.Collections.ObjectModel;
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
/// <summary>One gain model as shown in the mode picker.</summary>
public sealed record GainModeOption(InputGainMode Mode, string Label);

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
    private readonly TrayPreferences _tray;
    private bool _isTrayAvailable;

    private DashboardSummary? _summary;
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

    public SettingsViewModel(
        UamApplicationOptions options,
        IDashboardService dashboardService,
        IExperimentalModeService? experimentalMode = null,
        IDatabaseMaintenanceService? maintenance = null,
        ExperimentalInputTransformationService? transformation = null,
        IHostActivityGuard? activityGuard = null,
        DiagnosticBundleService? diagnostics = null,
        IProfileService? profiles = null,
        TrayPreferences? tray = null)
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

        OpenLabCommand = new RelayCommand(
            () => RequestNavigation(PageKey.Integrations));

        QuitCommand = new RelayCommand(
            () => QuitRequested?.Invoke(this, EventArgs.Empty));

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

    public bool IsDatabaseReachable => _summary is not null;

    public string DatabaseStatus => _summary is not null
        ? "Connected"
        : HasError
            ? "Unavailable"
            : HasLoaded ? "Unknown" : "Checking…";

    public string SessionCountText => Count(_summary?.SessionCount);

    public string ObservationCountText => Count(_summary?.ObservationCount);

    public string GameCountText => Count(_summary?.GameCount);

    public string ProfileCountText => Count(_summary?.ProfileCount);

    public string PendingApprovalCountText => Count(_summary?.PendingApprovalCount);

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
            token => _dashboardService.GetSummaryAsync(token),
            summary => _summary = summary,
            cancellationToken);

        if (!applied && HasError)
        {
            // A failed check must not leave stale counts that look current.
            _summary = null;
        }

        if (settingsError is not null)
        {
            ErrorMessage = settingsError;
        }

        await LoadApprovedProfileListAsync(cancellationToken);

        RefreshInputModeStatus();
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
            isStudy ? "Recording" : "Idle",
            isStudy
                ? $"The Lab session '{studyOwner}' is recording observations."
                : "No capture is running.");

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
            SetModeStatus(
                InputOperatingMode.InputTransformation,
                IsPanicBypassed
                    ? $"Instant restore on '{boundary}'"
                    : $"Active on '{boundary}'",
                IsPanicBypassed
                    ? "Movement passes through at 1.0x until you resume the gains."
                    : $"{TransformedEventsText}. The hook runs only while that " +
                      "process is in front.");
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
        await StopTransformationAsync();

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

    /// <summary>The only process the transformation may run in.</summary>
    public string TransformationBoundary
    {
        get => _transformationBoundary;
        set
        {
            if (SetProperty(ref _transformationBoundary, value ?? string.Empty))
            {
                // A corrected boundary makes the old refusal stale.
                ClearTransformationFailure();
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
        ? $"Running — {TransformationCountersText}"
        : "Not running";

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

                IInputTransformationSession session;

                try
                {
                    session = await _transformation.StartAsync(
                        request,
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

    /// <summary>Stops the session and unhooks the adapter.</summary>
    public async Task StopTransformationAsync()
    {
        // A stop ends the run, so an old refusal no longer applies.
        ClearTransformationFailure();

        var session = _transformationSession;

        if (session is null)
        {
            return;
        }

        _transformationSession = null;
        var replaced = session.TransformedEvents;
        var passed = session.PassedThroughEvents;

        await session.DisposeAsync();
        ReleaseTransformationActivity();

        StatusMessage =
            $"Transformation stopped: {replaced} movements replaced, " +
            $"{passed} passed through.";
        OnTransformationChanged();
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
