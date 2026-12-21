using System.Globalization;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Mvvm;
using UAM.GameFeedback;
using UAM.Input;

namespace UAM.Desktop.ViewModels;

/// <summary>Result of a start attempt from the shared coordinator.</summary>
public sealed record TransformationStartOutcome(bool Started, string ErrorMessage)
{
    public static TransformationStartOutcome Ok { get; } = new(true, string.Empty);
}

/// <summary>
/// The one owner of the optional input transformation session and its
/// lifecycle. The Input page drives start, stop, panic and resume through it;
/// the Game Feedback page shares its per-run capture settings; the app shell
/// reads <see cref="IsTransforming"/> and stops the session on quit. It also
/// keeps the private run summary and the per-run game feedback capture honest:
/// both are opt-in per run, never affect input, and are reset after each run.
/// </summary>
public sealed class TransformationCoordinator : ObservableObject
{
    private readonly ExperimentalInputTransformationService? _transformation;
    private readonly IHostActivityGuard? _activityGuard;
    private readonly ITransformationRunSummaryService? _runSummaries;
    private readonly IGameFeedbackService? _gameFeedback;
    private readonly IGameFeedbackModule? _gameFeedbackModule;
    private readonly TransformationRunCheckpoint _runCheckpoint;
    private readonly GameFeedbackCaptureSettings _feedbackCapture;

    private IInputTransformationSession? _session;
    private TransformationRunCollector? _activeCollector;
    private TransformationRunCaptureContext? _activeCaptureContext;
    private string? _leaseOwner;
    private GameFeedbackRunCollector? _activeFeedbackCollector;
    private IGameFeedbackAudioSource? _activeFeedbackAudio;
    private GameFeedbackProfile? _activeFeedbackProfile;
    private string _gameFeedbackMessage = string.Empty;
    private string _gameFeedbackErrorMessage = string.Empty;
    private string _runSummaryErrorMessage = string.Empty;
    private string _lastBlockedReason = string.Empty;
    private bool _recoveryChecked;

    public TransformationCoordinator(
        ExperimentalInputTransformationService? transformation = null,
        IHostActivityGuard? activityGuard = null,
        ITransformationRunSummaryService? runSummaries = null,
        IGameFeedbackService? gameFeedback = null,
        IGameFeedbackModule? gameFeedbackModule = null,
        GameFeedbackCaptureSettings? feedbackCapture = null,
        string? databasePath = null)
    {
        _transformation = transformation;
        _activityGuard = activityGuard;
        _runSummaries = runSummaries;
        _gameFeedback = gameFeedback;
        _gameFeedbackModule = gameFeedbackModule;
        _feedbackCapture = feedbackCapture ?? new GameFeedbackCaptureSettings();
        _runCheckpoint = string.IsNullOrWhiteSpace(databasePath)
            ? TransformationRunCheckpoint.CreateInMemory()
            : TransformationRunCheckpoint.ForDatabase(databasePath);
    }

    /// <summary>Raised after the transformation state or shared capture state changes.</summary>
    public event EventHandler? Changed;

    public GameFeedbackCaptureSettings FeedbackCapture => _feedbackCapture;

    public IGameFeedbackService? GameFeedbackService => _gameFeedback;

    public IGameFeedbackModule? GameFeedbackModule => _gameFeedbackModule;

    public bool HasTransformationService => _transformation is not null;

    /// <summary>True when this host has a transformation adapter.</summary>
    public bool IsAvailable => _transformation?.AdapterStatus.IsAvailable == true;

    /// <summary>The adapter's own statement of what it can and cannot do.</summary>
    public string PlatformDetail =>
        _transformation?.AdapterStatus.Detail
        ?? "Input transformation is not configured in this build.";

    public bool IsTransforming => _session is { IsActive: true };

    public string? ApplicationBoundary => _session?.ApplicationBoundary;

    public bool IsPanicBypassed => Live?.IsBypassed ?? false;

