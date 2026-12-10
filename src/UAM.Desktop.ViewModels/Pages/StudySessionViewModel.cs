using System.Text.Json;
using UAM.Application;
using UAM.Core.Models;
using UAM.Input;
using UAM.Desktop.Shared.Mvvm;

namespace UAM.Desktop.ViewModels;

/// <summary>Which v0.4 protocol phase a study session runs.</summary>
public enum StudySessionKind
{
    InstrumentCheck,
    Calibration,
    Experimental
}

/// <summary>
/// One prerequisite for starting a study session, with the panel's short label
/// and whether it currently holds.
/// </summary>
public sealed record StudyRequirement(string Label, bool IsMet)
{
    /// <summary>"Met" / "Missing", used as the row's status text.</summary>
    public string StateText => IsMet ? "Met" : "Missing";

    public string Marker => IsMet ? "✓" : "•";
}

/// <summary>A plan type as the study panel lists it.</summary>
public sealed record StudyPlanType(StudySessionKind Kind, string Label)
{
    public override string ToString()
    {
        return Label;
    }
}

/// <summary>
/// The v0.4 study session panel on the Integrations page. It selects a plan
/// type, collects the participant id, per-session consent and acceleration
/// attestation, then starts a generated plan through
/// <see cref="LabViewModel.StartPlannedSession"/> so the session still imports
/// through the normal validated path. Nothing here builds canonical documents
/// or assigns study ids itself: the generator does, and the import pipeline
/// rejects anything invalid.
///
/// An experimental session needs the freezer's stored gains and a registration
/// marker whose hash matches the one recorded when those gains were frozen.
/// Pilot rehearsal is a separate, explicitly selected mode that exists only
/// before a marker does; the gains it uses are labelled unfrozen and everything
/// it records is tagged so study import rejects it.
/// </summary>
public sealed class StudySessionViewModel : ObservableObject
{
    /// <summary>Recorded wording offered when the probe cannot see the state.</summary>
    public const string AttestationHint =
        "Type what the participant confirmed: OS pointer acceleration is off.";

    /// <summary>Shown for the whole pilot session, including after it starts.</summary>
    public const string PilotWarningText = "PILOT, not study data";

    private static readonly IReadOnlyList<StudyPlanType> PlanTypeList =
    [
        new(StudySessionKind.Experimental, "Experimental"),
        new(StudySessionKind.Calibration, "Calibration"),
        new(StudySessionKind.InstrumentCheck, "Instrument check")
    ];

    private readonly LabViewModel _lab;
    private readonly LabSessionGenerator _generator;
    private readonly IPointerAccelerationProbe _probe;
    private readonly Func<long> _seedSource;
    private readonly LabSessionGeneratorOptions _options;
    private readonly FrozenLabGains? _frozenGains;
    private readonly PilotLabGains? _pilotGains;
    private readonly Func<StudyRegistration?> _registrationSource;
    private readonly string? _frozenGainsPath;
    private readonly string? _pilotGainsPath;
    private readonly IStudySessionAttemptService _attemptService;
    private readonly IHostActivityGuard? _activityGuard;

    private StudyPlanType _planType;
    private string _participantId = string.Empty;
    private int _sessionNumber = 1;
    private bool _participantConsented;
    private string _attestationText = string.Empty;
    private string? _statusMessage;
    private string? _errorMessage;
    private PointerAccelerationState _accelerationState;
    private bool _isPilotMode;

