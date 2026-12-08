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
public sealed record InputModeInfo
{
    public required string Title { get; init; }

    public required string ModeName { get; init; }

    public required string Description { get; init; }

    public required bool ModifiesInput { get; init; }

    public string ModificationText => ModifiesInput
        ? "Modifies input only when explicitly activated"
        : "Never modifies mouse behavior";
}

/// <summary>
/// Read-only view of the application configuration, a live check that the
/// local database can be opened, the experimental-mode opt-in, and the three
/// input operating modes. Counts come from the dashboard service, so the view
/// model never touches the database itself.
/// </summary>
public sealed class SettingsViewModel : PageViewModelBase
{
    private readonly UamApplicationOptions _options;
    private readonly IDashboardService _dashboardService;
    private readonly IExperimentalModeService? _experimentalMode;
    private readonly IDatabaseMaintenanceService? _maintenance;
    private readonly ExperimentalInputTransformationService? _transformation;
    private readonly IHostActivityGuard? _activityGuard;

    private DashboardSummary? _summary;
    private bool _acknowledgeAimlabsWarning;
    private string? _statusMessage;
    private IInputTransformationSession? _transformationSession;
    private string _transformationBoundary = string.Empty;
    private string _lastBlockedReason = string.Empty;
    private string? _transformationLeaseOwner;
    private string _horizontalGainText = "1.10";
    private string _verticalGainText = "1.10";

    public SettingsViewModel(
        UamApplicationOptions options,
        IDashboardService dashboardService,
        IExperimentalModeService? experimentalMode = null,
        IDatabaseMaintenanceService? maintenance = null,
        ExperimentalInputTransformationService? transformation = null,
        IHostActivityGuard? activityGuard = null)
        : base(PageKey.Settings)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _dashboardService = dashboardService
            ?? throw new ArgumentNullException(nameof(dashboardService));
        _experimentalMode = experimentalMode;
        _maintenance = maintenance;
        _transformation = transformation;
        _activityGuard = activityGuard;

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

    public IReadOnlyList<InputModeInfo> InputModes { get; } =
    [
        DescribeMode(
            "Passive monitoring",
            InputOperatingMode.PassiveMonitoring,
            "Recommended first step. Record movement telemetry without " +
            "altering mouse behavior. Collection can be enabled or disabled " +
            "by the user."),
        DescribeMode(
            "Controlled calibration",
            InputOperatingMode.ControlledCalibration,
            "Run dedicated UAM Lab exercises and compare physical mouse " +
            "movement with target movement. Produces controlled observations " +
            "without changing input."),
        DescribeMode(
            "Input transformation",
            InputOperatingMode.InputTransformation,
            "Optional sensitivity transformation. It is explicitly activated " +
            "by the user, limited to a named application boundary and only " +
            "run while Experimental Mode is on. Windows only; the panel below " +
            "reports whether this host can run it.")
    ];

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

        OnPropertyChanged(string.Empty);
        RaiseExperimentalCanExecute();
        RaiseTransformationCanExecute();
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

    // ---- Input transformation (Experimental Mode, Windows only) ----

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
        "Windows only. Experimental Mode must be on, the boundary is " +
        "required, and the gains must not both be 1.0. The hook only runs " +
        "while the named process is in the foreground.";

    /// <summary>The only process the transformation may run in.</summary>
    public string TransformationBoundary
    {
        get => _transformationBoundary;
        set
        {
            if (SetProperty(ref _transformationBoundary, value ?? string.Empty))
            {
                RaiseTransformationCanExecute();
            }
        }
    }

    public string HorizontalGainText
    {
        get => _horizontalGainText;
        set => SetProperty(ref _horizontalGainText, value ?? string.Empty);
    }

    public string VerticalGainText
    {
        get => _verticalGainText;
        set => SetProperty(ref _verticalGainText, value ?? string.Empty);
    }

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
        !HasTransformationBlockedReason;

    public string TransformationStatusText => IsTransforming
        ? $"Running — {TransformationCountersText}"
        : "Not running";

    public string TransformationCountersText => _transformationSession is { } session
        ? $"{session.TransformedEvents} movements replaced, " +
          $"{session.PassedThroughEvents} passed through"
        : string.Empty;

    /// <summary>
    /// Starts a transformation through the experimental gate. Every refusal
    /// (experimental mode off, no boundary, no adapter, bad gains) is reported
    /// on the page and nothing is started.
    /// </summary>
    public async Task StartTransformationAsync(
        CancellationToken cancellationToken = default)
    {
        if (_transformation is null)
        {
            ReportActionFailure(
                "Input transformation is not configured in this build.");
            return;
        }

        if (!TryParseGain(HorizontalGainText, out var horizontal) ||
            !TryParseGain(VerticalGainText, out var vertical))
        {
            ReportActionFailure(
                "Enter a gain between 0.1 and 10 for both axes.");
            return;
        }

        if (horizontal == 1.0 && vertical == 1.0)
        {
            ReportActionFailure(
                "Both gains are 1.0, so there is nothing to transform.");
            return;
        }

        if (TransformationBoundaryPolicy.NamesUamItself(TransformationBoundary))
        {
            ReportActionFailure(
                "The boundary may not name UAM's own process: the hook would " +
                "transform UAM's own pointer input and feed the study back " +
                "into itself.");
            return;
        }

        var request = new InputTransformationRequest
        {
            ApplicationBoundary = TransformationBoundary.Trim(),
            HorizontalGain = horizontal,
            VerticalGain = vertical,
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
                ReportActionFailure(reservation.Message);
                OnTransformationChanged();
                return;
            }

            _transformationLeaseOwner = request.ApplicationBoundary;
        }

        try
        {
            await RunSafeAsync(async () =>
            {
                _transformationSession = await _transformation.StartAsync(
                    request,
                    cancellationToken);

                StatusMessage =
                    $"Transforming '{request.ApplicationBoundary}' while it is " +
                    "the foreground application.";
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
        StartTransformationCommand.RaiseCanExecuteChanged();
        StopTransformationCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// Re-reads the host activity and the live counters. The counters move on
    /// the hook thread and a study session can start or end on another page, so
    /// the view calls this on a timer while the page is open. The reason is only
    /// announced when it changes, to keep the binding quiet.
    /// </summary>
    public void RefreshTransformationState()
    {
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
    }

    private void OnTransformationChanged()
    {
        _lastBlockedReason = TransformationBlockedReason;
        OnPropertyChanged(nameof(IsTransforming));
        OnPropertyChanged(nameof(TransformationStatusText));
        OnPropertyChanged(nameof(TransformationCountersText));
        OnPropertyChanged(nameof(TransformationBlockedReason));
        OnPropertyChanged(nameof(HasTransformationBlockedReason));
        RaiseTransformationCanExecute();
    }

    private static bool TryParseGain(string? text, out double gain)
    {
        gain = 0;

        return double.TryParse(
                   text,
                   System.Globalization.NumberStyles.Float,
                   System.Globalization.CultureInfo.InvariantCulture,
                   out gain) &&
               double.IsFinite(gain) &&
               gain is >= 0.1 and <= 10;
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
            Description = description + " " + evaluation.Detail,
            ModifiesInput = evaluation.ModifiesInput
        };
    }

    private static string Count(int? value)
    {
        return value is null ? "—" : UamFormat.Count(value.Value);
    }
}