    public bool IsBoundaryMatchedNow => Live?.BoundaryMatched ?? false;

    public string TransformationModeText => Live?.GainModeDescription ?? "—";

    public string BoundaryMatchText => Live is null
        ? "Boundary match: —"
        : Live.BoundaryMatched
            ? "Boundary match: yes — the named process is in front, so movement is transformed"
            : "Boundary match: no — another window is in front, so movement passes through unchanged";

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
          Live.TransformedEvents.ToString("N0", CultureInfo.InvariantCulture);

    public bool CanPanicTransformation => IsTransforming && !IsPanicBypassed;

    public bool CanResumeTransformation => IsTransforming && IsPanicBypassed;

    public string TransformationBlockedReason =>
        _activityGuard?.Read() is
        { Activity: HostInputActivity.StudySession } study
            ? $"A study session ({study.OwnerId}) is running. Finish or abort " +
              "it before starting a transformation."
            : string.Empty;

    public bool HasTransformationBlockedReason =>
        TransformationBlockedReason.Length > 0;

    public string TransformationCountersText => _session is { } session
        ? $"{session.TransformedEvents} movements replaced, " +
          $"{session.PassedThroughEvents} passed through"
        : string.Empty;

    public bool HasActiveCapture =>
        IsTransforming && _activeCaptureContext is not null;

    public string RunSummaryErrorMessage => _runSummaryErrorMessage;

    public bool HasRunSummaryErrorMessage => _runSummaryErrorMessage.Length > 0;

    public bool IsGameFeedbackModuleSupported =>
        _gameFeedbackModule?.IsSupported == true;

    public bool CanCaptureFeedbackForRun =>
        _feedbackCapture.Enabled &&
        !IsTransforming &&
        IsGameFeedbackModuleSupported &&
        _feedbackCapture.SelectedProfile is { IsValidated: true } profile &&
        (profile.AudioSourceKind == GameFeedbackAudioSourceKind.PerProcess ||
         profile.SystemAudioAcknowledged ||
         _feedbackCapture.SystemAudioAcknowledged);

    public bool HasActiveGameFeedbackCapture =>
        _activeFeedbackCollector is not null;

    public string GameFeedbackCaptureStatusText
    {
        get
        {
            if (_activeFeedbackCollector is null || _activeFeedbackProfile is null)
            {
                return string.Empty;
            }

            var precision = (_activeFeedbackProfile.ValidationPrecision * 100)
                .ToString("0", CultureInfo.InvariantCulture);
            var recall = (_activeFeedbackProfile.ValidationRecall * 100)
                .ToString("0", CultureInfo.InvariantCulture);

            return "Inferred feedback capture is on for this run " +
                $"(profile v{_activeFeedbackProfile.ProfileVersion}, " +
                $"{precision}% precision / {recall}% recall in calibration, " +
                $"{(_activeFeedbackProfile.AudioSourceKind == GameFeedbackAudioSourceKind.PerProcess ? "per-process" : "system-wide")}).";
        }
    }

    public string GameFeedbackStatusMessage => _gameFeedbackMessage;

    public bool HasGameFeedbackStatusMessage => _gameFeedbackMessage.Length > 0;

    public string GameFeedbackErrorMessage => _gameFeedbackErrorMessage;

    public bool HasGameFeedbackErrorMessage => _gameFeedbackErrorMessage.Length > 0;

    /// <summary>Summary of the live session, used by the diagnostic bundle.</summary>
    public string DiagnosticSummary => _session is { } session
        ? $"running in '{session.ApplicationBoundary}', mode " +
          $"{session.Diagnostics.GainModeDescription}, " +
          $"{session.TransformedEvents} movements replaced, " +
          $"{session.PassedThroughEvents} passed through, " +
          $"instant restore {(session.Diagnostics.IsBypassed ? "active" : "ready")}"
        : "not running";

    /// <summary>Re-reads the host activity and the live counters.</summary>
    public void Refresh()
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