    public StudySessionViewModel(
        LabViewModel lab,
        IStudySessionAttemptService attemptService,
        LabSessionGeneratorOptions? options = null,
        FrozenLabGains? frozenGains = null,
        IPointerAccelerationProbe? probe = null,
        LabSessionGenerator? generator = null,
        Func<long>? seedSource = null,
        PilotLabGains? pilotGains = null,
        Func<StudyRegistration?>? registrationSource = null,
        string? frozenGainsPath = null,
        string? pilotGainsPath = null,
        IHostActivityGuard? activityGuard = null)
    {
        _lab = lab ?? throw new ArgumentNullException(nameof(lab));
        _activityGuard = activityGuard;
        _options = options ?? new LabSessionGeneratorOptions();
        _frozenGains = frozenGains;
        _pilotGains = pilotGains;
        _frozenGainsPath = frozenGainsPath;
        _pilotGainsPath = pilotGainsPath;
        _attemptService = attemptService
            ?? throw new ArgumentNullException(nameof(attemptService));
        _registrationSource =
            registrationSource ?? StudyRegistrationFile.TryLoadDefault;
        _probe = probe ?? new EnvironmentPointerAccelerationProbe();
        _generator = generator ?? new LabSessionGenerator();
        _seedSource = seedSource ?? (() => Random.Shared.NextInt64(1, long.MaxValue));
        _planType = PlanTypeList[0];
        _accelerationState = _probe.Read();

        StartCommand = new AsyncRelayCommand(
            () => StartAsync(),
            () => CanStartSession);
        AbortCommand = new RelayCommand(Abort, () => CanAbort);

        _lab.PropertyChanged += (_, _) => RaiseLabState();
    }

    public AsyncRelayCommand StartCommand { get; }

    public RelayCommand AbortCommand { get; }

    /// <summary>
    /// The fail-closed attempt rule. Production composition must inject it;
    /// the panel has no "no attempt check" mode.
    /// </summary>
    public IStudySessionAttemptService AttemptService => _attemptService;

    public IReadOnlyList<StudyPlanType> PlanTypes => PlanTypeList;

    public StudyPlanType SelectedPlanType
    {
        get => _planType;
        set
        {
            if (value is null || !SetProperty(ref _planType, value))
            {
                return;
            }

            // Pilot rehearsal applies to experimental sessions only, so leaving
            // that phase must never leave the panel looking like a pilot run.
            if (Kind != StudySessionKind.Experimental && _isPilotMode)
            {
                _isPilotMode = false;
                OnPropertyChanged(nameof(IsPilotMode));
                OnPropertyChanged(nameof(ShowsPilotLabel));
                OnPropertyChanged(nameof(GainSourceText));
            }

            SelectedSessionNumber = 1;
            OnPropertyChanged(nameof(Kind));
            OnPropertyChanged(nameof(RequiresConsent));
            OnPropertyChanged(nameof(SessionNumbers));
            OnPropertyChanged(nameof(CanChooseSessionNumber));
            OnPropertyChanged(nameof(CanEnterPilotMode));
            OnPropertyChanged(nameof(GainSourceText));
            RaiseLabState();
        }
    }

    public StudySessionKind Kind => _planType.Kind;

    /// <summary>
    /// 1 (calibration) or 1-4 (the participant's session in the counterbalanced
    /// schedule). The instrument check has a single session.
    /// </summary>
    public IReadOnlyList<int> SessionNumbers =>
        Enumerable.Range(1, MaxSessionNumber).ToList();

    public int SelectedSessionNumber
    {
        get => _sessionNumber;
        set
        {
            if (SetProperty(ref _sessionNumber, Math.Clamp(value, 1, MaxSessionNumber)))
            {
                RaiseLabState();
            }
        }
    }

    public bool CanChooseSessionNumber =>
        Kind != StudySessionKind.InstrumentCheck;

    /// <summary>True for the experimental phase, the only one with adjusted conditions.</summary>
    public bool RequiresConsent => Kind == StudySessionKind.Experimental;

    public string ParticipantId
    {
        get => _participantId;
        set
        {
            if (SetProperty(ref _participantId, value))
            {
                RaiseStartReadiness();
            }
        }
    }

    /// <summary>The participant's consent for this session only.</summary>
    public bool ParticipantConsented
    {
        get => _participantConsented;
        set
        {
            if (SetProperty(ref _participantConsented, value))
            {
                RaiseStartReadiness();
            }
        }
    }

    public string AccelerationAttestationText
    {
        get => _attestationText;
        set
        {
            if (SetProperty(ref _attestationText, value))
            {
                RaiseStartReadiness();
            }
        }
    }

