using System.Collections.ObjectModel;
using System.Globalization;
using UAM.Application;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;
using UAM.GameFeedback;
using UAM.Input;

namespace UAM.Desktop.ViewModels;

/// <summary>One saved calibration profile as shown in the Game Feedback list.</summary>
public sealed class GameFeedbackProfileRow
{
    public GameFeedbackProfileRow(GameFeedbackProfile profile)
    {
        Profile = profile;
    }

    public GameFeedbackProfile Profile { get; }

    public string Id => Profile.Id;

    public string Label => $"{Profile.GameId} · profile v{Profile.ProfileVersion} · " +
        $"{StatusText}";

    public string StatusText => Profile.IsValidated
        ? $"Validated ({FormatPercent(Profile.ValidationPrecision)} precision / " +
          $"{FormatPercent(Profile.ValidationRecall)} recall, " +
          $"{Profile.ValidationTriggerPulls} labelled trigger pulls)"
        : Profile.Status == GameFeedbackProfileStatus.Disabled
            ? "Disabled"
            : $"Not validated ({FormatPercent(Profile.ValidationPrecision)} precision / " +
              $"{FormatPercent(Profile.ValidationRecall)} recall, " +
              $"{Profile.ValidationTriggerPulls} labelled trigger pulls)";

    private static string FormatPercent(double value) =>
        (value * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
}

/// <summary>
/// The experimental Game Feedback page: calibration, saved calibration
/// profiles and the per-run capture opt-in. It pairs physical trigger pulls
/// with an in-memory audio detector and stores aggregate counts only. It never
/// stores raw audio, reads game memory, injects into a game, captures the
/// screen or uses the network. The result is an inferred proxy, not game
/// telemetry, and it never feeds analysis or profile approval.
/// </summary>
public sealed class GameFeedbackViewModel : PageViewModelBase
{
    private readonly TransformationCoordinator _coordinator;
    private readonly GameFeedbackCaptureSettings _settings;
    private readonly IGameFeedbackService? _gameFeedback;
    private readonly IGameFeedbackModule? _gameFeedbackModule;
    private readonly IExperimentalModeService? _experimentalMode;
    private readonly IForegroundApplicationDetector? _foregroundDetector;
    private readonly HashSet<string> _confirmedDetectionKeys =
        new(StringComparer.Ordinal);
    private string _gameDetectionMessage = string.Empty;

    private bool _isGameFeedbackCalibrating;
    private GameFeedbackCalibrationSession? _gameFeedbackCalibration;
    private IGameFeedbackAudioSource? _gameFeedbackCalibrationSource;
    private IPhysicalTriggerSource? _gameFeedbackCalibrationTrigger;
    private GameFeedbackAudioSourceInfo? _gameFeedbackCalibrationInfo;
    private GameFeedbackProfileRow? _selectedGameFeedbackProfile;

    public GameFeedbackViewModel(
        TransformationCoordinator coordinator,
        IExperimentalModeService? experimentalMode = null,
        IForegroundApplicationDetector? foregroundDetector = null)
        : base(PageKey.GameFeedback)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _settings = _coordinator.FeedbackCapture;
        _gameFeedback = _coordinator.GameFeedbackService;
        _gameFeedbackModule = _coordinator.GameFeedbackModule;
        _experimentalMode = experimentalMode;
        _foregroundDetector = foregroundDetector;

        DetectGameCommand = new RelayCommand(DetectGame);
        ConfirmDetectedGameCommand = new RelayCommand(
            ConfirmDetectedGame,
            () => IsGameDetectionConfirmationPending &&
                  !string.IsNullOrWhiteSpace(_settings.GameId) &&
                  !string.IsNullOrWhiteSpace(_settings.ProcessName));
        StartGameFeedbackCalibrationCommand = new AsyncRelayCommand(
            () => StartGameFeedbackCalibrationAsync(),
            () => CanStartGameFeedbackCalibration);
        StopGameFeedbackCalibrationCommand = new AsyncRelayCommand(
            () => StopGameFeedbackCalibrationAsync(),
            () => IsGameFeedbackCalibrating);
        LabelGameFeedbackHitPullsCommand = new AsyncRelayCommand(
            () => LabelGameFeedbackPullsAsync(GameFeedbackSampleLabel.Hitmarker),
            () => IsGameFeedbackCalibrating && _gameFeedbackCalibration is not null);
        LabelGameFeedbackMissPullsCommand = new AsyncRelayCommand(
            () => LabelGameFeedbackPullsAsync(GameFeedbackSampleLabel.Confuser),
            () => IsGameFeedbackCalibrating && _gameFeedbackCalibration is not null);
        DeleteGameFeedbackProfileCommand = new AsyncRelayCommand(
            () => DeleteGameFeedbackProfileAsync(),
            () => !_coordinator.IsTransforming && !IsGameFeedbackCalibrating &&
                  SelectedGameFeedbackProfile is not null);
        OpenSettingsCommand = new RelayCommand(
            () => RequestNavigation(PageKey.Settings));