        RaiseLiveProperties();
    }

    /// <summary>
    /// Turns a marker left by an unfinished run into an Interrupted partial
    /// summary at the next start. It runs once and claims nothing that was not
    /// observed.
    /// </summary>
    public async Task EnsureRecoveredAsync(CancellationToken cancellationToken = default)
    {
        if (_recoveryChecked)
        {
            return;
        }

        _recoveryChecked = true;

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
            // Recovery must not break the page; the marker stays for the next
            // start so the partial record is not lost.
            ReportRunSummaryFailure(
                "An unfinished transformation run summary could not be saved.");
        }
    }

    /// <summary>
    /// Starts the session through the experimental gate and wires the opt-in
    /// run summary and game feedback observers. Refusals are returned, not
    /// thrown, so the page can show them beside the Start button.
    /// </summary>
    public async Task<TransformationStartOutcome> StartAsync(
        InputTransformationRequest request,
        bool saveRunSummary,
        CancellationToken cancellationToken = default)
    {
        if (_transformation is null)
        {
            return new TransformationStartOutcome(
                false,
                "Input transformation is not configured in this build.");
        }

        if (_feedbackCapture.IsCalibrating)
        {
            return new TransformationStartOutcome(
                false,
                "Game feedback calibration is running. Stop it before " +
                "starting a transformation.");
        }

        ClearRunSummaryFailure();
        ClearGameFeedbackFailure();

        if (_activityGuard is not null)
        {
            var reservation = _activityGuard.Acquire(
                HostInputActivity.InputTransformation,
                request.ApplicationBoundary);

            if (!reservation.Acquired)
            {
                NotifyChanged();
                return new TransformationStartOutcome(false, reservation.Message);
            }

            _leaseOwner = request.ApplicationBoundary;
        }

        try
        {
            var collector = TryCreateRunCollector(
                request,
                saveRunSummary,
                out var captureContext);
            var feedback = await TryCreateGameFeedbackCaptureAsync(
                captureContext?.Id);
            var feedbackCollector = feedback.Collector;
            var feedbackAudio = feedback.Audio;
            var feedbackProfile = feedback.Profile;
            var startRequest = request with
            {
                RunObserver = collector,
                GameFeedbackObserver = feedbackCollector
            };

            IInputTransformationSession session;

            try
            {
                session = await _transformation.StartAsync(
                    startRequest,
                    cancellationToken);
            }
            catch (InputModeRefusedException exception)
            {
                await DiscardGameFeedbackCaptureAsync(
                    feedbackCollector,
                    feedbackAudio);
                ReleaseTransformationActivity();
                NotifyChanged();
                return new TransformationStartOutcome(false, exception.Message);
            }
            catch (InputTransformationUnavailableException exception)
            {
                await DiscardGameFeedbackCaptureAsync(
                    feedbackCollector,
                    feedbackAudio);
                ReleaseTransformationActivity();
                NotifyChanged();
                return new TransformationStartOutcome(false, exception.Message);
            }

            _session = session;
            _activeCollector = collector;
            _activeCaptureContext = captureContext;
            _activeFeedbackCollector = feedbackCollector;
            _activeFeedbackAudio = feedbackAudio;
            _activeFeedbackProfile = feedbackProfile;

            if (collector is not null && captureContext is not null)
            {
                _runCheckpoint.Write(captureContext);
            }

            NotifyChanged();
            return TransformationStartOutcome.Ok;
        }
        catch
        {
            if (!IsTransforming)
            {
                ReleaseTransformationActivity();
            }

            NotifyChanged();
            throw;
        }
    }

    /// <summary>
    /// Stops the session, unhooks the adapter and finalizes the opted-in
    /// records. Returns the user-facing stop message, or null when nothing ran.
    /// </summary>
    public async Task<string?> StopAsync(
        TransformationRunStatus status = TransformationRunStatus.Completed)
    {
        var session = _session;

        if (session is null)
        {
            return null;
        }

        _session = null;
        var collector = _activeCollector;
        var captureContext = _activeCaptureContext;
        _activeCollector = null;
        _activeCaptureContext = null;
        var feedbackCollector = _activeFeedbackCollector;
        var feedbackAudio = _activeFeedbackAudio;
        _activeFeedbackCollector = null;
        _activeFeedbackAudio = null;
        var feedbackProfile = _activeFeedbackProfile;
        _activeFeedbackProfile = null;
        var replaced = session.TransformedEvents;
        var passed = session.PassedThroughEvents;

        await session.DisposeAsync();
        ReleaseTransformationActivity();

        if (collector is not null && captureContext is not null)
        {
            await FinalizeRunCaptureAsync(collector, captureContext, status);
        }

        if (feedbackCollector is not null)
        {
            await FinalizeGameFeedbackCaptureAsync(
                feedbackCollector,
                feedbackAudio,
                feedbackProfile,
                status);
        }

        // A per-run opt-in does not carry into the next run.
        _feedbackCapture.CaptureForRun = false;

        var message =
            $"Transformation stopped: {replaced} movements replaced, " +
            $"{passed} passed through.";

        NotifyChanged();
        return message;
    }

    /// <summary>Instant restore: keeps the hook, passes movement at 1.0x.</summary>
    public bool Panic()
    {
        if (_session is not { } session || !CanPanicTransformation)
        {
            return false;
        }

        session.Panic();
        NotifyChanged();
        return true;
    }

    public bool Resume()
    {
        if (_session is not { } session || !CanResumeTransformation)
        {
            return false;
        }

        session.Resume();
        NotifyChanged();
        return true;
    }

    public void ReportGameFeedbackStatus(string message)
    {
        if (string.Equals(_gameFeedbackMessage, message, StringComparison.Ordinal))
        {
            return;
        }

        _gameFeedbackMessage = message;
        OnPropertyChanged(nameof(GameFeedbackStatusMessage));
        OnPropertyChanged(nameof(HasGameFeedbackStatusMessage));
    }

    public void ReportGameFeedbackFailure(string message)
    {
        _gameFeedbackErrorMessage = message;
        OnPropertyChanged(nameof(GameFeedbackErrorMessage));
        OnPropertyChanged(nameof(HasGameFeedbackErrorMessage));
    }

    public void ClearGameFeedbackFailure()
    {
        if (_gameFeedbackErrorMessage.Length == 0)
        {
            return;
        }

        _gameFeedbackErrorMessage = string.Empty;
        OnPropertyChanged(nameof(GameFeedbackErrorMessage));
        OnPropertyChanged(nameof(HasGameFeedbackErrorMessage));
    }

    /// <summary>
    /// Tells the coordinator that shared settings changed outside the
    /// transformation lifecycle (for example the feedback opt-in or profile).
    /// </summary>
    public void NotifyStateChanged()
    {
        NotifyChanged();
    }

    private InputTransformationDiagnostics? Live => _session?.Diagnostics;

    private void ReportRunSummaryFailure(string message)
    {
        _runSummaryErrorMessage = message;
        OnPropertyChanged(nameof(RunSummaryErrorMessage));
        OnPropertyChanged(nameof(HasRunSummaryErrorMessage));
    }

    public void ClearRunSummaryFailure()
    {
        if (_runSummaryErrorMessage.Length == 0)
        {
            return;
        }

        _runSummaryErrorMessage = string.Empty;
        OnPropertyChanged(nameof(RunSummaryErrorMessage));
        OnPropertyChanged(nameof(HasRunSummaryErrorMessage));
    }

    private TransformationRunCollector? TryCreateRunCollector(
        InputTransformationRequest request,
        bool saveRunSummary,
        out TransformationRunCaptureContext? context)
    {
        context = null;

        if (!saveRunSummary || _transformation is null)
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
                    typeof(TransformationCoordinator).Assembly),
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
            gains.Select(gain => gain.ToString("0.000", CultureInfo.InvariantCulture)));
        var text = $"8-Sector gains: {values}";

        return text.Length <= 200 ? text : text[..200];
    }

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

    private async Task<(GameFeedbackRunCollector? Collector,
        IGameFeedbackAudioSource? Audio,
        GameFeedbackProfile? Profile)> TryCreateGameFeedbackCaptureAsync(
        string? transformationRunId)
    {
        IGameFeedbackAudioSource? audio = null;
        GameFeedbackProfile? profile = null;

        if (!_feedbackCapture.CaptureForRun ||
            !_feedbackCapture.Enabled ||
            _gameFeedbackModule is null ||
            !_gameFeedbackModule.IsSupported ||
            _feedbackCapture.SelectedProfile is not { IsValidated: true } validated ||
            !(validated.AudioSourceKind == GameFeedbackAudioSourceKind.PerProcess ||
              validated.SystemAudioAcknowledged ||
              _feedbackCapture.SystemAudioAcknowledged))
        {
            return (null, null, null);
        }

        var request = _feedbackCapture.BuildRequest(validated);
        var info = _gameFeedbackModule.GetSourceInfo(request);

        if (!info.IsAvailable)
        {
            ReportGameFeedbackFailure(
                "Inferred feedback capture is unavailable: " +
                info.UnavailableReason);
            return (null, null, null);
        }

        var collector = new GameFeedbackRunCollector(
            validated,
            new GameFeedbackRunContext
            {
                Id = "gfr_" + Guid.NewGuid().ToString("N"),
                TransformationRunId = transformationRunId,
                GameId = validated.GameId,
                Platform = _gameFeedbackModule.Platform,
                StartedAtUtc = DateTime.UtcNow,
                AudioSourceKind = info.Kind,
                AudioSourceDescription = info.Description
            });

        IGameFeedbackAudioSource? source = null;

        try
        {
            source = _gameFeedbackModule.CreateAudioSource(request);
            source.Failed += _ => collector.MarkCaptureFailed();
            source.Gap += milliseconds => collector.MarkAudioGap(milliseconds);
            source.SourceChanged += () => collector.MarkAudioSourceChanged();
            await source.StartAsync(
                frame => collector.ProcessAudioFrame(frame.Span));
            audio = source;
            profile = validated;
            return (collector, audio, profile);
        }
        catch (Exception)
        {
            collector.MarkAudioUnavailable();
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
                "Inferred feedback capture could not start. The " +
                "transformation still runs, and no inferred rate will be " +
                "shown for this run.");
            profile = validated;
            return (collector, audio, profile);
        }
    }

    private static async Task DiscardGameFeedbackCaptureAsync(
        GameFeedbackRunCollector? collector,
        IGameFeedbackAudioSource? audio)
    {
        _ = collector;

        if (audio is null)
        {
            return;
        }

        try
        {
            await audio.StopAsync();
        }
        catch (Exception)
        {
        }

        try
        {
            await audio.DisposeAsync();
        }
        catch (Exception)
        {
        }
    }

    private async Task FinalizeGameFeedbackCaptureAsync(
        GameFeedbackRunCollector collector,
        IGameFeedbackAudioSource? audio,
        GameFeedbackProfile? profile,
        TransformationRunStatus status)
    {
        if (audio is not null)
        {
            try
            {
                await audio.StopAsync();
            }
            catch (Exception)
            {
            }

            try
            {
                await audio.DisposeAsync();
            }
            catch (Exception)
            {
            }
        }

        GameFeedbackRunSummary summary;

        try
        {
            summary = collector.Complete(
                status == TransformationRunStatus.Interrupted
                    ? GameFeedbackRunStatus.Interrupted
                    : GameFeedbackRunStatus.Completed);
        }
        catch (Exception)
        {
            if (profile is null)
            {
                ReportGameFeedbackFailure(
                    "Inferred feedback could not be finalized. The " +
                    "transformation ended normally.");
                return;
            }

            summary = GameFeedbackRunCollector.CreateUnrecorded(
                profile,
                new GameFeedbackRunContext
                {
                    Id = "gfr_" + Guid.NewGuid().ToString("N"),
                    GameId = profile.GameId,
                    Platform = _gameFeedbackModule?.Platform ?? "unknown",
                    StartedAtUtc = DateTime.UtcNow,
                    AudioSourceKind = profile.AudioSourceKind,
                    AudioSourceDescription = profile.AudioSourceKind ==
                        GameFeedbackAudioSourceKind.PerProcess
                        ? "per-process capture"
                        : "system-wide capture"
                },
                GameFeedbackRunStatus.CaptureFailed);
        }

        try
        {
            if (_gameFeedback is null)
            {
                ReportGameFeedbackFailure(
                    "Inferred feedback ended, but no service could save it. " +
                    "The transformation ended normally.");
                return;
            }

            await _gameFeedback.SaveRunAsync(summary, CancellationToken.None);
        }
        catch (Exception)
        {
            ReportGameFeedbackFailure(
                "Inferred feedback ended, but it could not be saved. The " +
                "transformation ended normally.");
        }
        finally
        {
            ReportGameFeedbackStatus(
                summary.Status != GameFeedbackRunStatus.Completed
                    ? $"Inferred feedback capture ended as {summary.Status}. " +
                      "No inferred rate is available for this run."
                    : "Inferred feedback capture ended and the record was saved.");

            OnPropertyChanged(nameof(HasActiveGameFeedbackCapture));
            OnPropertyChanged(nameof(GameFeedbackCaptureStatusText));
        }
    }

    private void ReleaseTransformationActivity()
    {
        if (_leaseOwner is not { } owner)
        {
            return;
        }

        _activityGuard?.Release(HostInputActivity.InputTransformation, owner);
        _leaseOwner = null;
    }

    private void RaiseLiveProperties()
    {
        OnPropertyChanged(nameof(TransformationCountersText));
        OnPropertyChanged(nameof(TransformationModeText));
        OnPropertyChanged(nameof(BoundaryMatchText));
        OnPropertyChanged(nameof(IsBoundaryMatchedNow));
        OnPropertyChanged(nameof(PanicStateText));
        OnPropertyChanged(nameof(PanicHotkeyText));
        OnPropertyChanged(nameof(IsPanicBypassed));
        OnPropertyChanged(nameof(TransformedEventsText));
        RaiseTransformationCanExecute();
    }

    private void RaiseTransformationCanExecute()
    {
        OnPropertyChanged(nameof(CanPanicTransformation));
        OnPropertyChanged(nameof(CanResumeTransformation));
    }

    private void NotifyChanged()
    {
        _lastBlockedReason = TransformationBlockedReason;
        OnPropertyChanged(nameof(IsTransforming));
        OnPropertyChanged(nameof(HasActiveCapture));
        OnPropertyChanged(nameof(HasActiveGameFeedbackCapture));
        OnPropertyChanged(nameof(GameFeedbackCaptureStatusText));
        OnPropertyChanged(nameof(CanCaptureFeedbackForRun));
        OnPropertyChanged(nameof(TransformationBlockedReason));
        OnPropertyChanged(nameof(HasTransformationBlockedReason));
        OnPropertyChanged(nameof(TransformationCountersText));
        OnPropertyChanged(nameof(TransformationModeText));
        OnPropertyChanged(nameof(BoundaryMatchText));
        OnPropertyChanged(nameof(IsBoundaryMatchedNow));
        OnPropertyChanged(nameof(PanicStateText));
        OnPropertyChanged(nameof(PanicHotkeyText));
        OnPropertyChanged(nameof(IsPanicBypassed));
        OnPropertyChanged(nameof(TransformedEventsText));
        RaiseTransformationCanExecute();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