    public string AttestationWordingHint => AttestationHint;

    /// <summary>The Lab session this panel starts, completes and aborts.</summary>
    public LabViewModel Lab => _lab;

    public PointerAccelerationState AccelerationState => _accelerationState;

    public string AccelerationStateText => _accelerationState switch
    {
        PointerAccelerationState.Disabled =>
            "OS pointer acceleration: off. Recorded with this session.",
        PointerAccelerationState.Enabled =>
            "OS pointer acceleration: on. Protocol section 5 excludes this "
            + "session, so it cannot start.",
        _ =>
            "OS pointer acceleration: unknown on this OS. A recorded "
            + "participant attestation is required before starting."
    };

    public bool RequiresAttestation =>
        _accelerationState == PointerAccelerationState.Unknown;

    public bool IsAccelerationBlocked =>
        _accelerationState == PointerAccelerationState.Enabled;

    /// <summary>True once the registration marker file exists.</summary>
    public bool HasRegistrationMarker => _registrationSource() is not null;

    /// <summary>The label the panel shows for the whole pilot session.</summary>
    public string PilotWarning => PilotWarningText;

    /// <summary>
    /// Pilot rehearsal is reachable only for an experimental session that has
    /// not started, and only while no registration marker exists. Once the
    /// study is registered, experimental sessions take the hash check only.
    /// </summary>
    public bool CanEnterPilotMode =>
        Kind == StudySessionKind.Experimental
        && !HasRegistrationMarker
        && !IsRunning;

    public bool IsPilotMode
    {
        get => _isPilotMode;
        set
        {
            if (value == _isPilotMode || IsRunning)
            {
                return;
            }

            if (value && !CanEnterPilotMode)
            {
                return;
            }

            if (!SetProperty(ref _isPilotMode, value))
            {
                return;
            }

            OnPropertyChanged(nameof(ShowsPilotLabel));
            OnPropertyChanged(nameof(GainSourceText));
        }
    }

    /// <summary>
    /// The persistent pilot label: true while pilot mode is selected and for the
    /// whole pilot session once it has started.
    /// </summary>
    public bool ShowsPilotLabel => _isPilotMode || _lab.IsPilotSession;

    /// <summary>Which gains the panel would use, or why it cannot start.</summary>
    public string GainSourceText
    {
        get
        {
            if (Kind != StudySessionKind.Experimental)
            {
                return "Calibration and instrument-check sessions use their "
                    + "own fixed gain blocks.";
            }

            var decision = _isPilotMode
                ? StudyGainGate.ForPilot(_pilotGains, _registrationSource())
                : StudyGainGate.ForStudy(_frozenGains, _registrationSource());

            // The path the loader actually resolved, so a stale file found in
            // a parent directory is visible rather than implied.
            var path = _isPilotMode ? _pilotGainsPath : _frozenGainsPath;

            return path is null
                ? decision.Label
                : $"{decision.Label} (loaded from '{path}')";
        }
    }

    public bool IsRunning => _lab.IsRunning && _lab.IsProtocolSession;

    public bool CanStart => _lab.CanStart && !IsRunning;

    /// <summary>
    /// What the session still needs before it can start. The panel lists these
    /// beside a disabled Start button so the missing prerequisite is named
    /// instead of only surfacing as an error after the click.
    /// </summary>
    public IReadOnlyList<StudyRequirement> Requirements
    {
        get
        {
            var items = new List<StudyRequirement>
            {
                new("UAM Lab session service available", _lab.CanStart),
                new("Participant id entered", !string.IsNullOrWhiteSpace(_participantId))
            };

            if (IsAccelerationBlocked)
            {
                items.Add(new(
                    "OS pointer acceleration off",
                    false));
            }
            else if (RequiresAttestation)
            {
                items.Add(new(
                    "OS pointer acceleration off — attestation recorded",
                    !string.IsNullOrWhiteSpace(_attestationText)));
            }

            if (RequiresConsent)
            {
                items.Add(new(
                    "Participant consent recorded for this session",
                    _participantConsented));
            }

            if (_activityGuard is not null)
            {
                // A running hook would scale the movement this session
                // records, so the checklist disables Start and names it.
                items.Add(new(
                    "No input transformation running",
                    _activityGuard.Read().Activity !=
                    HostInputActivity.InputTransformation));
            }

            if (Kind == StudySessionKind.Experimental)
            {
                var decision = _isPilotMode
                    ? StudyGainGate.ForPilot(_pilotGains, _registrationSource())
                    : StudyGainGate.ForStudy(_frozenGains, _registrationSource());

                items.Add(new(GainRequirementLabel(decision.Check), decision.IsAllowed));
            }

            return items;
        }
    }

