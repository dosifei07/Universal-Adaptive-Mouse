using UAM.Application;
using UAM.Core.Models;
using UAM.Data;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol sections 3.2-3.5, 5 and 13.1: the Integrations page can plan and
/// start instrument check, calibration and experimental sessions, consent is
/// required only for adjusted conditions, acceleration Enabled blocks a session
/// and Unknown needs an attestation, experimental sessions stay blind, and
/// calibration data reaches the store tagged uam-v0.4 only through the normal
/// import path.
/// </summary>
public sealed class StudySessionViewModelTests : IDisposable
{
    private const long Seed = 20261130;

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-study-panel-tests",
        Guid.NewGuid().ToString("N"));

    private readonly ImportService _importService;

    public StudySessionViewModelTests()
    {
        Directory.CreateDirectory(_directory);

        _importService = new ImportService(
            new TrainingStoreFactory(Path.Combine(_directory, "uam.db")));
    }

    private static readonly LabGainSet FrozenGains = new()
    {
        GlobalGain = 1.0,
        DirectionalGains = Enumerable.Range(0, 8)
            .ToDictionary(x => x, x => 1.0 + x * 0.01),
        SpeedGains = Enum.GetValues<SpeedBand>()
            .ToDictionary(x => x, x => 1.0 - ((int)x + 1) * 0.01)
    };

    private static LabSessionGeneratorOptions Options() => new()
    {
        TrialsPerBlock = 16,
        WarmUpTrials = 8,
        DistancesPixels = [100, 200],
        Seed = Seed
    };

    private StudySessionViewModel Create(
        PointerAccelerationState acceleration = PointerAccelerationState.Disabled,
        LabGainSet? gains = null)
    {
        var lab = new LabViewModel(
            new LabSessionService(_importService),
            new StubProbe(acceleration));

        return new StudySessionViewModel(
            lab,
            Options(),
            gains ?? FrozenGains,
            new StubProbe(acceleration),
            seedSource: () => Seed);
    }

    private static void SelectPlan(
        StudySessionViewModel study,
        StudySessionKind kind)
    {
        study.SelectedPlanType = study.PlanTypes.Single(x => x.Kind == kind);
    }

    private static void ClickAll(LabViewModel lab)
    {
        var total = lab.TargetCount;

        for (var index = 0; index < total; index++)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }
    }

    [Fact]
    public void PlanTypes_AreTheThreeProtocolPhases()
    {
        var study = Create();

        Assert.Equal(
            [StudySessionKind.InstrumentCheck, StudySessionKind.Calibration,
                StudySessionKind.Experimental],
            study.PlanTypes.Select(x => x.Kind).OrderBy(x => x).ToList());
    }

    [Fact]
    public void OnlyExperimentalSessionsNeedConsent()
    {
        var study = Create();

        Assert.Equal(StudySessionKind.Experimental, study.Kind);
        Assert.True(study.RequiresConsent);

        SelectPlan(study, StudySessionKind.Calibration);
        Assert.False(study.RequiresConsent);

        SelectPlan(study, StudySessionKind.InstrumentCheck);
        Assert.False(study.RequiresConsent);
    }

    [Fact]
    public void Start_RequiresAParticipantId()
    {
        var study = Create();
        study.ParticipantConsented = true;

        study.Start();

        Assert.True(study.HasError);
        Assert.Contains("participant id", study.ErrorMessage);
        Assert.False(study.Lab.IsRunning);
    }

    [Fact]
    public void ExperimentalStart_NeedsPerSessionConsent()
    {
        var study = Create();
        study.ParticipantId = "participant-1";

        study.Start();

        Assert.Contains("consent", study.ErrorMessage);
        Assert.False(study.Lab.IsRunning);

        study.ParticipantConsented = true;
        study.Start();

        Assert.False(study.HasError);
        Assert.True(study.IsRunning);
        Assert.True(study.Lab.IsProtocolSession);
    }

    [Fact]
    public void CalibrationStart_DoesNotNeedConsent()
    {
        var study = Create();
        SelectPlan(study, StudySessionKind.Calibration);
        study.ParticipantId = "participant-1";

        study.Start();

        Assert.False(study.HasError);
        Assert.True(study.Lab.IsRunning);
        Assert.True(study.Lab.IsProtocolSession);
    }

    [Fact]
    public void UnknownAcceleration_RequiresARecordedAttestation()
    {
        var study = Create(PointerAccelerationState.Unknown);
        SelectPlan(study, StudySessionKind.Calibration);
        study.ParticipantId = "participant-1";

        Assert.True(study.RequiresAttestation);

        study.Start();

        Assert.Contains("attestation", study.ErrorMessage);
        Assert.False(study.Lab.IsRunning);

        study.AccelerationAttestationText =
            "Participant confirmed OS pointer acceleration is off.";

        study.Start();

        Assert.False(study.HasError);
        Assert.True(study.Lab.IsRunning);
    }

    [Fact]
    public async Task UnknownAcceleration_RecordsTheAttestationOnTheCapture()
    {
        var study = Create(PointerAccelerationState.Unknown);
        SelectPlan(study, StudySessionKind.Calibration);
        study.ParticipantId = "participant-1";
        study.AccelerationAttestationText = "Confirmed off.";
        study.Start();

        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        Assert.False(study.Lab.HasError);

        var hardware = study.Lab.LastResult!.Document.Hardware!;

        Assert.Equal(PointerAccelerationState.Unknown, hardware.PointerAcceleration);
        Assert.Equal("Confirmed off.", hardware.AccelerationAttestation!.Wording);
        Assert.Equal(
            InputSources.UiPointerPosition,
            hardware.InputSource);
    }

    [Fact]
    public void EnabledAcceleration_BlocksTheSessionEvenWithAnAttestation()
    {
        var study = Create(PointerAccelerationState.Enabled);
        SelectPlan(study, StudySessionKind.Calibration);
        study.ParticipantId = "participant-1";
        study.AccelerationAttestationText = "Confirmed off.";

        Assert.True(study.IsAccelerationBlocked);
        Assert.False(study.RequiresAttestation);

        study.Start();

        Assert.True(study.HasError);
        Assert.Contains("section 5", study.ErrorMessage);
        Assert.False(study.Lab.IsRunning);
    }

    [Fact]
    public void ExperimentalSession_HidesTheConditionAndTheGains()
    {
        var study = Create();
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;
        study.Start();

        Assert.True(study.Lab.IsRunning);
        Assert.False(study.IsConditionVisible);
        Assert.False(study.IsGainValuesVisible);
        Assert.Equal(string.Empty, study.ConditionLabel);
        Assert.Equal(string.Empty, study.GainText);
    }

    [Fact]
    public void CalibrationSession_StillShowsItsCondition()
    {
        var study = Create();
        SelectPlan(study, StudySessionKind.Calibration);
        study.ParticipantId = "participant-1";
        study.Start();

        Assert.True(study.IsConditionVisible);
        Assert.Equal("A", study.ConditionLabel);
    }

    [Fact]
    public void Progress_ReportsBlockXOfY()
    {
        var study = Create();
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;

        Assert.Equal("Not started", study.ProgressText);

        study.Start();

        Assert.Equal(6, study.Lab.BlockCount);
        Assert.Equal("block 1 of 6", study.ProgressText);

        for (var index = 0; index < 8; index++)
        {
            study.Lab.RecordClick(
                study.Lab.CurrentTargetX,
                study.Lab.CurrentTargetY);
        }

        Assert.Equal("block 2 of 6", study.ProgressText);
    }

    [Fact]
    public async Task ExperimentalSession_UsesTheCounterbalancedRow()
    {
        var study = Create();
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;
        Assert.Equal(4, study.SessionNumbers.Count);

        study.SelectedSessionNumber = 2;
        study.Start();
        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        var expected = LabSessionGenerator
            .PlanParticipantSessions(Seed)[1];

        Assert.False(study.Lab.HasError);

        var result = study.Lab.LastResult!;

        Assert.Equal(6, result.Documents.Count);
        Assert.All(
            result.Documents,
            document => Assert.Equal(
                expected.LatinSquareRow,
                document.LatinSquareRow));
        Assert.Equal(
            expected.IncludesNegativeControl,
            result.Documents.Any(x => x.Condition == StudyCondition.N));
    }

    [Fact]
    public void ExperimentalStart_NeedsFrozenCalibrationGains()
    {
        var study = new StudySessionViewModel(
            new LabViewModel(
                new LabSessionService(_importService),
                new StubProbe(PointerAccelerationState.Disabled)),
            Options(),
            calibrationGains: null,
            probe: new StubProbe(PointerAccelerationState.Disabled),
            seedSource: () => Seed);
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;

        study.Start();

        Assert.True(study.HasError);
        Assert.Contains("frozen", study.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(study.Lab.IsRunning);
    }

    [Fact]
    public async Task Abort_DiscardsTheSessionWithoutImporting()
    {
        var study = Create();
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;
        study.Start();

        study.Lab.RecordClick(
            study.Lab.CurrentTargetX,
            study.Lab.CurrentTargetY);

        study.Abort();

        Assert.False(study.IsRunning);
        Assert.False(study.Lab.IsRunning);
        Assert.Equal(0, study.Lab.TrialCount);
        Assert.Null(study.Lab.LastResult);
        Assert.Contains("aborted", study.StatusMessage);

        await using var store = new TrainingStore(
            Path.Combine(_directory, "uam.db"));
        await store.InitializeAsync();

        Assert.Empty(await store.GetSessionsAsync());
    }

    [Fact]
    public async Task Calibration_ImportsTaggedStudyDataThroughTheNormalPath()
    {
        var study = Create();
        SelectPlan(study, StudySessionKind.Calibration);
        study.ParticipantId = "participant-1";

        study.Start();
        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        Assert.False(study.Lab.HasError);

        var result = study.Lab.LastResult!;

        Assert.Equal(2, result.Documents.Count);
        Assert.All(result.Documents, document =>
        {
            Assert.Equal(StudyIds.UamV04, document.StudyId);
            Assert.Equal(StudyPhase.Calibration, document.StudyPhase);
            Assert.Equal(StudyCondition.A, document.Condition);
            Assert.True(document.AppliedGains!.IsNeutral());
            Assert.Equal(
                MotionGainTransform.DefaultWindowMilliseconds,
                document.GainWindowMilliseconds);
        });

        await using var store = new TrainingStore(
            Path.Combine(_directory, "uam.db"));
        await store.InitializeAsync();

        var session = Assert.Single(await store.GetSessionsAsync());

        Assert.Equal(StudyIds.UamV04, session.StudyId);
    }

    [Fact]
    public async Task InstrumentCheck_ImportsTheTwoCalibrationGainBlocks()
    {
        var study = Create();
        SelectPlan(study, StudySessionKind.InstrumentCheck);
        study.ParticipantId = "participant-1";

        study.Start();

        Assert.Equal(2, study.Lab.BlockCount);
        Assert.False(study.RequiresConsent);

        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        var documents = study.Lab.LastResult!.Documents;

        Assert.Equal(2, documents.Count);
        Assert.All(
            documents,
            document => Assert.Equal(
                StudyPhase.InstrumentCheck,
                document.StudyPhase));
        Assert.Equal(
            [0.90, 1.10],
            documents
                .Select(x => Math.Round(x.AppliedGains!.GlobalGain, 2))
                .OrderBy(x => x)
                .ToList());
    }

    [Fact]
    public void IntegrationsPage_ExposesTheStudyPanelNextToThePlainLabTask()
    {
        var vm = new IntegrationsViewModel();

        Assert.NotNull(vm.Study);
        Assert.Equal(3, vm.Study.PlanTypes.Count);
        Assert.Same(vm.Lab, vm.Study.Lab);
    }

    private sealed class StubProbe(PointerAccelerationState state)
        : IPointerAccelerationProbe
    {
        public PointerAccelerationState Read() => state;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may briefly hold the file; temp output is disposable.
        }
    }
}