        _coordinator.Changed += OnCoordinatorChanged;
        _coordinator.PropertyChanged += OnCoordinatorPropertyChanged;
    }

    public RelayCommand DetectGameCommand { get; }

    public RelayCommand ConfirmDetectedGameCommand { get; }

    public AsyncRelayCommand StartGameFeedbackCalibrationCommand { get; }

    public AsyncRelayCommand StopGameFeedbackCalibrationCommand { get; }

    public AsyncRelayCommand LabelGameFeedbackHitPullsCommand { get; }

    public AsyncRelayCommand LabelGameFeedbackMissPullsCommand { get; }

    public AsyncRelayCommand DeleteGameFeedbackProfileCommand { get; }

    public RelayCommand OpenSettingsCommand { get; }

    public ObservableCollection<GameFeedbackProfileRow> GameFeedbackProfiles { get; } = [];

    public bool IsGameFeedbackModuleSupported =>
        _gameFeedbackModule?.IsSupported == true;

    // ---- Experimental Mode gate ----

    public bool IsExperimentalModeEnabled =>
        _experimentalMode?.Current.Enabled ?? false;

    public bool ShowsExperimentalGate => !IsExperimentalModeEnabled;

    public string ExperimentalGateMessage =>
        "Experimental Mode is off. Turn it on in Settings before using game feedback.";

    public string GameFeedbackSourceText
    {
        get
        {
            if (_gameFeedbackModule is null)
            {
                return "Game feedback audio capture is not configured in this build.";
            }

            var request = _settings.BuildRequest();
            var info = _gameFeedbackModule.GetSourceInfo(request);

            if (!info.IsAvailable)
            {
                return info.UnavailableReason;
            }

            return request.Kind == GameFeedbackAudioSourceKind.PerProcess
                ? $"Audio source: {info.Description}. This is per-process capture."
                : $"Audio source: {info.Description}. This is system-wide audio and includes other sounds on that output.";
        }
    }

    /// <summary>
    /// Global opt-in for the experimental feature. It is off at every launch
    /// and is not saved anywhere.
    /// </summary>
    public bool GameFeedbackEnabled
    {
        get => _settings.Enabled;
        set
        {
            if (_settings.Enabled == value)
            {
                return;
            }

            _settings.Enabled = value;

            if (!value)
            {
                CaptureGameFeedbackForRun = false;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(GameFeedbackSourceText));
            RaiseGameFeedbackCanExecute();
            _coordinator.NotifyStateChanged();
        }
    }

    public bool CanChangeGameFeedbackOptIn =>
        !_coordinator.IsTransforming && !IsGameFeedbackCalibrating;

    // ---- Automatic game detection ----

    public bool CanDetectGame => _foregroundDetector is not null;

    public string GameDetectionHint => _foregroundDetector?.Description ??
        "Foreground application detection is not configured in this build; " +
        "enter the game id and process name by hand.";

    public string GameDetectionMessage
    {
        get => _gameDetectionMessage;
        private set
        {
            if (SetProperty(ref _gameDetectionMessage, value))
            {
                OnPropertyChanged(nameof(HasGameDetectionMessage));
            }
        }
    }

    public bool HasGameDetectionMessage => _gameDetectionMessage.Length > 0;

    public bool IsGameDetectionConfirmationPending =>
        _settings.IsDetectionPendingConfirmation;

