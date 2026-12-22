using System.Collections.ObjectModel;
using System.Globalization;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;
using UAM.Input;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// One input operating mode as shown on the Input page. The description comes
/// from <see cref="InputModePolicy"/> so the UI cannot claim a mode modifies
/// input when the policy refuses it.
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

/// <summary>
/// The Input page: the three input operating modes and the explicit,
/// experimental input transformation controls. Transformation is off by
/// default and requires Experimental Mode in Settings. The page never touches
/// the input layer directly; it goes through the shared
/// <see cref="TransformationCoordinator"/>.
/// </summary>
public sealed class InputViewModel : PageViewModelBase
{
    private readonly TransformationCoordinator _coordinator;
    private readonly IExperimentalModeService? _experimentalMode;
    private readonly IProfileService? _profiles;
    private readonly IHostActivityGuard? _activityGuard;
    private readonly IForegroundApplicationDetector? _foregroundDetector;
    private readonly IRunningApplicationCatalog? _runningApplications;
    private readonly TransformationBoundaryPreferences _boundaryPreferences;
    private readonly PassiveMonitoringCoordinator _passive;
    private string _boundaryDetectionMessage = string.Empty;
    private string _boundarySearchText = string.Empty;
    private IReadOnlyList<string> _runningProcessNames = [];
    private string? _statusMessage;
    private string _transformationBoundary = string.Empty;
    private string _transformationErrorMessage = string.Empty;
    private string _horizontalGainText = "1.10";
    private string _verticalGainText = "1.10";
    private bool _allowExtremeGains;
    private InputGainMode _gainMode = InputGainMode.Simple;
    private double[] _sectorGains =
        Enumerable.Repeat(1.0, SectorGainProfile.SectorCount).ToArray();
    private string? _selectedApprovedProfile;
    private string _loadedGainProfile = string.Empty;
    private bool _saveRunSummary;
    private bool _wasTransforming;
    private bool _wasExperimentalEnabled;

    public InputViewModel(
        TransformationCoordinator coordinator,
        IExperimentalModeService? experimentalMode = null,
        IProfileService? profiles = null,
        IHostActivityGuard? activityGuard = null,
        IForegroundApplicationDetector? foregroundDetector = null,
        IRunningApplicationCatalog? runningApplications = null,
        TransformationBoundaryPreferences? boundaryPreferences = null,
        IPassiveMouseSourceFactory? passiveSourceFactory = null)
        : base(PageKey.Input)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _experimentalMode = experimentalMode;
        _profiles = profiles;
        _activityGuard = activityGuard;
        _foregroundDetector = foregroundDetector;
        _runningApplications = runningApplications;
        _boundaryPreferences =
            boundaryPreferences ?? TransformationBoundaryPreferences.CreateInMemory();
        _passive = new PassiveMonitoringCoordinator(passiveSourceFactory);

