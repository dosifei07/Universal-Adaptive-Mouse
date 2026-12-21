using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Diagnostics;
using UAM.Desktop.Shared.Formatting;
using UAM.Desktop.Shared.Mvvm;
using UAM.Input;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// First-party 2D pointer task. The view model owns trial bookkeeping; the
/// Avalonia canvas only forwards pointer coordinates. Completing a session
/// sends a canonical document through the normal import path, so lab results
/// appear on every page without manual JSON handling.
/// </summary>
public sealed class LabViewModel : ObservableObject
{
    public const double CanvasWidth = LabCanvasMapping.DefaultCanvasWidth;
    public const double CanvasHeight = LabCanvasMapping.DefaultCanvasHeight;
    public const double TargetRadius = 26;
    public const int DefaultTargetCount = 12;

    /// <summary>Space left between a matched target's edge and the canvas edge.</summary>
    private const double MatchedEdgeMargin = 6;

    private readonly ILabSessionService? _service;
    private readonly IPointerAccelerationProbe _accelerationProbe;
    private readonly IHostActivityGuard? _activityGuard;
    private readonly CrosshairPreferences? _crosshairPreferences;
    private readonly Stopwatch _clock = new();
    private readonly List<LabTarget> _targets = [];
    private readonly List<LabTrial> _trials = [];
    private readonly List<LabPlannedTrial> _plannedTrials = [];
    private readonly Dictionary<int, LabPlannedBlock> _plannedBlocks = [];
    private readonly double _surfaceWidth;
    private readonly double _surfaceHeight;
    private double _displayScaleFactor;
    private double _sessionDisplayScaleFactor;
    private LabCanvasMapping _canvasMapping;
    private LabSessionPlan? _plan;
    private HardwareMetadata? _hardware;
    private string? _participantId;
    private bool _isPointerConfinementActive;
    private bool _isBlockRunning;
    private bool _isWindowFocused = true;
    private string? _pointerConfinementDetail;
    private string? _pointerConfinementExclusionReason;
    private int _droppedPointerEvents;
    private int _droppedEchoesAtLastClick;
    private long _transformationStartsAtBegin;
    private bool _isActivityLeaseHeld;
    private string? _activityLeaseSessionId;
    private string? _activityRefusal;
    private bool _isInputTransformationActive;
    private bool _matchGameCm360;
    private string _mouseDpiText = "800";
    private string _cmPer360Text = "32";
    private string _osMultiplierText = "1.0";
    private Cm360Calibration? _sessionCm360;

    private int _currentIndex;
    private LabPoint _previousPoint;
    private bool _isRunning;
    private bool _isSaving;
    private string _sessionId = string.Empty;
    private DateTime _startedUtc;
    private string? _statusMessage;
    private string? _errorMessage;
    private LabSessionResult? _lastResult;

    public LabViewModel(
        ILabSessionService? service,
        IPointerAccelerationProbe? accelerationProbe = null,
        double surfaceWidth = CanvasWidth,
        double surfaceHeight = CanvasHeight,
        double displayScaleFactor = 1.0,
        IHostActivityGuard? activityGuard = null,
        CrosshairPreferences? crosshairPreferences = null)
    {
        if (!double.IsFinite(surfaceWidth) || surfaceWidth <= 0 ||
            !double.IsFinite(surfaceHeight) || surfaceHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(surfaceWidth),
                "The Lab surface must be finite and positive.");
        }

