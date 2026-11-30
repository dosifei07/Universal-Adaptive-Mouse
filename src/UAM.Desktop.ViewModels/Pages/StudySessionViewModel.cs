using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Mvvm;

namespace UAM.Desktop.ViewModels;

/// <summary>Which v0.4 protocol phase a study session runs.</summary>
public enum StudySessionKind
{
    InstrumentCheck,
    Calibration,
    Experimental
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
/// </summary>
public sealed class StudySessionViewModel : ObservableObject
{
    /// <summary>Recorded wording offered when the probe cannot see the state.</summary>
    public const string AttestationHint =
        "Type what the participant confirmed: OS pointer acceleration is off.";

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
    private readonly LabGainSet? _calibrationGains;

    private StudyPlanType _planType;
    private string _participantId = string.Empty;
    private int _sessionNumber = 1;
    private bool _participantConsented;
    private string _attestationText = string.Empty;
    private string? _statusMessage;
    private string? _errorMessage;
    private PointerAccelerationState _accelerationState;

    public StudySessionViewModel(
        LabViewModel lab,
        LabSessionGeneratorOptions? options = null,
        LabGainSet? calibrationGains = null,
        IPointerAccelerationProbe? probe = null,
        LabSessionGenerator? generator = null,
        Func<long>? seedSource = null)
    {
        _lab = lab ?? throw new ArgumentNullException(nameof(lab));
        _options = options ?? new LabSessionGeneratorOptions();
        _calibrationGains = calibrationGains;
        _probe = probe ?? new EnvironmentPointerAccelerationProbe();
        _generator = generator ?? new LabSessionGenerator();
        _seedSource = seedSource ?? (() => Random.Shared.NextInt64(1, long.MaxValue));
        _planType = PlanTypeList[0];
        _accelerationState = _probe.Read();

        StartCommand = new RelayCommand(Start, () => CanStart);
        AbortCommand = new RelayCommand(Abort, () => CanAbort);

        _lab.PropertyChanged += (_, _) => RaiseLabState();
    }

    public RelayCommand StartCommand { get; }

    public RelayCommand AbortCommand { get; }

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

            SelectedSessionNumber = 1;
            OnPropertyChanged(nameof(Kind));
            OnPropertyChanged(nameof(RequiresConsent));
            OnPropertyChanged(nameof(SessionNumbers));
            OnPropertyChanged(nameof(CanChooseSessionNumber));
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
        set => SetProperty(ref _participantId, value);
    }

    /// <summary>The participant's consent for this session only.</summary>
    public bool ParticipantConsented
    {
        get => _participantConsented;
        set => SetProperty(ref _participantConsented, value);
    }

    public string AccelerationAttestationText
    {
        get => _attestationText;
        set => SetProperty(ref _attestationText, value);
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

    public bool IsRunning => _lab.IsRunning && _lab.IsProtocolSession;

    public bool CanStart => _lab.CanStart && !IsRunning;

    public bool CanAbort => IsRunning;

    /// <summary>The protocol progress line: which block of how many.</summary>
    public string ProgressText => _lab.BlockCount == 0
        ? "Not started"
        : $"block {_lab.CurrentBlockNumber} of {_lab.BlockCount}";

    public string ConditionLabel => _lab.CurrentConditionLabel;

    public bool IsConditionVisible => _lab.IsConditionVisible;

    public string GainText => _lab.CurrentGainLabel;

    public bool IsGainValuesVisible => _lab.IsGainValuesVisible;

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
        StudySessionKind.Experimental => LabLatinSquare.Count,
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
    }

    public void Start()
    {
        RefreshAcceleration();
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;

        if (!_lab.CanStart)
        {
            ErrorMessage = "The UAM Lab service is not configured in this build.";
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

        var attestation = RequiresAttestation
            ? new AccelerationAttestation
            {
                Wording = _attestationText.Trim(),
                AttestedAtUtc = DateTime.UtcNow,
                ParticipantId = participantId
            }
            : null;

        LabSessionPlan plan;

        try
        {
            plan = BuildPlan(participantId, _seedSource());
        }
        catch (Exception exception)
            when (exception is InvalidOperationException
                      or ArgumentException
                      or ArgumentNullException)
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

        StatusMessage = Kind == StudySessionKind.Experimental
            ? $"Session {plan.SessionId} started. Condition and gains stay "
              + "hidden from the participant."
            : $"Session {plan.SessionId} started.";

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

        _lab.Reset();

        ErrorMessage = string.Empty;
        StatusMessage = $"Session {sessionId} aborted. Nothing was imported.";
        RaiseLabState();
    }

    /// <summary>
    /// Builds the plan with the existing generator, so the study id, phase,
    /// gains and seeded target order all come from the audited code path.
    /// </summary>
    private LabSessionPlan BuildPlan(string participantId, long seed)
    {
        var options = _options with
        {
            Seed = seed,
            CalibrationGains = _calibrationGains ?? _options.CalibrationGains
        };

        switch (Kind)
        {
            case StudySessionKind.InstrumentCheck:
                return _generator.GenerateInstrumentCheck(
                    $"{participantId}-instrument-check-{seed:x}",
                    seed,
                    options);

            case StudySessionKind.Calibration:
                var calibration = _generator.GenerateCalibration(
                    participantId,
                    seed,
                    options);

                return calibration[SessionIndex(calibration.Count)];

            default:
                var schedule =
                    LabSessionGenerator.PlanParticipantSessions(seed);
                var entry = schedule[SessionIndex(schedule.Count)];

                return _generator.Generate(
                    $"{participantId}-experimental-{entry.SessionNumber}-{seed:x}",
                    options with
                    {
                        LatinSquareRow = entry.LatinSquareRow,
                        IncludeNegativeControl = entry.IncludesNegativeControl
                    });
        }
    }

    private int SessionIndex(int count)
    {
        return Math.Clamp(SelectedSessionNumber - 1, 0, count - 1);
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
        StartCommand.RaiseCanExecuteChanged();
        AbortCommand.RaiseCanExecuteChanged();
    }
}