    /// <summary>
    /// Reads the foreground application and fills the game id and process name
    /// with a guess. The guess stays unconfirmed until the user accepts or
    /// corrects it, so a wrong guess never starts the first calibration
    /// session on its own.
    /// </summary>
    public void DetectGame()
    {
        var result = GameDetectionService.Detect(_foregroundDetector);

        if (!result.Found || result.Application is not { } application ||
            result.SuggestedGameId is not { } suggested)
        {
            GameDetectionMessage = result.FailureReason ??
                "No foreground application was reported. Open the game, then " +
                "try again, or enter the values by hand.";
            return;
        }

        var process = !string.IsNullOrWhiteSpace(application.ProcessName)
            ? application.ProcessName!.Trim()
            : application.AppId?.Trim() ?? string.Empty;

        _settings.DetectedApplication = application.Summary;
        _settings.DetectedGameId = suggested;
        _settings.IsDetectionPendingConfirmation = true;

        GameFeedbackGameId = suggested;
        GameFeedbackProcessName = process;
        RefreshDetectionConfirmation();
        OnPropertyChanged(nameof(DetectedApplicationText));
        OnPropertyChanged(nameof(IsGameDetectionConfirmationPending));

        GameDetectionMessage = result.IsKnownGame
            ? $"Detected {application.Summary}. Suggested game id '{suggested}' " +
              $"and process name '{process}'. Check or correct the values, then " +
              "confirm them before the first calibration session."
            : $"Detected {application.Summary}, which is not in the known game " +
              $"table, so '{suggested}' is a guess derived from its name. " +
              "Check or correct the values, then confirm them before the first " +
              "calibration session.";

        ConfirmDetectedGameCommand.RaiseCanExecuteChanged();
        RaiseGameFeedbackCanExecute();
    }

    /// <summary>
    /// Accepts the currently shown game id and process name for the detected
    /// foreground application. The confirmation is kept for this run only.
    /// </summary>
    public void ConfirmDetectedGame()
    {
        var gameId = _settings.GameId.Trim();
        var process = _settings.ProcessName.Trim();

        if (gameId.Length == 0 || process.Length == 0)
        {
            GameDetectionMessage =
                "Enter both a game id and a game process name before confirming " +
                "the detected game.";
            return;
        }

        _confirmedDetectionKeys.Add(DetectionKey(gameId, process));
        _settings.IsDetectionPendingConfirmation = false;
        GameDetectionMessage =
            $"Confirmed game id '{gameId}' with process name '{process}'. " +
            $"Foreground detection recorded: {_settings.DetectedApplication ?? "none"}. " +
            "It will not ask again for this game in this run.";

        OnPropertyChanged(nameof(IsGameDetectionConfirmationPending));
        ConfirmDetectedGameCommand.RaiseCanExecuteChanged();
        RaiseGameFeedbackCanExecute();
    }

    public string DetectedApplicationText => _settings.DetectedApplication is { } application
        ? $"Last detected foreground application: {application}"
            + (_settings.DetectedGameId is { Length: > 0 } guess
                ? $" (suggested game id: {guess})"
                : string.Empty)
        : "No foreground game has been detected yet.";

    private static string DetectionKey(string gameId, string processName) =>
        gameId.Trim().ToLowerInvariant() + "\u001f" +
        processName.Trim().ToLowerInvariant();

    /// <summary>
    /// After detection, changing the game id or process name puts the guess
    /// back into the "needs confirmation" state unless the exact pair was
    /// already confirmed in this run.
    /// </summary>
    private void RefreshDetectionConfirmation()
    {
        if (_settings.DetectedApplication is null)
        {
            return;
        }

        var confirmed = _confirmedDetectionKeys.Contains(
            DetectionKey(_settings.GameId, _settings.ProcessName));

        if (_settings.IsDetectionPendingConfirmation == confirmed)
        {
            _settings.IsDetectionPendingConfirmation = !confirmed;
            OnPropertyChanged(nameof(IsGameDetectionConfirmationPending));
            ConfirmDetectedGameCommand.RaiseCanExecuteChanged();
        }
    }

    public string GameFeedbackGameId
    {
        get => _settings.GameId;
        set
        {
            if (string.Equals(_settings.GameId, value, StringComparison.Ordinal))
            {
                return;
            }

            _settings.GameId = value ?? string.Empty;
            OnPropertyChanged();
            RefreshDetectionConfirmation();
            RaiseGameFeedbackCanExecute();
        }
    }