        if (!double.IsFinite(displayScaleFactor) || displayScaleFactor <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(displayScaleFactor),
                "The display scale factor must be finite and positive.");
        }

        _service = service;
        _accelerationProbe =
            accelerationProbe ?? new EnvironmentPointerAccelerationProbe();
        _activityGuard = activityGuard;
        _crosshairPreferences = crosshairPreferences;

        if (_crosshairPreferences is not null)
        {
            _crosshairPreferences.Changed += OnCrosshairChanged;
        }

        _surfaceWidth = surfaceWidth;
        _surfaceHeight = surfaceHeight;
        _displayScaleFactor = displayScaleFactor;
        _sessionDisplayScaleFactor = displayScaleFactor;
        _canvasMapping = LabCanvasMapping.ForCanvas(
            surfaceWidth,
            surfaceHeight);
        _previousPoint = new LabPoint(
            surfaceWidth / 2,
            surfaceHeight / 2);

        StartCommand = new RelayCommand(
            () => StartSession(),
            () => CanStart);
        CompleteCommand = new AsyncRelayCommand(
            () => CompleteSessionAsync(),
            () => CanComplete);
        ResetCommand = new RelayCommand(Reset, () => !_isSaving);
        AbortCommand = new RelayCommand(
            () => AbortSession(),
            () => CanAbortSession);

        Reset();
    }

    public RelayCommand StartCommand { get; }

    public AsyncRelayCommand CompleteCommand { get; }

    public RelayCommand ResetCommand { get; }

    /// <summary>Discards the running session. The keyboard Escape path does the same.</summary>
    public RelayCommand AbortCommand { get; }

    public ObservableCollection<LabTargetMarkerViewModel> Targets { get; } = [];

    public string Title => "UAM Lab · 2D flick grid";

    public string Description =>
        "Click the highlighted target as quickly and accurately as you can. " +
        "Your pointer input is captured locally and imported automatically.";

    public string Limitation => LabSessionEngine.Limitation;

    /// <summary>
    /// The crosshair drawn at this Lab grid's own cursor. It comes from the
    /// Crosshair page and is presentation only.
    /// </summary>
    public CrosshairSettings Crosshair =>
        _crosshairPreferences?.Current ?? CrosshairSettings.Default;

    /// <summary>The hint shown beside the canvas while a block runs.</summary>
    public const string AbortHintText =
        "Esc aborts the session, or use the Abort button";

    public string AbortHint => AbortHintText;

    public double SurfaceWidth => _canvasMapping.Canvas.Width;

    public double SurfaceHeight => _canvasMapping.Canvas.Height;

    /// <summary>
    /// Display scale factor (physical pixels per logical pixel) used to record
    /// the canvas size in physical pixels. The size itself is fixed; only the
    /// physical measurement depends on the display.
    /// </summary>
    public double DisplayScaleFactor
    {
        get => _displayScaleFactor;
        set
        {
            if (!double.IsFinite(value) || value <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(value),
                    "The display scale factor must be finite and positive.");
            }

            _displayScaleFactor = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// True while the platform is hiding and recentring the OS pointer inside
    /// the canvas. False on an idle page; it never changes the drawn cursor's
    /// motion.
    /// </summary>
    public bool IsPointerConfinementActive => _isPointerConfinementActive;

    /// <summary>
    /// True when a running block could not confine the OS pointer. The study
    /// panel shows this warning and the completed session is tagged so it can
    /// be excluded. It is false outside a block, so teardown after the final
    /// target never looks like a failure.
    /// </summary>
    public bool HasPointerConfinementWarning =>
        _isBlockRunning &&
        !_isPointerConfinementActive &&
        !string.IsNullOrWhiteSpace(_pointerConfinementDetail);

    public string PointerConfinementWarning => HasPointerConfinementWarning
        ? $"Pointer confinement is unavailable ({_pointerConfinementDetail}). " +
          "This session is tagged so it can be excluded from study analysis."
        : string.Empty;

    /// <summary>
    /// Recentre echoes dropped during the current session. They are warp
    /// artefacts, not participant input, and are logged as they are counted.
    /// </summary>
    public int DroppedPointerEvents => _droppedPointerEvents;

    /// <summary>
    /// The session's target mapping and cursor-clamp bounds. It is captured
    /// when the session starts and deliberately not recomputed when the page
    /// resizes: changing the mapping mid-block would move targets and the
    /// cursor under the participant and make their completed trials incomparable.
    /// </summary>
    public LabCanvasMapping CanvasMapping => _canvasMapping;

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(CanStart));
                OnPropertyChanged(nameof(HasCurrentTarget));
                OnPropertyChanged(nameof(IsIdle));
                OnPropertyChanged(nameof(HasPointerConfinementWarning));
                OnPropertyChanged(nameof(PointerConfinementWarning));
                OnPropertyChanged(nameof(IsScrollLocked));
                OnPropertyChanged(nameof(CanAbortSession));
                AbortCommand.RaiseCanExecuteChanged();
                ResetCommand.RaiseCanExecuteChanged();
                StartCommand.RaiseCanExecuteChanged();
                CompleteCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsIdle => !_isRunning && !IsComplete;

    public bool IsComplete => _trials.Count > 0 && _currentIndex >= _targets.Count;

    public bool CanStart => !_isRunning && !_isSaving && _service is not null;

    public bool CanComplete =>
        !_isSaving && _service is not null && _trials.Count > 0;

    /// <summary>
    /// True while the page must not scroll: a block is running in a focused
    /// window. Focus loss releases pointer confinement, so the page is
    /// released with it; the session itself keeps running.
    /// </summary>
    public bool IsScrollLocked => _isRunning && _isWindowFocused;

    /// <summary>True while Escape can discard the running session.</summary>
    public bool CanAbortSession => _isRunning && !_isSaving;

    public bool HasCurrentTarget =>
        _isRunning && _currentIndex >= 0 && _currentIndex < _targets.Count;

    public LabTarget? CurrentTarget =>
        HasCurrentTarget ? _targets[_currentIndex] : null;

    /// <summary>The current target in the canvas's own local coordinate space.</summary>
    public LabTarget? CurrentMappedTarget =>
        CurrentTarget is { } target ? _canvasMapping.MapTarget(target) : null;

    public double CurrentTargetX => CurrentMappedTarget?.X ?? 0;

    public double CurrentTargetY => CurrentMappedTarget?.Y ?? 0;

    public double CurrentTargetDiameter =>
        (CurrentMappedTarget?.Radius ?? TargetRadius) * 2;

    public double CurrentTargetLeft => CurrentMappedTarget is null
        ? 0
        : CurrentMappedTarget.X - CurrentMappedTarget.Radius;

    public double CurrentTargetTop => CurrentMappedTarget is null
        ? 0
        : CurrentMappedTarget.Y - CurrentMappedTarget.Radius;

    public string SessionId => _sessionId;

    /// <summary>True when this run follows a generated v0.4 protocol plan.</summary>
    public bool IsProtocolSession => _plan is not null;

    /// <summary>
    /// True when the running plan is a pilot rehearsal. The tag follows the
    /// capture into its canonical documents, which study import refuses.
    /// </summary>
    public bool IsPilotSession => _plan?.IsPilot == true;

    public int TargetCount => _targets.Count;

    public int BlockCount => _plannedBlocks.Count;

    /// <summary>
    /// 1-based number of the block holding the current target. The warm-up is
    /// block 1 and the last block is reported once every target is done.
    /// </summary>
    public int CurrentBlockNumber
    {
        get
        {
            if (_plannedBlocks.Count == 0)
            {
                return 0;
            }

            if (_currentIndex >= _plannedTrials.Count)
            {
                return _plannedBlocks.Count;
            }

            return CurrentBlock is { } block ? block.BlockIndex + 1 : 1;
        }
    }

    /// <summary>
    /// The condition label for the current target. <see cref="LabParticipantDisplay"/>
    /// keeps it empty during the experimental phase.
    /// </summary>
    public string CurrentConditionLabel
    {
        get
        {
            var block = CurrentBlock;

            return block is null ||
                   !LabParticipantDisplay.CanShowCondition(block.StudyPhase)
                ? string.Empty
                : StudyConditions.Label(
                    block.Condition,
                    block.IsReturnToBaseline);
        }
    }

    public string CurrentGainLabel
    {
        get
        {
            var block = CurrentBlock;

            return block is null ||
                   !LabParticipantDisplay.CanShowGains(block.StudyPhase)
                ? string.Empty
                : $"gains {block.AppliedGains.ComputeHash()[..8]}";
        }
    }

    /// <summary>The gains the canvas applies to each pointer delta.</summary>
    public LabGainSet CurrentAppliedGains =>
        CurrentBlock?.AppliedGains ?? LabGainSet.Neutral();

    public double CurrentGainWindowMilliseconds =>
        _plan?.GainWindowMilliseconds ??
        MotionGainTransform.DefaultWindowMilliseconds;

    public bool IsConditionVisible => CurrentBlock is { } block &&
        LabParticipantDisplay.CanShowCondition(block.StudyPhase);

    public bool IsGainValuesVisible => CurrentBlock is { } block &&
        LabParticipantDisplay.CanShowGains(block.StudyPhase);

    public int TrialCount => _trials.Count;

    public int HitCount => _trials.Count(x => x.Hit);

    public string HitRateText => _trials.Count == 0
        ? "—"
        : UamFormat.Percent((double)HitCount / _trials.Count);

    public string ProgressText => _targets.Count == 0
        ? "Not started"
        : $"{Math.Min(_currentIndex, _targets.Count)} / {_targets.Count} targets";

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

    public LabSessionResult? LastResult => _lastResult;

    public void StartSession(int targetCount = DefaultTargetCount)
    {
        if (!CanStart)
        {
            return;
        }

        if (targetCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetCount),
                "A lab session needs at least one target.");
        }

        var centerX = _surfaceWidth / 2;
        var centerY = _surfaceHeight / 2;
        var targets = new List<LabTarget>(targetCount);

        // Matching the game cm/360 replaces the fixed 70 px and 150 px radii
        // with the distance the entered sensitivity needs on the mouse pad.
        Cm360Calibration? calibration = null;

        if (_matchGameCm360 && TryReadCm360(out var read, out _))
        {
            calibration = read;
        }

        for (var index = 0; index < targetCount; index++)
        {
            // Alternate near and far targets around the field to exercise
            // different movement distances without pretending to model 3D aim.
            var angle = (index * 137.5) * Math.PI / 180.0;
            var radius = calibration is { } matched
                ? MatchedRadius(matched, index)
                : index % 3 == 0 ? 70 : 150;

            targets.Add(new LabTarget
            {
                Index = index,
                X = centerX + Math.Cos(angle) * radius,
                Y = centerY + Math.Sin(angle) * radius,
                Radius = TargetRadius
            });
        }

        var sessionId = $"lab-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..28];

        if (!TryTakeActivity(sessionId))
        {
            return;
        }

        _sessionCm360 = calibration;

        BeginSession(
            sessionId,
            DateTime.UtcNow,
            targets,
            plan: null,
            plannedTrials: [],
            plannedBlocks: new Dictionary<int, LabPlannedBlock>());
    }

    /// <summary>
    /// Starts a generated v0.4 protocol session. Experimental plans carry
    /// adjusted conditions, so they require explicit consent for this session;
    /// the participant never sees the condition or the gains.
    /// </summary>
    public void StartPlannedSession(
        LabSessionPlan plan,
        string participantId,
        bool participantConsented,
        AccelerationAttestation? accelerationAttestation = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(participantId);

        if (!CanStart)
        {
            return;
        }

        var acceleration = _accelerationProbe.Read();

        if (acceleration == PointerAccelerationState.Enabled)
        {
            throw new InvalidOperationException(
                "OS pointer acceleration is on. Protocol section 5 excludes " +
                "every session captured with acceleration enabled.");
        }

        if (acceleration == PointerAccelerationState.Unknown &&
            accelerationAttestation is null)
        {
            throw new InvalidOperationException(
                "OS pointer acceleration state is unknown. Protocol section 5 " +
                "requires a recorded participant attestation before the " +
                "session starts.");
        }

        var blocks = plan.Blocks.ToList();
        var entries = blocks
            .SelectMany(block => block.Trials.Select(trial => (Block: block, Trial: trial)))
            .ToList();

        if (entries.Count == 0)
        {
            throw new ArgumentException(
                "The planned session contains no trials.",
                nameof(plan));
        }

        if (!participantConsented &&
            blocks.Any(x => StudyConditions.IsAdjusted(x.Condition)))
        {
            throw new InvalidOperationException(
                "An experimental session requires explicit participant " +
                "consent for this session.");
        }

        ValidateCanvasForPlan(plan);

        // A study plan keeps its protocol distances; matching a personal
        // cm/360 never changes a scored block.
        _sessionCm360 = null;

        // The block must not start under a running transformation: a hook
        // scaling movement would silently corrupt every trial it captures.
        if (!TryTakeActivity(plan.SessionId))
        {
            throw new InvalidOperationException(_activityRefusal!);
        }

        BeginSession(
            plan.SessionId,
            DateTime.UtcNow,
            entries.Select(x => x.Trial.Target).ToList(),
            plan,
            entries.Select(x => x.Trial).ToList(),
            blocks.ToDictionary(x => x.BlockIndex),
            new HardwareMetadata
            {
                PointerAcceleration = acceleration,
                PointerAccelerationEnabled =
                    acceleration == PointerAccelerationState.Enabled,
                AccelerationAttestation = accelerationAttestation,
                InputSource = InputSources.UiPointerPosition
            });

        _participantId = participantId;
    }

    /// <summary>
    /// Reports whether the platform could confine the OS pointer. A failure is
    /// evaluated only while a block is running: it warns the operator and tags
    /// the whole session for exclusion, and a later recovery does not remove
    /// the tag because some samples may already be incomplete. Teardown after
    /// the final target (cursor restore, capture release, a pointer outside the
    /// canvas on its way to Save &amp; import, a focus change) is recorded as
    /// state but never tags the session.
    /// </summary>
    public void ReportPointerConfinement(
        bool isActive,
        string detail,
        int droppedEvents = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);

        _isPointerConfinementActive = isActive;
        _pointerConfinementDetail = detail.Trim();
        _droppedPointerEvents = Math.Max(0, droppedEvents);

        if (!isActive)
        {
            if (!_isBlockRunning)
            {
                UamTrace.Write(
                    "Lab confinement failure ignored (no block is running): " +
                    _pointerConfinementDetail);
            }
            else if (_pointerConfinementExclusionReason is null)
            {
                _pointerConfinementExclusionReason =
                    StudyExclusionReasons.PointerConfinementUnavailable;

                UamTrace.Write(
                    $"Lab session tagged {_pointerConfinementExclusionReason} " +
                    $"(reason: {_pointerConfinementDetail}).");
            }
        }

        RaisePointerConfinementChanged();
    }

    /// <summary>
    /// Records that the canvas captured the pointer for a running block. Capture
    /// is part of the mechanism, not a new failure signal.
    /// </summary>
    public void ReportPointerCaptureGained(
        string detail,
        int droppedEvents = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);

        if (!_isPointerConfinementActive)
        {
            return;
        }

        _pointerConfinementDetail = detail.Trim();
        _droppedPointerEvents = Math.Max(0, droppedEvents);
        RaisePointerConfinementChanged();
    }

    /// <summary>
    /// Records whether the Lab window has focus. The canvas reports this when
    /// the window is activated or deactivated. Focus loss ends pointer
    /// confinement, so the page may scroll again from that point.
    /// </summary>
    public void ReportWindowFocus(bool focused)
    {
        if (_isWindowFocused == focused)
        {
            return;
        }

        _isWindowFocused = focused;
        OnPropertyChanged(nameof(IsWindowFocused));
        OnPropertyChanged(nameof(IsScrollLocked));
    }

    public bool IsWindowFocused => _isWindowFocused;

    /// <summary>
    /// Handles a lost Avalonia capture. A loss caused by the Lab's own button
    /// release is expected and is recovered by reacquiring capture; it does not
    /// tag the session. Losing the window is still a confinement failure.
    /// </summary>
    public void ReportPointerCaptureLost(
        string detail,
        bool appInitiated,
        bool windowFocused,
        int droppedEvents = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);

        if (LabPointerConfinementPolicy.CaptureLossIsFailure(windowFocused))
        {
            ReportPointerConfinement(
                false,
                "The Lab window lost focus.",
                droppedEvents);
            return;
        }

        if (!_isPointerConfinementActive)
        {
            return;
        }

        // The app's own click handling releases Avalonia's implicit capture on
        // button up. The canvas reacquires it, so confinement stays active.
        _pointerConfinementDetail = detail.Trim();
        _droppedPointerEvents = Math.Max(0, droppedEvents);
        RaisePointerConfinementChanged();
    }

    /// <summary>
    /// Observes one real pointer position while a block runs. A position outside
    /// the canvas is an observed confinement failure; a position inside it keeps
    /// the current confinement state. Returns true when confinement is active.
    /// </summary>
    public bool ReportPointerMoved(
        double x,
        double y,
        LabBounds canvas,
        string detail,
        int droppedEvents = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);

        if (_isBlockRunning &&
            _isPointerConfinementActive &&
            !LabPointerConfinementPolicy.Contains(canvas, x, y))
        {
            ReportPointerConfinement(
                false,
                LabPointerConfinementPolicy.DescribeOutside(canvas, x, y),
                droppedEvents);
            return false;
        }

        if (!_isPointerConfinementActive)
        {
            return false;
        }

        _pointerConfinementDetail = detail.Trim();
        _droppedPointerEvents = Math.Max(0, droppedEvents);
        RaisePointerConfinementChanged();
        return true;
    }

    private void OnCrosshairChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(Crosshair));
    }

    private void RaisePointerConfinementChanged()
    {
        OnPropertyChanged(nameof(IsPointerConfinementActive));
        OnPropertyChanged(nameof(DroppedPointerEvents));
        OnPropertyChanged(nameof(HasPointerConfinementWarning));
        OnPropertyChanged(nameof(PointerConfinementWarning));
    }

    /// <summary>
    /// Takes the host activity for a study session or Lab block. A running
    /// input transformation refuses, and the message names it.
    /// </summary>
    private bool TryTakeActivity(string sessionId)
    {
        _activityRefusal = null;

        if (_activityGuard is null)
        {
            return true;
        }

        var reservation = _activityGuard.Acquire(
            HostInputActivity.StudySession,
            sessionId);

        if (!reservation.Acquired)
        {
            _activityRefusal = reservation.Message;
            ErrorMessage = reservation.Message;
            return false;
        }

        _isActivityLeaseHeld = true;
        _activityLeaseSessionId = sessionId;
        _transformationStartsAtBegin = _activityGuard.TransformationStarts;
        _isInputTransformationActive = false;

        return true;
    }

    /// <summary>Frees the host activity for the transformation page.</summary>
    private void ReleaseActivity()
    {
        if (_activityGuard is null ||
            !_isActivityLeaseHeld ||
            _activityLeaseSessionId is not { } sessionId)
        {
            return;
        }

        _activityGuard.Release(HostInputActivity.StudySession, sessionId);
        _isActivityLeaseHeld = false;
        _activityLeaseSessionId = null;
    }

    /// <summary>
    /// Detects a transformation that started during the block, including one
    /// that already stopped. The lease refuses a transformation while a block
    /// runs, so this records the bypass case (an older build or another tool):
    /// the session keeps its rows and is tagged for exclusion.
    /// </summary>
    private void NoteTransformationActivity()
    {
        if (_activityGuard is null || _isInputTransformationActive)
        {
            return;
        }

        // The counter only grows, so a lower reading is a failed or transient
        // read, not evidence of a transformation: never tag on that alone.
        if (_activityGuard.TransformationStarts > _transformationStartsAtBegin ||
            _activityGuard.Read().Activity == HostInputActivity.InputTransformation)
        {
            _isInputTransformationActive = true;
        }
    }

    private void ClearPointerConfinement()
    {
        _isPointerConfinementActive = false;
        _isBlockRunning = false;
        _pointerConfinementDetail = null;
        _pointerConfinementExclusionReason = null;
        _droppedPointerEvents = 0;
        _droppedEchoesAtLastClick = 0;
    }

    /// <summary>
    /// Refuses a plan whose target circles do not fit the fixed canvas. The
    /// message names the required size so the operator can correct the build
    /// instead of silently shrinking the protocol's pixel values.
    /// </summary>
    private void ValidateCanvasForPlan(LabSessionPlan plan)
    {
        if (!plan.Trials.Any())
        {
            return;
        }

        var maxDistance = plan.Trials.Max(x => x.DistancePixels);
        var maxDiameter = plan.Trials.Max(x => x.Target.Radius * 2.0);
        var required = LabCanvasMapping.MinimumCanvasForTargets(
            maxDistance,
            maxDiameter);

        if (_surfaceWidth < required.Width ||
            _surfaceHeight < required.Height)
        {
            throw new InvalidOperationException(
                $"The Lab canvas is {_surfaceWidth:R} x {_surfaceHeight:R}, " +
                $"which is too small for this plan: targets up to " +
                $"{maxDistance:R} px with a {maxDiameter:R} px diameter need " +
                $"at least {required.Width:R} x {required.Height:R}.");
        }

        // Also validated before the host activity is taken, so a plan that
        // cannot run never leaves a lease behind.
        var mapping = new LabCanvasMapping(
            plan.Arena,
            _surfaceWidth,
            _surfaceHeight);

        if (mapping.Scale != 1.0)
        {
            throw new InvalidOperationException(
                $"The Lab canvas mapping scale is {mapping.Scale:R}, but a " +
                "protocol session requires exactly 1.0. Generate the plan at " +
                "the canvas size instead of scaling it.");
        }
    }

    private void BeginSession(
        string sessionId,
        DateTime startedUtc,
        IReadOnlyList<LabTarget> targets,
        LabSessionPlan? plan,
        IReadOnlyList<LabPlannedTrial> plannedTrials,
        IReadOnlyDictionary<int, LabPlannedBlock> plannedBlocks,
        HardwareMetadata? hardware = null)
    {
        var mapping = new LabCanvasMapping(
            plan?.Arena ?? LabBounds.FromSize(_surfaceWidth, _surfaceHeight),
            _surfaceWidth,
            _surfaceHeight);

        if (mapping.Scale != 1.0)
        {
            throw new InvalidOperationException(
                $"The Lab canvas mapping scale is {mapping.Scale:R}, but a " +
                "protocol session requires exactly 1.0. The canvas is " +
                $"{_surfaceWidth:R} x {_surfaceHeight:R} and the plan arena is " +
                $"{mapping.Arena.Width:R} x {mapping.Arena.Height:R}. Generate " +
                "the plan at the canvas size instead of scaling it.");
        }

        _targets.Clear();
        _trials.Clear();
        _plannedTrials.Clear();
        _plannedBlocks.Clear();
        Targets.Clear();

        _canvasMapping = mapping;
        _sessionDisplayScaleFactor = _displayScaleFactor;
        _plan = plan;
        _hardware = hardware;
        ClearPointerConfinement();
        _plannedTrials.AddRange(plannedTrials);

        foreach (var pair in plannedBlocks)
        {
            _plannedBlocks[pair.Key] = pair.Value;
        }

        _lastResult = null;
        _currentIndex = 0;
        _previousEndMs = 0;
        _previousPoint = new LabPoint(
            _surfaceWidth / 2,
            _surfaceHeight / 2);
        _sessionId = sessionId;
        _startedUtc = startedUtc;
        _clock.Restart();
        OnPropertyChanged(nameof(SessionId));

        foreach (var target in targets)
        {
            _targets.Add(target);
            Targets.Add(new LabTargetMarkerViewModel(
                _canvasMapping.MapTarget(target)));
        }

        StatusMessage = string.Empty;
        ErrorMessage = string.Empty;
        OnPropertyChanged(nameof(IsPointerConfinementActive));
        OnPropertyChanged(nameof(DroppedPointerEvents));

        // The first block starts with the session, so confinement failures are
        // evaluated from here until the final target.
        _isBlockRunning = true;
        IsRunning = true;
        OnPropertyChanged(nameof(CurrentTarget));
        OnPropertyChanged(nameof(TargetCount));
        OnPropertyChanged(nameof(BlockCount));
        OnPropertyChanged(nameof(IsProtocolSession));
        OnPropertyChanged(nameof(IsPilotSession));
        RaiseTargetChanged();
        RaiseProgressChanged();
    }

    /// <summary>
    /// Arms the block that holds the current target. A recentre echo that
    /// arrived after the finished block's last click and before this event
    /// belongs to that finished block, so it is flushed onto its last trial.
    /// Echoes reported after this call, including the block-start recentre
    /// echo, are left for the new block's first trial.
    /// </summary>
    public void ArmCurrentBlock()
    {
        if (_trials.Count == 0)
        {
            return;
        }

        var nextBlockIndex = _currentIndex < _plannedTrials.Count
            ? _plannedTrials[_currentIndex].BlockIndex
            : _trials[^1].BlockIndex;

        if (_trials[^1].BlockIndex == nextBlockIndex)
        {
            return;
        }

        UamTrace.Write($"Lab block armed (block {nextBlockIndex + 1}).");
        NoteTransformationActivity();
        FlushPendingEchoesToLastTrial();
    }

    private void FlushPendingEchoesToLastTrial()
    {
        if (_trials.Count == 0)
        {
            return;
        }

        var pending = Math.Max(
            0,
            _droppedPointerEvents - _droppedEchoesAtLastClick);

        if (pending == 0)
        {
            return;
        }

        var last = _trials[^1];
        _trials[^1] = last with
        {
            DroppedEchoes = last.DroppedEchoes + pending
        };
        _droppedEchoesAtLastClick = _droppedPointerEvents;
    }

    /// <summary>
    /// Records one own-cursor click in canvas coordinates. The previous click
    /// is the start point for the next movement, which mirrors continuous aim.
    /// The trajectory is the surface's timestamped samples since the previous
    /// click.
    /// </summary>
    public void RecordClick(
        double x,
        double y,
        IReadOnlyList<LabTrajectoryPoint>? trajectory = null)
    {
        if (!HasCurrentTarget || _service is null)
        {
            return;
        }

        var target = _canvasMapping.MapTarget(_targets[_currentIndex]);
        var dx = x - target.X;
        var dy = y - target.Y;
        var hit = Math.Sqrt(dx * dx + dy * dy) <= target.Radius;

        var endMs = Math.Max(_clock.Elapsed.TotalMilliseconds, 1);

        var planned = _currentIndex < _plannedTrials.Count
            ? _plannedTrials[_currentIndex]
            : null;

        var droppedEchoes = Math.Max(
            0,
            _droppedPointerEvents - _droppedEchoesAtLastClick);
        _droppedEchoesAtLastClick = _droppedPointerEvents;

        var trial = new LabTrial
        {
            Target = target,
            Start = _previousPoint,
            End = new LabPoint(x, y),
            StartMilliseconds = _previousEndMs,
            EndMilliseconds = endMs,
            Hit = hit,
            Trajectory = trajectory?.ToList(),
            DroppedEchoes = droppedEchoes
        };

        if (planned is not null &&
            _plannedBlocks.TryGetValue(planned.BlockIndex, out var block))
        {
            trial = trial with
            {
                Condition = block.Condition,
                StudyPhase = block.StudyPhase,
                IsReturnToBaseline = block.IsReturnToBaseline,
                IsWarmUp = block.IsWarmUp,
                BlockIndex = block.BlockIndex,
                TrialIndex = planned.TrialIndex,
                AppliedGains = block.AppliedGains
            };
        }

        _trials.Add(trial);

        _previousEndMs = endMs;
        _previousPoint = new LabPoint(x, y);
        Targets[_currentIndex].IsHit = hit;
        Targets[_currentIndex].IsReached = true;
        _currentIndex++;

        OnPropertyChanged(nameof(TrialCount));
        OnPropertyChanged(nameof(HitCount));
        OnPropertyChanged(nameof(HitRateText));

        if (_currentIndex >= _targets.Count)
        {
            // Close the block's evaluation window before the session stops
            // running, so the canvas's teardown cannot tag the saved session.
            _isBlockRunning = false;
            IsRunning = false;
            StatusMessage = "All targets completed. Save the session to import it.";
        }
        else
        {
            OnPropertyChanged(nameof(CurrentTarget));
            RaiseTargetChanged();
        }

        RaiseProgressChanged();
    }

    public async Task CompleteSessionAsync(
        CancellationToken cancellationToken = default)
    {
        if (_service is null)
        {
            ErrorMessage = "The UAM Lab service is not configured in this build.";
            return;
        }

        if (_trials.Count == 0)
        {
            ErrorMessage = "Complete at least one target before saving.";
            return;
        }

        if (_isSaving)
        {
            return;
        }

        _isSaving = true;
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;

        // The capture is written now. A block window that is still open (a save
        // before the final target) must not let teardown around the Save button
        // or a focus change tag the session being written.
        _isBlockRunning = false;
        RaiseCommandState();

        try
        {
            // Echoes after the final click have no later trial to receive
            // them; count them on the block that was just completed.
            FlushPendingEchoesToLastTrial();
            NoteTransformationActivity();

            UamTrace.Write(
                $"Lab session save (session {_sessionId}, exclusion " +
                $"{_pointerConfinementExclusionReason ?? "none"}).");

            var capture = new LabSessionCapture
            {
                SessionId = _sessionId,
                GameId = "uam-lab",
                ScenarioId = "2d-flick-grid",
                ParticipantId = _participantId,
                StartedUtc = _startedUtc,
                RandomSeed = _plan?.Seed,
                LatinSquareRow = _plan?.LatinSquareRow,
                StudyId = _plan?.StudyId,
                IsPilot = _plan?.IsPilot ?? false,
                ExclusionReason = _pointerConfinementExclusionReason ??
                    (_isInputTransformationActive
                        ? StudyExclusionReasons.InputTransformationActive
                        : null),
                GainWindowMilliseconds = _plan?.GainWindowMilliseconds,
                Hardware = _hardware,
                Display = new DisplayMetadata
                {
                    CanvasWidthPixels =
                        SurfaceWidth * _sessionDisplayScaleFactor,
                    CanvasHeightPixels =
                        SurfaceHeight * _sessionDisplayScaleFactor
                },
                Trials = _trials.ToList()
            };

            _lastResult = await _service.CompleteAsync(capture, cancellationToken);

            StatusMessage = _lastResult.Import.Outcome == ImportOutcome.Duplicate
                ? "This lab session was already imported; nothing was duplicated."
                : $"Saved {_lastResult.TrialCount} trials " +
                  $"({HitRateText} hits) and imported them into UAM.";

            _clock.Stop();
            IsRunning = false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ErrorMessage = exception.Message;
        }
        finally
        {
            _isSaving = false;
            ReleaseActivity();
            RaiseCommandState();
        }
    }

    /// <summary>
    /// Ends a running session and discards its trials. Nothing is imported and
    /// no exclusion tag is set: there is no data to tag. The block evaluation
    /// window is closed before the canvas tears down, so restoring the cursor
    /// and releasing capture during the abort cannot look like a confinement
    /// failure.
    /// </summary>
    /// <returns>True when a running session was aborted.</returns>
    public bool AbortSession()
    {
        // A capture being written is already on its way to import; aborting
        // it would race the save instead of discarding a live block.
        if (!_isRunning || _isSaving)
        {
            return false;
        }

        var sessionId = _sessionId;

        _isBlockRunning = false;
        Reset();

        StatusMessage = $"Session {sessionId} aborted. Nothing was imported.";

        UamTrace.Write($"Lab session aborted (session {sessionId}).");

        return true;
    }

    public void Reset()
    {
        ReleaseActivity();
        _clock.Reset();
        _targets.Clear();
        _trials.Clear();
        _plannedTrials.Clear();
        _plannedBlocks.Clear();
        _plan = null;
        _hardware = null;
        _sessionCm360 = null;
        _participantId = null;
        ClearPointerConfinement();
        _canvasMapping = LabCanvasMapping.ForCanvas(
            _surfaceWidth,
            _surfaceHeight);
        Targets.Clear();
        _currentIndex = 0;
        _previousEndMs = 0;
        _previousPoint = new LabPoint(
            _surfaceWidth / 2,
            _surfaceHeight / 2);
        _sessionId = string.Empty;
        _lastResult = null;
        IsRunning = false;
        StatusMessage = string.Empty;
        ErrorMessage = string.Empty;

        OnPropertyChanged(nameof(CurrentTarget));
        OnPropertyChanged(nameof(TargetCount));
        OnPropertyChanged(nameof(BlockCount));
        OnPropertyChanged(nameof(IsProtocolSession));
        OnPropertyChanged(nameof(IsPilotSession));
        OnPropertyChanged(nameof(IsPointerConfinementActive));
        OnPropertyChanged(nameof(DroppedPointerEvents));
        OnPropertyChanged(nameof(HasPointerConfinementWarning));
        OnPropertyChanged(nameof(PointerConfinementWarning));
        OnPropertyChanged(nameof(SessionId));
        OnPropertyChanged(nameof(IsScrollLocked));
        OnPropertyChanged(nameof(CanAbortSession));
        RaiseTargetChanged();
        RaiseProgressChanged();
        OnPropertyChanged(nameof(TrialCount));
        OnPropertyChanged(nameof(HitCount));
        OnPropertyChanged(nameof(HitRateText));
    }

    private LabPlannedBlock? CurrentBlock
    {
        get
        {
            if (_currentIndex < 0 || _currentIndex >= _plannedTrials.Count)
            {
                return null;
            }

            return _plannedBlocks.TryGetValue(
                _plannedTrials[_currentIndex].BlockIndex,
                out var block)
                ? block
                : null;
        }
    }

    // ---- Matching the in-game cm/360 ----

    /// <summary>
    /// The flick angles the matched grid uses: the micro and medium
    /// corrections the analysis reports.
    /// </summary>
    public static IReadOnlyList<double> MatchedAngles { get; } = [5, 10, 15];

    /// <summary>
    /// True when the simple grid spawns its targets at the distance the
    /// entered cm/360 needs on the mouse pad. A study protocol plan keeps its
    /// fixed protocol distances, so this option never applies to one.
    /// </summary>
    public bool MatchGameCm360
    {
        get => _matchGameCm360;
        set
        {
            if (SetProperty(ref _matchGameCm360, value))
            {
                RaiseCm360Changed();
            }
        }
    }

    public string MouseDpiText
    {
        get => _mouseDpiText;
        set
        {
            if (SetProperty(ref _mouseDpiText, value ?? string.Empty))
            {
                RaiseCm360Changed();
            }
        }
    }

    public string CmPer360Text
    {
        get => _cmPer360Text;
        set
        {
            if (SetProperty(ref _cmPer360Text, value ?? string.Empty))
            {
                RaiseCm360Changed();
            }
        }
    }

    /// <summary>
    /// The desktop pointer multiplier, read from the OS setting by the user.
    /// 1.0 means Windows pointer speed 6/11.
    /// </summary>
    public string OsMultiplierText
    {
        get => _osMultiplierText;
        set
        {
            if (SetProperty(ref _osMultiplierText, value ?? string.Empty))
            {
                RaiseCm360Changed();
            }
        }
    }

    /// <summary>
    /// What the next matched session will do, in real centimetres and canvas
    /// pixels. A radius that would leave the canvas is clamped and says so.
    /// </summary>
    public string MatchGameCm360Detail
    {
        get
        {
            if (!_matchGameCm360)
            {
                return "Off: targets spawn 70 px and 150 px from the centre.";
            }

            if (!TryReadCm360(out var calibration, out var error))
            {
                return error;
            }

            var parts = MatchedAngles.Select(angle =>
            {
                var wanted = calibration.CanvasPixels(angle);
                var used = Math.Min(wanted, MaxMatchedRadius);
                var centimetres = calibration.PhysicalCentimetresForPixels(used);
                var clamped = wanted > used ? " (clamped to fit the canvas)" : string.Empty;

                return $"{angle:0.#}° = {centimetres:0.0} cm = {used:0} px{clamped}";
            });

            return string.Join(" · ", parts);
        }
    }

    public bool HasMatchedTargetDetail =>
        _sessionCm360 is not null && CurrentTarget is not null;

    /// <summary>
    /// The physical distance the current target asks for, shown beside the
    /// session stats so the drill can be compared with in-game muscle memory.
    /// </summary>
    public string CurrentTargetDistanceText
    {
        get
        {
            if (_sessionCm360 is not { } calibration ||
                CurrentTarget is not { } target)
            {
                return string.Empty;
            }

            var angle = MatchedAngles[_currentIndex % MatchedAngles.Count];
            var dx = target.X - _surfaceWidth / 2;
            var dy = target.Y - _surfaceHeight / 2;
            var centimetres = calibration.PhysicalCentimetresForPixels(
                Math.Sqrt(dx * dx + dy * dy));

            return $"{angle:0.#}° in game · {centimetres:0.0} cm on the pad";
        }
    }

    private double MaxMatchedRadius =>
        Math.Min(_surfaceWidth, _surfaceHeight) / 2 - TargetRadius - MatchedEdgeMargin;

    private double MatchedRadius(Cm360Calibration calibration, int index)
    {
        var angle = MatchedAngles[index % MatchedAngles.Count];

        return Math.Clamp(calibration.CanvasPixels(angle), 0, MaxMatchedRadius);
    }

    private bool TryReadCm360(
        out Cm360Calibration calibration,
        out string error)
    {
        calibration = new Cm360Calibration { Dpi = 0, CmPer360 = 0 };
        error = string.Empty;

        if (!TryParseNumber(MouseDpiText, out var dpi) ||
            !TryParseNumber(CmPer360Text, out var cmPer360) ||
            !TryParseNumber(OsMultiplierText, out var multiplier))
        {
            error = "Enter numbers for the mouse DPI, the game cm/360 and the " +
                "OS pointer multiplier.";
            return false;
        }

        var candidate = new Cm360Calibration
        {
            Dpi = dpi,
            CmPer360 = cmPer360,
            OsMultiplier = multiplier
        };

        try
        {
            candidate.Validate();
        }
        catch (ArgumentOutOfRangeException exception)
        {
            error = exception.Message;
            return false;
        }

        calibration = candidate;
        return true;
    }

    private static bool TryParseNumber(string? text, out double value)
    {
        return double.TryParse(
                   text,
                   NumberStyles.Float,
                   CultureInfo.InvariantCulture,
                   out value) ||
               double.TryParse(
                   text,
                   NumberStyles.Float,
                   CultureInfo.CurrentCulture,
                   out value);
    }

    private void RaiseCm360Changed()
    {
        OnPropertyChanged(nameof(MatchGameCm360Detail));
        OnPropertyChanged(nameof(HasMatchedTargetDetail));
        OnPropertyChanged(nameof(CurrentTargetDistanceText));
    }

    private double _previousEndMs;

    private void RaiseTargetChanged()
    {
        OnPropertyChanged(nameof(CurrentTarget));
        OnPropertyChanged(nameof(CurrentMappedTarget));
        OnPropertyChanged(nameof(CurrentTargetX));
        OnPropertyChanged(nameof(CurrentTargetY));
        OnPropertyChanged(nameof(CurrentTargetDiameter));
        OnPropertyChanged(nameof(CurrentTargetLeft));
        OnPropertyChanged(nameof(CurrentTargetTop));
        OnPropertyChanged(nameof(HasCurrentTarget));
        OnPropertyChanged(nameof(IsComplete));
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(CurrentConditionLabel));
        OnPropertyChanged(nameof(CurrentGainLabel));
        OnPropertyChanged(nameof(CurrentAppliedGains));
        OnPropertyChanged(nameof(CurrentGainWindowMilliseconds));
        OnPropertyChanged(nameof(IsConditionVisible));
        OnPropertyChanged(nameof(IsGainValuesVisible));
        OnPropertyChanged(nameof(CurrentBlockNumber));
        OnPropertyChanged(nameof(CurrentTargetDistanceText));
        OnPropertyChanged(nameof(HasMatchedTargetDetail));
        RaiseCommandState();
    }

    private void RaiseProgressChanged()
    {
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(TargetCount));
        OnPropertyChanged(nameof(CurrentBlockNumber));
        OnPropertyChanged(nameof(IsComplete));
        OnPropertyChanged(nameof(IsIdle));
        RaiseCommandState();
    }

    private void RaiseCommandState()
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanComplete));
        StartCommand.RaiseCanExecuteChanged();
        CompleteCommand.RaiseCanExecuteChanged();
        ResetCommand.RaiseCanExecuteChanged();
        AbortCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>One canvas target and whether it has been reached.</summary>
public sealed class LabTargetMarkerViewModel : ObservableObject
{
    private bool _isHit;
    private bool _isReached;

    public LabTargetMarkerViewModel(LabTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        Index = target.Index;
        X = target.X;
        Y = target.Y;
        Radius = target.Radius;
    }

    public int Index { get; }

    public double X { get; }

    public double Y { get; }

    public double Radius { get; }

    public bool IsHit
    {
        get => _isHit;
        set => SetProperty(ref _isHit, value);
    }

    public bool IsReached
    {
        get => _isReached;
        set => SetProperty(ref _isReached, value);
    }
}