        StartPassiveMonitoringCommand = new AsyncRelayCommand(
            () => StartPassiveMonitoringAsync(),
            () => !IsBusy && CanStartPassiveMonitoring);
        StopPassiveMonitoringCommand = new AsyncRelayCommand(
            () => StopPassiveMonitoringAsync(),
            () => !IsBusy && CanStopPassiveMonitoring);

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
        OpenSettingsCommand = new RelayCommand(
            () => RequestNavigation(PageKey.Settings));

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
            "altering mouse behavior. The read-only source runs only while " +
            "you start it in the passive monitoring card below.");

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

        _coordinator.Changed += OnCoordinatorChanged;
        _wasTransforming = _coordinator.IsTransforming;
        _wasExperimentalEnabled = _experimentalMode?.Current.Enabled ?? false;

        RefreshRecentBoundaries();
        RefreshRunningApplications();
        RefreshInputModeStatus();
    }

    public AsyncRelayCommand StartTransformationCommand { get; }

    public AsyncRelayCommand StopTransformationCommand { get; }

    public AsyncRelayCommand PanicTransformationCommand { get; }

    public AsyncRelayCommand ResumeTransformationCommand { get; }

    public AsyncRelayCommand LoadApprovedProfileCommand { get; }

    // ---- Passive monitoring (item 4): read-only platform source ----

    public AsyncRelayCommand StartPassiveMonitoringCommand { get; }

    public AsyncRelayCommand StopPassiveMonitoringCommand { get; }

    public bool IsPassiveMonitoringAvailable => _passive.IsAvailable;

    public string PassivePlatformDetail => _passive.PlatformDetail;

    public string PassiveNotice =>
        "Read-only monitoring: movement is observed and passed through " +
        "untouched. It uses no Experimental Mode, application boundary or " +
        "transformation, and nothing is written to the database.";

    public bool IsPassiveMonitoring => _passive.IsMonitoring;

    public bool CanStartPassiveMonitoring =>
        _passive.IsAvailable &&
        !_passive.IsMonitoring &&
        !IsTransforming &&
        !_coordinator.FeedbackCapture.IsCalibrating;

    public bool CanStopPassiveMonitoring => _passive.IsMonitoring;

    public string PassiveStatusText => IsPassiveMonitoring
        ? $"Monitoring - {_passive.SampleCountText}"
        : "Not monitoring";

    public string PassiveSampleCountText => _passive.SampleCountText;

    public string PassiveTelemetryText => _passive.TelemetryText;

    public string PassiveErrorMessage => _passive.LastError ?? string.Empty;

    public bool HasPassiveErrorMessage =>
        !string.IsNullOrWhiteSpace(_passive.LastError);

    public async Task StartPassiveMonitoringAsync()
    {
        if (_passive.IsMonitoring)
        {
            return;
        }

        if (!CanStartPassiveMonitoring)
        {
            RefreshPassiveMonitoringState();
            return;
        }

        await _passive.StartAsync();
        RefreshPassiveMonitoringState();
        RefreshInputModeStatus();
    }

    public async Task StopPassiveMonitoringAsync()
    {
        if (!_passive.IsMonitoring)
        {
            return;
        }

        await _passive.StopAsync();
        RefreshPassiveMonitoringState();
        RefreshInputModeStatus();
    }

    /// <summary>
    /// Re-reads the passive session state. Like the transformation counters,
    /// the view polls this on a timer while the page is open.
    /// </summary>
    public void RefreshPassiveMonitoringState()
    {
        OnPropertyChanged(nameof(IsPassiveMonitoring));
        OnPropertyChanged(nameof(CanStartPassiveMonitoring));
        OnPropertyChanged(nameof(CanStopPassiveMonitoring));
        OnPropertyChanged(nameof(PassiveStatusText));
        OnPropertyChanged(nameof(PassiveSampleCountText));
        OnPropertyChanged(nameof(PassiveTelemetryText));
        OnPropertyChanged(nameof(PassiveErrorMessage));
        OnPropertyChanged(nameof(HasPassiveErrorMessage));
        OnPropertyChanged(nameof(IsPassiveMonitoringAvailable));
        OnPropertyChanged(nameof(PassivePlatformDetail));
        StartPassiveMonitoringCommand.RaiseCanExecuteChanged();
        StopPassiveMonitoringCommand.RaiseCanExecuteChanged();
    }

    public RelayCommand OpenLabCommand { get; }

    public RelayCommand OpenSettingsCommand { get; }

    public RelayCommand UseCurrentWindowCommand { get; }

    public RelayCommand RefreshRunningApplicationsCommand { get; }

    public IReadOnlyList<InputModeInfo> InputModes { get; }

    /// <summary>A mode card asked the page to scroll to the transformation controls.</summary>
    public event EventHandler? TransformationControlsRequested;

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
    /// Why the last start attempt was refused. It sits in the Input
    /// transformation card, next to the button that asked for it.
    /// </summary>
    public string TransformationErrorMessage => _transformationErrorMessage;

    public bool HasTransformationErrorMessage =>
        _transformationErrorMessage.Length > 0;

    // ---- Experimental Mode gate ----

    public bool IsExperimentalModeEnabled =>
        _experimentalMode?.Current.Enabled ?? false;

    public bool ShowsExperimentalGate => !IsExperimentalModeEnabled;

    public string ExperimentalGateMessage =>
        "Experimental Mode is off. Turn it on in Settings before using input transformation.";

    // ---- Transformation state from the shared coordinator ----

    public bool IsTransformationAvailable => _coordinator.IsAvailable;

    public string TransformationPlatformDetail => _coordinator.PlatformDetail;

    public string TransformationRequirementText =>
        "Experimental Mode must be on, the boundary is required, and the " +
        "gains must not both be 1.0. On Windows the hook only runs while the " +
        "named process is in front. On Linux every application is " +
        "transformed, and the boundary only narrows which window gets the " +
        "gains when the compositor reports the front window.";

    public bool IsTransforming => _coordinator.IsTransforming;

    public string TransformationModeText => _coordinator.TransformationModeText;

    public bool IsBoundaryMatchedNow => _coordinator.IsBoundaryMatchedNow;

    public string BoundaryMatchText => _coordinator.BoundaryMatchText;

    public bool IsPanicBypassed => _coordinator.IsPanicBypassed;

    public string PanicStateText => _coordinator.PanicStateText;

    public string PanicHotkeyText => _coordinator.PanicHotkeyText;

    public string TransformedEventsText => _coordinator.TransformedEventsText;

    public bool CanPanicTransformation => _coordinator.CanPanicTransformation;

    public bool CanResumeTransformation => _coordinator.CanResumeTransformation;

    public string TransformationBlockedReason => IsPassiveMonitoring
        ? "Passive monitoring is running. Stop it before starting input transformation."
        : _coordinator.TransformationBlockedReason;

    public bool HasTransformationBlockedReason =>
        IsPassiveMonitoring || _coordinator.HasTransformationBlockedReason;

    public string TransformationCountersText => _coordinator.TransformationCountersText;

    public bool HasActiveCapture => _coordinator.HasActiveCapture;

    public string CaptureStatusText => "Summary capture is on for this run";

    public string RunSummaryErrorMessage => _coordinator.RunSummaryErrorMessage;

    public bool HasRunSummaryErrorMessage => _coordinator.HasRunSummaryErrorMessage;

    /// <summary>
    /// A running study session or game feedback calibration owns the host, so
    /// the button is disabled and the reason is shown beside it.
    /// </summary>
    public bool CanStartTransformation =>
        !IsTransforming &&
        !IsPassiveMonitoring &&
        _coordinator.HasTransformationService &&
        !string.IsNullOrWhiteSpace(TransformationBoundary) &&
        !HasTransformationBlockedReason &&
        !_coordinator.FeedbackCapture.IsCalibrating &&
        (!NeedsExtremeGainConfirmation || AllowExtremeGains);

    public string TransformationStatusText => IsTransforming
        ? IsBoundaryMatchedNow
            ? $"Transforming — {TransformationCountersText}"
            : $"Armed — waiting for '{_coordinator.ApplicationBoundary}'. " +
              $"{TransformationCountersText}"
        : "Not running";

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
    /// before the hook starts.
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

    public string GainNoticeText =>
        IsSimpleGainMode ? DescribeGains().Notice : string.Empty;

    public bool HasGainNotice => GainNoticeText.Length > 0;

    public bool NeedsExtremeGainConfirmation =>
        IsSimpleGainMode && DescribeGains().NeedsConfirmation;

    public IReadOnlyList<GainModeOption> GainModeOptions { get; } =
    [
        new(InputGainMode.Simple, "Simple: X/Y (one gain per axis)"),
        new(InputGainMode.EightSector,
            "8-Sector: one gain per direction, blended by angle")
    ];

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
    /// model, so the user does not retype eight numbers. Only an approved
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
                    "route to this page.");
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

    /// <summary>
    /// Opt-in for the next run only. It is off at every launch and is not
    /// saved anywhere.
    /// </summary>
    public bool SaveRunSummary
    {
        get => _saveRunSummary;
        set => SetProperty(ref _saveRunSummary, value);
    }

    public bool CanChangeRunSummaryOptIn => !IsTransforming;

    public string RunSummaryHelpText =>
        "A summary holds aggregate counts and coarse direction and size " +
        "buckets for movement that was transformed. It holds no raw movement, " +
        "cursor position, per-event times, window titles, keystrokes or game " +
        "outcomes. It is never used for analysis or profile changes.";

    // ---- Input Operating Modes ----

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
                UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                // A broken settings file must not crash the page. It stays
                // disabled and the failure is reported.
                settingsError = exception.Message;
            }
        }

        await _coordinator.EnsureRecoveredAsync(cancellationToken);
        await LoadApprovedProfileListAsync(cancellationToken);

        if (settingsError is not null)
        {
            ErrorMessage = settingsError;
        }

        _wasExperimentalEnabled = IsExperimentalModeEnabled;
        RefreshInputModeStatus();
        RefreshRunningApplications();
        MarkLoaded();
        RaiseTransformationCanExecute();
    }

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

    public void RefreshInputModeStatus()
    {
        var activity = _activityGuard?.Read();
        var studyOwner = activity is { Activity: HostInputActivity.StudySession }
            ? activity.OwnerId
            : null;
        var isStudy = studyOwner is not null;

        SetModeStatus(
            InputOperatingMode.PassiveMonitoring,
            IsPassiveMonitoring
                ? "Recording (read-only)"
                : isStudy
                    ? "Recording"
                    : _passive.IsAvailable
                        ? "Ready"
                        : "Not available on this host",
            IsPassiveMonitoring
                ? $"Passive monitoring is running: {_passive.SampleCountText}. " +
                  "Movement is passed through untouched."
                : isStudy
                    ? $"The Lab session '{studyOwner}' is recording observations."
                    : _passive.IsAvailable
                        ? "Start passive monitoring in the card below."
                        : _passive.PlatformDetail);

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

        var boundary = _coordinator.ApplicationBoundary;

        if (IsTransforming)
        {
            var matched = _coordinator.IsBoundaryMatchedNow;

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

    // ---- Boundary picker ----

    public ObservableCollection<BoundarySuggestion> RecentBoundaries { get; } = [];

    public bool HasRecentBoundaries => RecentBoundaries.Count > 0;

    public ObservableCollection<BoundarySuggestion> FilteredRunningApplications { get; } = [];

    public bool HasRunningApplicationCatalog => _runningApplications is not null;

    public bool HasRunningApplicationMatches => FilteredRunningApplications.Count > 0;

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

    public bool HasBoundaryDetectionMessage => _boundaryDetectionMessage.Length > 0;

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

    // ---- Transformation lifecycle ----

    public async Task StartTransformationAsync(
        CancellationToken cancellationToken = default)
    {
        if (!_coordinator.HasTransformationService)
        {
            ReportTransformationFailure(
                "Input transformation is not configured in this build.");
            return;
        }

        _coordinator.ClearRunSummaryFailure();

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

        var outcome = new TransformationStartOutcome(
            false,
            "Input transformation could not start.");

        await RunSafeAsync(async () =>
        {
            outcome = await _coordinator.StartAsync(
                request,
                SaveRunSummary,
                cancellationToken);
        });

        if (HasError)
        {
            OnTransformationChanged();
            return;
        }

        if (!outcome.Started)
        {
            ReportTransformationFailure(outcome.ErrorMessage);
            OnTransformationChanged();
            return;
        }

        ClearTransformationFailure();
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
    }

    /// <summary>
    /// Stops the session and unhooks the adapter. <paramref name="status"/> is
    /// the explicit run lifecycle for an opted-in summary.
    /// </summary>
    public async Task StopTransformationAsync(
        TransformationRunStatus status = TransformationRunStatus.Completed)
    {
        // A stop ends the run, so an old refusal no longer applies.
        ClearTransformationFailure();

        var message = await _coordinator.StopAsync(status);

        if (message is not null)
        {
            StatusMessage = message;
        }

        OnTransformationChanged();
    }

    /// <summary>Instant restore. Nothing is unhooked.</summary>
    public Task PanicTransformationAsync()
    {
        if (!_coordinator.Panic())
        {
            return Task.CompletedTask;
        }

        StatusMessage =
            "Instant restore: movement now passes through at 1.0x in every " +
            "direction. Resume gains applies the gains again.";
        OnTransformationChanged();

        return Task.CompletedTask;
    }

    public Task ResumeTransformationAsync()
    {
        if (!_coordinator.Resume())
        {
            return Task.CompletedTask;
        }

        StatusMessage = "Instant restore is off; the gains apply again.";
        OnTransformationChanged();

        return Task.CompletedTask;
    }

    /// <summary>
    /// Re-reads the host activity and the live counters. The view calls this
    /// on a timer while the page is open.
    /// </summary>
    public void RefreshTransformationState()
    {
        RefreshPassiveMonitoringState();
        RefreshInputModeStatus();
        _coordinator.Refresh();
        OnTransformationChanged();
    }

    protected override void OnBusyChanged()
    {
        RaiseTransformationCanExecute();
    }

    private void OnCoordinatorChanged(object? sender, EventArgs e)
    {
        OnTransformationChanged();
    }

    private void OnTransformationChanged()
    {
        var transforming = _coordinator.IsTransforming;

        if (_wasTransforming && !transforming)
        {
            // A per-run opt-in does not carry into the next run.
            SaveRunSummary = false;
        }

        _wasTransforming = transforming;

        var experimentalEnabled = IsExperimentalModeEnabled;

        if (!_wasExperimentalEnabled && experimentalEnabled &&
            _transformationErrorMessage.Contains(
                "Experimental",
                StringComparison.OrdinalIgnoreCase))
        {
            // Turning Experimental Mode on answers the refusal that named it.
            ClearTransformationFailure();
        }

        _wasExperimentalEnabled = experimentalEnabled;

        RefreshInputModeStatus();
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
        OnPropertyChanged(nameof(RunSummaryErrorMessage));
        OnPropertyChanged(nameof(HasRunSummaryErrorMessage));
        RaiseTransformationCanExecute();
    }

    private void RaiseTransformationCanExecute()
    {
        OnPropertyChanged(nameof(CanStartTransformation));
        OnPropertyChanged(nameof(CanStartPassiveMonitoring));
        OnPropertyChanged(nameof(CanStopPassiveMonitoring));
        OnPropertyChanged(nameof(CanPanicTransformation));
        OnPropertyChanged(nameof(CanResumeTransformation));
        OnPropertyChanged(nameof(IsTransformationAvailable));
        OnPropertyChanged(nameof(TransformationPlatformDetail));
        OnPropertyChanged(nameof(IsExperimentalModeEnabled));
        OnPropertyChanged(nameof(ShowsExperimentalGate));
        StartTransformationCommand.RaiseCanExecuteChanged();
        StopTransformationCommand.RaiseCanExecuteChanged();
        PanicTransformationCommand.RaiseCanExecuteChanged();
        ResumeTransformationCommand.RaiseCanExecuteChanged();
    }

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

    /// <summary>Shows why an action performed here could not complete.</summary>
    public void ReportActionFailure(string message)
    {
        StatusMessage = string.Empty;
        ErrorMessage = message;
    }

    private void OnGainTextChanged()
    {
        // A corrected gain makes the old refusal stale.
        ClearTransformationFailure();
        OnPropertyChanged(nameof(GainNoticeText));
        OnPropertyChanged(nameof(HasGainNotice));
        OnPropertyChanged(nameof(NeedsExtremeGainConfirmation));
        RaiseTransformationCanExecute();
    }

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
}