    /// <summary>True when at least one prerequisite is still unmet.</summary>
    public bool HasMissingRequirements => Requirements.Any(x => !x.IsMet);

    /// <summary>
    /// A session starts only when every listed prerequisite holds, so the
    /// Start button is disabled with the checklist visible instead of failing
    /// after the click.
    /// </summary>
    public bool CanStartSession => CanStart && !HasMissingRequirements;

    public bool CanAbort => IsRunning;

    /// <summary>The protocol progress line: which block of how many.</summary>
    public string ProgressText => _lab.BlockCount == 0
        ? "Not started"
        : $"block {_lab.CurrentBlockNumber} of {_lab.BlockCount}";

    public string ConditionLabel => _lab.CurrentConditionLabel;

    public bool IsConditionVisible => _lab.IsConditionVisible;

    public string GainText => _lab.CurrentGainLabel;

    public bool IsGainValuesVisible => _lab.IsGainValuesVisible;

    public bool HasPointerConfinementWarning =>
        _lab.HasPointerConfinementWarning;

    public string PointerConfinementWarning =>
        _lab.PointerConfinementWarning;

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

    public string ErrorMessage
    {
        get => _errorMessage ?? string.Empty;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(_errorMessage);

    private int MaxSessionNumber => Kind switch
    {
        StudySessionKind.Calibration => LabSessionGenerator.CalibrationSessionCount,
        StudySessionKind.Experimental =>
            LabSessionGenerator.ExperimentalSessionCount,
        _ => 1
    };

    /// <summary>Re-reads the OS acceleration state before a session starts.</summary>
    public void RefreshAcceleration()
    {
        _accelerationState = _probe.Read();
        OnPropertyChanged(nameof(AccelerationState));
        OnPropertyChanged(nameof(AccelerationStateText));
        OnPropertyChanged(nameof(RequiresAttestation));
        OnPropertyChanged(nameof(IsAccelerationBlocked));
        RaiseStartReadiness();
    }

    /// <summary>
    /// Starts a session and waits for the attempt check. The UI binds
    /// <see cref="StartCommand"/>; this synchronous bridge exists for callers
    /// without an async context (tests and scripted use).
    /// </summary>
    public void Start()
    {
        StartAsync().GetAwaiter().GetResult();
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        RefreshAcceleration();
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;

        if (_lab.IsRunning)
        {
            // A Lab block already owns the participant: starting another one
            // would silently do nothing and report success.
            ErrorMessage =
                $"A UAM Lab session ({_lab.SessionId}) is already running, so " +
                "a study session cannot start. Finish or abort it first.";
            return;
        }

        if (!_lab.CanStart)
        {
            ErrorMessage = "The UAM Lab service is not configured in this build.";
            return;
        }

        if (_activityGuard?.Read() is
            { Activity: HostInputActivity.InputTransformation } transforming)
        {
            ErrorMessage =
                $"Input transformation is running for '{transforming.OwnerId}', " +
                "so this study session cannot start. Stop the transformation first.";
            return;
        }

        var participantId = ParticipantId.Trim();

        if (participantId.Length == 0)
        {
            ErrorMessage =
                "Enter the participant id before starting a study session.";
            return;
        }

        if (IsAccelerationBlocked)
        {
            ErrorMessage =
                "OS pointer acceleration is on, so protocol section 5 excludes "
                + "this session. Turn it off, then start again.";
            return;
        }

        if (RequiresAttestation && string.IsNullOrWhiteSpace(_attestationText))
        {
            ErrorMessage =
                "The acceleration probe reports Unknown. Record the "
                + "participant's attestation that acceleration is off before "
                + "starting.";
            return;
        }

        if (RequiresConsent && !ParticipantConsented)
        {
            ErrorMessage =
                "Experimental sessions run adjusted conditions and need the "
                + "participant's consent for this session.";
            return;
        }

        if (_isPilotMode && Kind != StudySessionKind.Experimental)
        {
            ErrorMessage =
                "Pilot mode rehearses experimental sessions only. Switch it "
                + "off or select Experimental.";
            return;
        }

        var attestation = RequiresAttestation
            ? new AccelerationAttestation
            {
                Wording = _attestationText.Trim(),
                AttestedAtUtc = DateTime.UtcNow,
                ParticipantId = participantId
            }
            : null;

        var seed = _seedSource();
        StudySessionAttemptDecision attempt;

        try
        {
            attempt = await ResolveAttemptAsync(
                participantId,
                seed,
                cancellationToken);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException)
        {
            // Failing to read the attempt state fails closed: no session
            // starts, and no baseline id is assumed to be free.
            ErrorMessage =
                "The stored session attempts could not be read, so the " +
                "session was not started: " + exception.Message;
            return;
        }

        if (!attempt.IsAllowed)
        {
            ErrorMessage = attempt.RefusalMessage ??
                "This session cannot be started again while its earlier " +
                "attempt contains non-excluded data.";
            return;
        }

        LabSessionPlan plan;

        try
        {
            plan = BuildPlan(
                participantId,
                seed,
                ResolveGains(),
                attempt.SessionId);
        }
        catch (Exception exception)
            when (exception is InvalidOperationException
                      or ArgumentException
                      or ArgumentNullException
                      or JsonException
                      or IOException)
        {
            ErrorMessage = exception.Message;
            return;
        }

        try
        {
            _lab.StartPlannedSession(
                plan,
                participantId,
                ParticipantConsented,
                attestation);
        }
        catch (InvalidOperationException exception)
        {
            ErrorMessage = exception.Message;
            return;
        }

        if (!_lab.IsRunning)
        {
            ErrorMessage = "The session could not be started.";
            return;
        }

        var redo = attempt.IsRedo
            ? $"Redo attempt {attempt.AttemptNumber}. "
            : string.Empty;

        StatusMessage = _isPilotMode
            ? $"{redo}PILOT session {plan.SessionId} started. Nothing it "
              + "records is imported as study data."
            : Kind == StudySessionKind.Experimental
                ? $"{redo}Session {plan.SessionId} started. Condition and "
                  + "gains stay hidden from the participant."
                : $"{redo}Session {plan.SessionId} started.";

        RaiseLabState();
    }

    /// <summary>
    /// Stops the running session and discards its trials. Aborting never
    /// imports anything, so a partial session cannot reach the data.
    /// </summary>
    public void Abort()
    {
        if (!IsRunning)
        {
            return;
        }

        var sessionId = _lab.SessionId;

        // The Lab closes its block window first, so the cursor restore and
        // capture release that follow cannot tag an aborted session.
        _lab.AbortSession();

        ErrorMessage = string.Empty;
        StatusMessage = $"Session {sessionId} aborted. Nothing was imported.";
        RaiseLabState();
    }

    /// <summary>
    /// The gain check for an experimental session. It throws with the failing
    /// check's message so the panel names what is missing: no gain set, no
    /// marker, or a marker hash mismatch.
    /// </summary>
    private LabGainSet? ResolveGains()
    {
        if (Kind != StudySessionKind.Experimental)
        {
            return null;
        }

        var decision = _isPilotMode
            ? StudyGainGate.ForPilot(_pilotGains, _registrationSource())
            : StudyGainGate.ForStudy(_frozenGains, _registrationSource());

        if (!decision.IsAllowed)
        {
            throw new InvalidOperationException(decision.Message);
        }

        return decision.Gains;
    }

    /// <summary>
    /// Builds the plan with the existing generator, so the study id, phase,
    /// gains and seeded target order all come from the audited code path.
    /// </summary>
    private LabSessionPlan BuildPlan(
        string participantId,
        long seed,
        LabGainSet? gains,
        string sessionId)
    {
        var options = _options with
        {
            Seed = seed,
            CalibrationGains = gains ?? _options.CalibrationGains
        };

        switch (Kind)
        {
            case StudySessionKind.InstrumentCheck:
                return _generator.GenerateInstrumentCheck(
                    sessionId,
                    seed,
                    options);

            case StudySessionKind.Calibration:
                var calibration = _generator.GenerateCalibration(
                    participantId,
                    seed,
                    options);

                return calibration[SessionIndex(calibration.Count)] with
                {
                    SessionId = sessionId
                };

            default:
                var schedule =
                    LabSessionGenerator.PlanParticipantSessions(
                        LabSessionGenerator.ParticipantScheduleSeed(
                            participantId));
                var entry = schedule[SessionIndex(schedule.Count)];

                return _generator.Generate(
                    sessionId,
                    options with
                    {
                        LatinSquareRow = entry.LatinSquareRow,
                        IncludeNegativeControl = entry.IncludesNegativeControl
                    }) with
                {
                    IsPilot = _isPilotMode
                };
        }
    }

    private int SessionIndex(int count)
    {
        return Math.Clamp(SelectedSessionNumber - 1, 0, count - 1);
    }

    /// <summary>The checklist row that names a failing gain-set check.</summary>
    private static string GainRequirementLabel(StudyGainCheck check)
    {
        return check switch
        {
            StudyGainCheck.NoGainSet => "Frozen gain set loaded",
            StudyGainCheck.NoRegistrationMarker =>
                "Registration marker recorded with the gains",
            StudyGainCheck.RegistrationMarkerMismatch =>
                "Registration marker matches the frozen gains",
            StudyGainCheck.PilotNotAllowed => "Pilot rehearsal available",
            _ => "Gain set verified"
        };
    }

    private void RaiseStartReadiness()
    {
        OnPropertyChanged(nameof(Requirements));
        OnPropertyChanged(nameof(HasMissingRequirements));
        OnPropertyChanged(nameof(CanStartSession));
        StartCommand.RaiseCanExecuteChanged();
    }

    private async Task<StudySessionAttemptDecision> ResolveAttemptAsync(
        string participantId,
        long seed,
        CancellationToken cancellationToken)
    {
        var kind = Kind switch
        {
            StudySessionKind.InstrumentCheck => StudyPlanKind.InstrumentCheck,
            StudySessionKind.Calibration => StudyPlanKind.Calibration,
            _ => StudyPlanKind.Experimental
        };

        return await _attemptService.PlanAsync(
            participantId,
            kind,
            SelectedSessionNumber,
            _isPilotMode,
            seed,
            cancellationToken);
    }

    private void RaiseLabState()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanAbort));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(ConditionLabel));
        OnPropertyChanged(nameof(IsConditionVisible));
        OnPropertyChanged(nameof(GainText));
        OnPropertyChanged(nameof(IsGainValuesVisible));
        OnPropertyChanged(nameof(HasPointerConfinementWarning));
        OnPropertyChanged(nameof(PointerConfinementWarning));
        OnPropertyChanged(nameof(HasRegistrationMarker));
        OnPropertyChanged(nameof(CanEnterPilotMode));
        OnPropertyChanged(nameof(ShowsPilotLabel));
        OnPropertyChanged(nameof(GainSourceText));
        OnPropertyChanged(nameof(Requirements));
        OnPropertyChanged(nameof(HasMissingRequirements));
        OnPropertyChanged(nameof(CanStartSession));
        StartCommand.RaiseCanExecuteChanged();
        AbortCommand.RaiseCanExecuteChanged();
    }
}
