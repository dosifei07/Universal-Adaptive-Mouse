using System.Security.Cryptography;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol sections 3.2-3.5, 5, 13.1 and 14.8: the Integrations page can plan
/// and start instrument check, calibration and experimental sessions. An
/// experimental session starts only with the freezer's stored gains and a
/// matching registration marker, pilot rehearsal is reachable only before a
/// marker exists and tags everything it produces, consent is required only for
/// adjusted conditions, acceleration Enabled blocks a session and Unknown needs
/// an attestation, experimental sessions stay blind, and calibration data
/// reaches the store tagged uam-v0.4 only through the normal import path.
/// </summary>
public sealed class StudySessionViewModelTests : IDisposable
{
    private const long Seed = 20261130;

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-study-panel-tests",
        Guid.NewGuid().ToString("N"));

    private readonly ImportService _importService;

    private int _markers;

    public StudySessionViewModelTests()
    {
        Directory.CreateDirectory(_directory);

        _importService = new ImportService(
            new TrainingStoreFactory(Path.Combine(_directory, "uam.db")));
    }

    private static readonly LabGainSet FrozenGainValues = new()
    {
        GlobalGain = 1.0,
        DirectionalGains = Enumerable.Range(0, 8)
            .ToDictionary(x => x, x => 1.0 + x * 0.01),
        SpeedGains = Enum.GetValues<SpeedBand>()
            .ToDictionary(x => x, x => 1.0 - ((int)x + 1) * 0.01)
    };

    private static readonly LabGainSet PilotGainValues = new()
    {
        GlobalGain = 1.0,
        DirectionalGains = Enumerable.Range(0, 8)
            .ToDictionary(x => x, x => 1.0 + x * 0.02),
        SpeedGains = Enum.GetValues<SpeedBand>()
            .ToDictionary(x => x, x => 1.0 - ((int)x + 1) * 0.02)
    };

    private static LabSessionGeneratorOptions Options() => new()
    {
        TrialsPerBlock = 16,
        WarmUpTrials = 8,
        DistancesPixels = [100, 200],
        Seed = Seed
    };

    /// <summary>Writes a marker file and loads it the way the app does.</summary>
    private StudyRegistration Registration(
        string? protocolBody = null)
    {
        var name = $"marker-{++_markers}";
        var directory = Path.Combine(_directory, name);

        Directory.CreateDirectory(directory);

        var protocol = Path.Combine(directory, "v0.4-protocol.md");

        File.WriteAllText(protocol, protocolBody ?? $"# protocol {name}\n");

        var protocolHash = Convert.ToHexStringLower(
            SHA256.HashData(File.ReadAllBytes(protocol)));
        var dummy = new string('a', 64);
        var path = Path.Combine(directory, "v0.4-registration.json");

        File.WriteAllText(
            path,
            $$"""
            {
              "studyId": "uam-v0.4",
              "registeredAtUtc": "2026-11-01T00:00:00Z",
              "registrationCommit": "{{name}}",
              "protocolSha256": "{{protocolHash}}",
              "thresholdsSha256": "{{dummy}}",
              "analysisScriptSha256": "{{dummy}}",
              "analysisConfigSha256": "{{dummy}}",
              "fixturesSha256": { "fixtures/a.json": "{{dummy}}" }
            }
            """);

        return StudyRegistrationFile.Load(path);
    }

    private static FrozenLabGains Frozen(StudyRegistration marker) => new()
    {
        Gains = FrozenGainValues,
        GainsHash = FrozenGainValues.ComputeHash(),
        Inputs = new LabGainFreezeInputs
        {
            StudyId = StudyIds.UamV04,
            SessionCount = 2,
            SessionIds = ["cal-a", "cal-b"],
            ObservationCount = 20,
            RegistrationFileHash = marker.FileHash
        }
    };

    private static PilotLabGains Pilot() => new()
    {
        Gains = PilotGainValues,
        SessionIds = ["cal-a", "cal-b"],
        ObservationCount = 20
    };

    private StudySessionViewModel CreateRaw(
        PointerAccelerationState acceleration,
        FrozenLabGains? frozen,
        PilotLabGains? pilot,
        Func<StudyRegistration?> registrationSource,
        string? frozenGainsPath = null,
        string? pilotGainsPath = null)
    {
        var lab = new LabViewModel(
            new LabSessionService(_importService),
            new StubProbe(acceleration));

        return new StudySessionViewModel(
            lab,
            new StubStudySessionAttemptService(),
            Options(),
            frozen,
            new StubProbe(acceleration),
            seedSource: () => Seed,
            pilotGains: pilot,
            registrationSource: registrationSource,
            frozenGainsPath: frozenGainsPath,
            pilotGainsPath: pilotGainsPath);
    }

    private StudySessionViewModel Create(
        PointerAccelerationState acceleration = PointerAccelerationState.Disabled)
    {
        var marker = Registration();

        return CreateRaw(
            acceleration,
            Frozen(marker),
            Pilot(),
            () => marker);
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

    private static LabSessionCapture PilotCapture() => new()
    {
        SessionId = "pilot-session",
        ParticipantId = "participant-1",
        StudyId = StudyIds.UamV04,
        StudyPhase = StudyPhase.Experimental,
        Condition = StudyCondition.A,
        IsPilot = true,
        Hardware = new HardwareMetadata
        {
            PointerAcceleration = PointerAccelerationState.Disabled
        },
        Trials =
        [
            new LabTrial
            {
                Target = new LabTarget
                {
                    Index = 0,
                    X = 100,
                    Y = 100,
                    Radius = 13
                },
                Start = new LabPoint(0, 0),
                End = new LabPoint(100, 100),
                StartMilliseconds = 0,
                EndMilliseconds = 200,
                Hit = true
            }
        ]
    };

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
        Assert.Equal(12, study.SessionNumbers.Count);

        study.SelectedSessionNumber = 2;
        study.Start();
        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        var expected = LabSessionGenerator
            .PlanParticipantSessions(
                LabSessionGenerator.ParticipantScheduleSeed("participant-1"))[1];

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
    public void ExperimentalStart_WithoutAFrozenGainSet_NamesTheMissingGainSet()
    {
        var marker = Registration();
        var study = CreateRaw(
            PointerAccelerationState.Disabled,
            frozen: null,
            pilot: Pilot(),
            registrationSource: () => marker);
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;

        study.Start();

        Assert.True(study.HasError);
        Assert.Contains("No frozen gain set", study.ErrorMessage);
        Assert.False(study.Lab.IsRunning);
    }

    [Fact]
    public void ExperimentalStart_WithoutARegistrationMarker_NamesTheMarker()
    {
        var marker = Registration();
        var study = CreateRaw(
            PointerAccelerationState.Disabled,
            Frozen(marker),
            pilot: null,
            registrationSource: () => null);
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;

        study.Start();

        Assert.True(study.HasError);
        Assert.Contains("No registration marker", study.ErrorMessage);
        Assert.False(study.Lab.IsRunning);
    }

    [Fact]
    public void ExperimentalStart_WithADifferentMarker_NamesTheHashMismatch()
    {
        var frozenMarker = Registration("# protocol a\n");
        var currentMarker = Registration("# protocol b\n");
        var study = CreateRaw(
            PointerAccelerationState.Disabled,
            Frozen(frozenMarker),
            pilot: null,
            registrationSource: () => currentMarker);
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;

        study.Start();

        Assert.True(study.HasError);
        Assert.Contains("Registration marker hash mismatch", study.ErrorMessage);
        Assert.Contains(currentMarker.FileHash[..8], study.ErrorMessage);
        Assert.False(study.Lab.IsRunning);
    }

    [Fact]
    public void Start_IsGatedOnTheRequirementChecklist()
    {
        var study = Create();

        // The Lab service and gain set are ready; the participant details are not.
        Assert.True(study.HasMissingRequirements);
        Assert.False(study.CanStartSession);
        Assert.False(study.StartCommand.CanExecute(null));
        Assert.Contains(study.Requirements, x => !x.IsMet && x.Label.Contains("Participant id"));
        Assert.Contains(study.Requirements, x => !x.IsMet && x.Label.Contains("consent"));
        Assert.Contains(study.Requirements, x => x.IsMet && x.Label.Contains("Gain set"));

        study.ParticipantId = "participant-1";

        // Consent is still outstanding, so Start stays disabled.
        Assert.False(study.CanStartSession);

        study.ParticipantConsented = true;

        Assert.False(study.HasMissingRequirements);
        Assert.True(study.CanStartSession);
        Assert.True(study.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task ExperimentalStart_WithAMatchingGainSet_UsesTheFrozenGains()
    {
        var study = Create();
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;

        Assert.Contains("frozen gains", study.GainSourceText);

        study.Start();

        Assert.False(study.HasError);
        Assert.True(study.IsRunning);
        Assert.False(study.Lab.IsPilotSession);
        Assert.False(study.ShowsPilotLabel);

        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        Assert.False(study.Lab.HasError);

        var document = study.Lab.LastResult!.Documents
            .Single(x => x.Condition == StudyCondition.D);

        foreach (var pair in FrozenGainValues.DirectionalGains)
        {
            Assert.Equal(
                pair.Value,
                document.AppliedGains!.DirectionalGains[pair.Key],
                10);
        }

        foreach (var pair in FrozenGainValues.SpeedGains)
        {
            Assert.Equal(
                pair.Value,
                document.AppliedGains!.SpeedGains[pair.Key],
                10);
        }
    }

    [Fact]
    public void PilotMode_IsUnavailableOnceARegistrationMarkerExists()
    {
        var study = Create();

        Assert.True(study.HasRegistrationMarker);
        Assert.False(study.CanEnterPilotMode);

        study.IsPilotMode = true;

        Assert.False(study.IsPilotMode);
        Assert.False(study.ShowsPilotLabel);
        Assert.DoesNotContain("pilot", study.GainSourceText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WithAMarkerPresent_TheStartStillTakesTheHashCheck()
    {
        // Pilot mode cannot stand in for the frozen gains once registered.
        var frozenMarker = Registration("# protocol a\n");
        var currentMarker = Registration("# protocol b\n");
        var study = CreateRaw(
            PointerAccelerationState.Disabled,
            Frozen(frozenMarker),
            Pilot(),
            () => currentMarker);

        study.IsPilotMode = true;
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;

        study.Start();

        Assert.Contains("Registration marker hash mismatch", study.ErrorMessage);
        Assert.False(study.Lab.IsRunning);
    }

    [Fact]
    public void PilotMode_WithoutAMarker_StartsALabelledSession()
    {
        var study = CreateRaw(
            PointerAccelerationState.Disabled,
            frozen: null,
            pilot: Pilot(),
            registrationSource: () => null);

        Assert.False(study.HasRegistrationMarker);
        Assert.True(study.CanEnterPilotMode);
        Assert.Equal("PILOT, not study data", study.PilotWarning);

        study.IsPilotMode = true;

        Assert.True(study.IsPilotMode);
        Assert.True(study.ShowsPilotLabel);
        Assert.Contains(
            "pilot",
            study.GainSourceText,
            StringComparison.OrdinalIgnoreCase);

        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;
        study.Start();

        Assert.False(study.HasError);
        Assert.True(study.IsRunning);
        Assert.True(study.Lab.IsPilotSession);
        Assert.True(study.ShowsPilotLabel);
        Assert.Contains("PILOT", study.StatusMessage);
    }

    [Fact]
    public void PilotMode_StaysLabelledAndCannotBeToggledDuringTheSession()
    {
        var study = CreateRaw(
            PointerAccelerationState.Disabled,
            frozen: null,
            pilot: Pilot(),
            registrationSource: () => null);
        study.IsPilotMode = true;
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;
        study.Start();

        study.IsPilotMode = false;

        Assert.True(study.IsPilotMode);
        Assert.True(study.ShowsPilotLabel);
        Assert.Equal("PILOT, not study data", study.PilotWarning);
    }

    [Fact]
    public void PilotMode_IsClearedWhenThePlanIsNotExperimental()
    {
        var study = CreateRaw(
            PointerAccelerationState.Disabled,
            frozen: null,
            pilot: Pilot(),
            registrationSource: () => null);
        study.IsPilotMode = true;

        SelectPlan(study, StudySessionKind.Calibration);

        Assert.False(study.IsPilotMode);
        Assert.False(study.ShowsPilotLabel);
        Assert.False(study.CanEnterPilotMode);
    }

    [Fact]
    public async Task PilotSession_IsRejectedByStudyImportAndStoresNothing()
    {
        var study = CreateRaw(
            PointerAccelerationState.Disabled,
            frozen: null,
            pilot: Pilot(),
            registrationSource: () => null);
        study.IsPilotMode = true;
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;
        study.Start();

        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        Assert.True(study.Lab.HasError);
        Assert.Contains(
            "pilot",
            study.Lab.ErrorMessage,
            StringComparison.OrdinalIgnoreCase);
        Assert.Null(study.Lab.LastResult);

        await using var store = new TrainingStore(
            Path.Combine(_directory, "uam.db"));
        await store.InitializeAsync();

        Assert.Empty(await store.GetSessionsAsync());
    }

    [Fact]
    public async Task PilotSession_UnderAStudyStudyId_IsStillRejectedByImport()
    {
        // The pilot tag, not the study id, decides: a pilot document that
        // claims uam-v0.4 must never enter the study data.
        var document = new LabSessionEngine().BuildDocument(PilotCapture());

        Assert.True(document.IsPilot);
        Assert.Equal(StudyIds.UamV04, document.StudyId);
        Assert.Equal(StudyPhase.Experimental, document.StudyPhase);

        var json = TrainingDocumentJson.Serialize(document);

        Assert.Contains("\"isPilot\": true", json);

        var exception = await Assert.ThrowsAsync<PilotDataImportException>(
            () => _importService.ImportContentAsync(json));

        Assert.Contains(
            "pilot",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        await using var store = new TrainingStore(
            Path.Combine(_directory, "uam.db"));
        await store.InitializeAsync();

        Assert.Empty(await store.GetSessionsAsync());
    }

    [Fact]
    public void Abort_ClearsThePointerConfinementWarning()
    {
        var study = Create();
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;
        study.Start();

        study.Lab.ReportPointerConfinement(
            isActive: false,
            detail: "Wayland does not expose an X11 pointer warp.");

        Assert.True(study.HasPointerConfinementWarning);

        study.Abort();

        Assert.False(study.IsRunning);
        Assert.False(study.HasPointerConfinementWarning);
        Assert.Empty(study.PointerConfinementWarning);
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
            Assert.False(document.IsPilot);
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
        Assert.All(documents, document => Assert.False(document.IsPilot));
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
        var vm = new IntegrationsViewModel(
            null,
            null,
            new StubStudySessionAttemptService());

        Assert.NotNull(vm.Study);
        Assert.Equal(3, vm.Study.PlanTypes.Count);
        Assert.Same(vm.Lab, vm.Study.Lab);
    }

    [Fact]
    public void ExperimentalGainSource_ShowsTheFilePathThatWasLoaded()
    {
        var marker = Registration();
        var study = CreateRaw(
            PointerAccelerationState.Disabled,
            Frozen(marker),
            Pilot(),
            () => marker,
            frozenGainsPath: "/repo/docs/research/v0.4-frozen-gains.json",
            pilotGainsPath: "/repo/docs/research/v0.4-pilot-gains.json");

        Assert.Contains(
            "/repo/docs/research/v0.4-frozen-gains.json",
            study.GainSourceText,
            StringComparison.Ordinal);
    }

    [Fact]
    public void IntegrationsPage_PassesTheLoadedGainsToTheStudyPanel()
    {
        // The composition root loads the freezer's files and hands them to the
        // panel; this is the seam that wiring uses.
        var marker = Registration();
        var vm = new IntegrationsViewModel(
            null,
            null,
            new StubStudySessionAttemptService(),
            Frozen(marker),
            Pilot(),
            () => marker);

        Assert.True(vm.Study.HasRegistrationMarker);
        Assert.Contains("frozen gains", vm.Study.GainSourceText);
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