    /// <summary>
    /// Game process name for per-process capture. Empty selects the
    /// system-wide fallback, which needs the system audio warning accepted.
    /// </summary>
    public string GameFeedbackProcessName
    {
        get => _settings.ProcessName;
        set
        {
            if (string.Equals(_settings.ProcessName, value, StringComparison.Ordinal))
            {
                return;
            }

            _settings.ProcessName = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(GameFeedbackSourceText));
            RefreshDetectionConfirmation();
            RaiseGameFeedbackCanExecute();
        }
    }

    public string GameFeedbackSourceHint
    {
        get => _settings.SourceHint;
        set
        {
            if (string.Equals(_settings.SourceHint, value, StringComparison.Ordinal))
            {
                return;
            }

            _settings.SourceHint = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(GameFeedbackSourceText));
        }
    }

    public bool GameFeedbackSystemAudioAcknowledged
    {
        get => _settings.SystemAudioAcknowledged;
        set
        {
            if (_settings.SystemAudioAcknowledged == value)
            {
                return;
            }

            _settings.SystemAudioAcknowledged = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(GameFeedbackSourceText));
            RaiseGameFeedbackCanExecute();
            _coordinator.NotifyStateChanged();
        }
    }

    public bool IsGameFeedbackCalibrating
    {
        get => _isGameFeedbackCalibrating;
        private set
        {
            if (SetProperty(ref _isGameFeedbackCalibrating, value))
            {
                _settings.IsCalibrating = value;
                OnPropertyChanged(nameof(CanChangeGameFeedbackOptIn));
                RaiseGameFeedbackCanExecute();
                _coordinator.NotifyStateChanged();
            }
        }
    }

    public bool CanStartGameFeedbackCalibration =>
        _settings.Enabled &&
        IsGameFeedbackModuleSupported &&
        !_coordinator.IsTransforming &&
        !IsGameFeedbackCalibrating &&
        !_settings.IsDetectionPendingConfirmation &&
        !string.IsNullOrWhiteSpace(_settings.GameId) &&
        _gameFeedbackModule?.GetSourceInfo(_settings.BuildRequest())
            .IsAvailable == true &&
        _gameFeedbackModule?.CreateTriggerSource() is not null;

    public string GameFeedbackCalibrationCountsText => _gameFeedbackCalibration is { } session
        ? $"Labelled trigger pulls: {session.PositivePullCount} hitmarker, " +
          $"{session.NegativePullCount} non-hitmarker; waiting for a label: " +
          $"{session.PendingPullCount}. The gate needs at least " +
          $"{GameFeedbackFormat.MinimumValidationTriggerPulls} labelled trigger pulls, " +
          "95% precision and 80% recall."
        : $"The gate needs at least " +
          $"{GameFeedbackFormat.MinimumValidationTriggerPulls} labelled trigger pulls, " +
          "95% precision and 80% recall.";

    public GameFeedbackProfileRow? SelectedGameFeedbackProfile
    {
        get => _selectedGameFeedbackProfile;
        set
        {
            if (SetProperty(ref _selectedGameFeedbackProfile, value))
            {
                _settings.SelectedProfile = value?.Profile;
                OnPropertyChanged(nameof(SelectedGameFeedbackProfileStatusText));
                OnPropertyChanged(nameof(CanCaptureGameFeedbackForRun));
                RaiseGameFeedbackCanExecute();
                _coordinator.NotifyStateChanged();
            }
        }
    }

    public string SelectedGameFeedbackProfileStatusText =>
        _selectedGameFeedbackProfile?.StatusText ??
        "No calibration profile is selected.";

    /// <summary>
    /// Per-run opt-in. Unchecked at every launch, disabled while a run is
    /// active and reset when the run ends.
    /// </summary>
    public bool CaptureGameFeedbackForRun
    {
        get => _settings.CaptureForRun;
        set
        {
            if (_settings.CaptureForRun == value)
            {
                return;
            }

            _settings.CaptureForRun = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanCaptureGameFeedbackForRun));
        }
    }

    public bool CanCaptureGameFeedbackForRun =>
        _coordinator.CanCaptureFeedbackForRun;

    public bool HasActiveGameFeedbackCapture =>
        _coordinator.HasActiveGameFeedbackCapture;

    public string GameFeedbackCaptureStatusText =>
        _coordinator.GameFeedbackCaptureStatusText;

    public string GameFeedbackStatusMessage =>
        _coordinator.GameFeedbackStatusMessage;

    public bool HasGameFeedbackStatusMessage =>
        _coordinator.HasGameFeedbackStatusMessage;

    public string GameFeedbackErrorMessage =>
        _coordinator.GameFeedbackErrorMessage;

    public bool HasGameFeedbackErrorMessage =>
        _coordinator.HasGameFeedbackErrorMessage;

    public override Task OnActivatedAsync(CancellationToken cancellationToken = default)
    {
        return RefreshAsync(cancellationToken);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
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
                // A corrupt settings file keeps the feature off and is
                // reported here instead of crashing the page.
                ErrorMessage = exception.Message;
            }
        }

        await LoadGameFeedbackProfilesAsync(cancellationToken);
        MarkLoaded();
        RaiseGameFeedbackCanExecute();
    }

    private async Task LoadGameFeedbackProfilesAsync(
        CancellationToken cancellationToken)
    {
        if (_gameFeedback is null)
        {
            return;
        }

        try
        {
            var profiles = await _gameFeedback.GetProfilesAsync(cancellationToken);
            var selectedId = _selectedGameFeedbackProfile?.Id;

            GameFeedbackProfiles.Clear();

            foreach (var profile in profiles)
            {
                GameFeedbackProfiles.Add(new GameFeedbackProfileRow(profile));
            }

            SelectedGameFeedbackProfile = selectedId is null
                ? GameFeedbackProfiles.FirstOrDefault(x => x.Profile.IsValidated) ??
                  GameFeedbackProfiles.FirstOrDefault()
                : GameFeedbackProfiles.FirstOrDefault(x => x.Id == selectedId) ??
                  GameFeedbackProfiles.FirstOrDefault();

            OnPropertyChanged(nameof(SelectedGameFeedbackProfileStatusText));
            OnPropertyChanged(nameof(CanCaptureGameFeedbackForRun));
            RaiseGameFeedbackCanExecute();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ReportGameFeedbackFailure(
                "Stored game feedback profiles could not be read: " +
                exception.Message);
        }
    }

    private async Task StartGameFeedbackCalibrationAsync()
    {
        _coordinator.ClearGameFeedbackFailure();

        if (!CanStartGameFeedbackCalibration || _gameFeedbackModule is null)
        {
            if (_settings.IsDetectionPendingConfirmation)
            {
                ReportGameFeedbackFailure(
                    "The detected game id and process name are not confirmed " +
                    "yet. Check or correct them, then confirm the detected " +
                    "game before starting the first calibration session.");
            }
            else
            {
                ReportGameFeedbackFailure(
                    "Enter a game profile name, choose a game process name for " +
                    "per-process capture or accept the system audio warning, " +
                    "and make sure the feature is on before starting calibration.");
            }

            return;
        }

        var request = _settings.BuildRequest();
        var info = _gameFeedbackModule.GetSourceInfo(request);

        if (!info.IsAvailable)
        {
            ReportGameFeedbackFailure(info.UnavailableReason);
            return;
        }

        var trigger = _gameFeedbackModule.CreateTriggerSource();

        if (trigger is null)
        {
            ReportGameFeedbackFailure(
                "Physical trigger capture is not available on this host, so " +
                "trigger pulls cannot be labelled.");
            return;
        }

        IGameFeedbackAudioSource? source = null;

        try
        {
            source = _gameFeedbackModule.CreateAudioSource(request);
            var session = new GameFeedbackCalibrationSession();
            var activeSession = session;

            source.Failed += message =>
            {
                if (ReferenceEquals(_gameFeedbackCalibration, activeSession))
                {
                    NotifyGameFeedbackFailure(
                        "Audio sampling stopped: " + message);
                }
            };
            await source.StartAsync(
                frame => activeSession.ProcessAudioFrame(
                    frame.Span,
                    Environment.TickCount64));
            await trigger.StartAsync(pressed =>
            {
                var now = Environment.TickCount64;

                if (pressed)
                {
                    activeSession.RecordTriggerPress(now);
                }
                else
                {
                    activeSession.RecordTriggerRelease(now);
                }
            });

            _gameFeedbackCalibration = session;
            _gameFeedbackCalibrationSource = source;
            _gameFeedbackCalibrationTrigger = trigger;
            _gameFeedbackCalibrationInfo = info;
            IsGameFeedbackCalibrating = true;
            _coordinator.ReportGameFeedbackStatus(
                "Audio and trigger sampling are on. Fire in a safe practice " +
                "range, then label the recorded trigger pulls as hitmarkers " +
                "or non-hitmarkers. Audio feature vectors stay in memory only.");
            OnPropertyChanged(nameof(GameFeedbackCalibrationCountsText));
        }
        catch (Exception exception)
        {
            _gameFeedbackCalibration = null;
            _gameFeedbackCalibrationSource = null;
            _gameFeedbackCalibrationTrigger = null;
            _gameFeedbackCalibrationInfo = null;
            IsGameFeedbackCalibrating = false;

            await trigger.DisposeAsync();

            if (source is not null)
            {
                try
                {
                    await source.DisposeAsync();
                }
                catch (Exception)
                {
                }
            }

            ReportGameFeedbackFailure(
                "Audio or trigger sampling could not start: " +
                exception.Message);
        }

        RaiseGameFeedbackCanExecute();
    }

    private async Task StopGameFeedbackCalibrationAsync()
    {
        var source = _gameFeedbackCalibrationSource;
        var trigger = _gameFeedbackCalibrationTrigger;
        var info = _gameFeedbackCalibrationInfo;
        var session = _gameFeedbackCalibration;
        _gameFeedbackCalibrationSource = null;
        _gameFeedbackCalibrationTrigger = null;
        _gameFeedbackCalibrationInfo = null;
        _gameFeedbackCalibration = null;
        IsGameFeedbackCalibrating = false;

        if (trigger is not null)
        {
            await trigger.DisposeAsync();
        }

        if (source is not null)
        {
            try
            {
                await source.StopAsync();
            }
            catch (Exception)
            {
            }

            await source.DisposeAsync();
        }

        if (session is null || session.LabelledTriggerPulls == 0 ||
            string.IsNullOrWhiteSpace(_settings.GameId))
        {
            _coordinator.ReportGameFeedbackStatus(
                "Calibration stopped. No labelled trigger pulls were saved.");
            OnPropertyChanged(nameof(GameFeedbackCalibrationCountsText));
            RaiseGameFeedbackCanExecute();
            return;
        }

        try
        {
            var process = _settings.ProcessName.Trim();
            var gameId = _settings.GameId.Trim();
            var profile = session.BuildProfile(new GameFeedbackProfileRequest
            {
                GameId = gameId,
                Boundary = process.Length > 0 ? process : gameId,
                Platform = _gameFeedbackModule?.Platform ?? "unknown",
                AudioSourceKind = info?.Kind ??
                    GameFeedbackAudioSourceKind.SystemWide,
                SystemAudioAcknowledged = _settings.SystemAudioAcknowledged
            });

            if (_gameFeedback is null)
            {
                ReportGameFeedbackFailure(
                    "The calibration profile could not be saved in this build.");
                return;
            }

            _coordinator.ClearGameFeedbackFailure();
            await _gameFeedback.SaveProfileAsync(profile);
            await LoadGameFeedbackProfilesAsync(CancellationToken.None);
            SelectedGameFeedbackProfile = GameFeedbackProfiles
                .FirstOrDefault(x => x.Id == profile.Id) ??
                SelectedGameFeedbackProfile;

            _coordinator.ReportGameFeedbackStatus(profile.Status ==
                GameFeedbackProfileStatus.Validated
                ? "Calibration profile saved and validated. The per-run " +
                  "capture checkbox is now available for this game."
                : "Calibration profile saved but not validated. It needs at " +
                  "least 50 labelled trigger pulls with 95% precision and 80% " +
                  "recall before an inferred rate can be shown.");
        }
        catch (Exception exception)
        {
            ReportGameFeedbackFailure(
                "The calibration profile could not be saved: " +
                exception.Message);
        }

        OnPropertyChanged(nameof(GameFeedbackCalibrationCountsText));
        RaiseGameFeedbackCanExecute();
    }

    private Task LabelGameFeedbackPullsAsync(GameFeedbackSampleLabel label)
    {
        if (_gameFeedbackCalibration is not { } session)
        {
            return Task.CompletedTask;
        }

        var before = session.LabelledTriggerPulls;

        if (!session.LabelPending(label, Environment.TickCount64, out var error))
        {
            ReportGameFeedbackFailure(
                error ?? "No trigger pulls are waiting for a label.");
        }
        else
        {
            var labelled = session.LabelledTriggerPulls - before;
            _coordinator.ClearGameFeedbackFailure();
            _coordinator.ReportGameFeedbackStatus(
                label == GameFeedbackSampleLabel.Hitmarker
                    ? $"Labelled {labelled} recorded trigger " +
                      $"pull{(labelled == 1 ? string.Empty : "s")} as hitmarker pulls."
                    : $"Labelled {labelled} recorded trigger " +
                      $"pull{(labelled == 1 ? string.Empty : "s")} as non-hitmarker pulls.");
        }

        OnPropertyChanged(nameof(GameFeedbackCalibrationCountsText));
        return Task.CompletedTask;
    }

    private async Task DeleteGameFeedbackProfileAsync()
    {
        if (_gameFeedback is null || SelectedGameFeedbackProfile is not { } row)
        {
            return;
        }

        try
        {
            var deleted = await _gameFeedback.DeleteProfileAsync(row.Id);
            _coordinator.ReportGameFeedbackStatus(deleted
                ? "Deleted the calibration profile. Stored feedback runs keep " +
                  "their own profile snapshots."
                : "The calibration profile was already deleted.");
            _coordinator.ClearGameFeedbackFailure();
            await LoadGameFeedbackProfilesAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            ReportGameFeedbackFailure(
                "The calibration profile could not be deleted: " +
                exception.Message);
        }
    }

    private void ReportGameFeedbackFailure(string message)
    {
        _coordinator.ReportGameFeedbackFailure(message);
    }

    private void NotifyGameFeedbackFailure(string message)
    {
        var context = SynchronizationContext.Current;

        if (context is not null)
        {
            context.Post(_ => ReportGameFeedbackFailure(message), null);
        }
        else
        {
            ReportGameFeedbackFailure(message);
        }
    }

    private void RaiseGameFeedbackCanExecute()
    {
        OnPropertyChanged(nameof(CanChangeGameFeedbackOptIn));
        OnPropertyChanged(nameof(CanStartGameFeedbackCalibration));
        OnPropertyChanged(nameof(CanCaptureGameFeedbackForRun));
        OnPropertyChanged(nameof(HasActiveGameFeedbackCapture));
        OnPropertyChanged(nameof(GameFeedbackCaptureStatusText));
        OnPropertyChanged(nameof(IsExperimentalModeEnabled));
        OnPropertyChanged(nameof(ShowsExperimentalGate));
        OnPropertyChanged(nameof(DetectedApplicationText));
        OnPropertyChanged(nameof(IsGameDetectionConfirmationPending));
        ConfirmDetectedGameCommand.RaiseCanExecuteChanged();
        StartGameFeedbackCalibrationCommand.RaiseCanExecuteChanged();
        StopGameFeedbackCalibrationCommand.RaiseCanExecuteChanged();
        LabelGameFeedbackHitPullsCommand.RaiseCanExecuteChanged();
        LabelGameFeedbackMissPullsCommand.RaiseCanExecuteChanged();
        DeleteGameFeedbackProfileCommand.RaiseCanExecuteChanged();
    }

    private void OnCoordinatorChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CaptureGameFeedbackForRun));
        RaiseGameFeedbackCanExecute();
    }

    private void OnCoordinatorPropertyChanged(
        object? sender,
        System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TransformationCoordinator.GameFeedbackStatusMessage) or
            nameof(TransformationCoordinator.HasGameFeedbackStatusMessage) or
            nameof(TransformationCoordinator.GameFeedbackErrorMessage) or
            nameof(TransformationCoordinator.HasGameFeedbackErrorMessage))
        {
            OnPropertyChanged(e.PropertyName);
        }
    }
}
