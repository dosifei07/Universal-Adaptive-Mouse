using System.Text.Json;
using UAM.Application;
using UAM.Core.Models;
using UAM.Data;
using UAM.Desktop.ViewModels;
using UAM.Input;

namespace UAM.Desktop.Tests;

/// <summary>
/// A study session and an input transformation must never overlap. A hook
/// scaling movement under a running block would corrupt the data with no tag,
/// so the panel refuses while a transformation runs and the transformation
/// refuses while a block runs. A session that nonetheless ran during a
/// transformation carries the input-transformation-active tag.
/// </summary>
public sealed class StudyInputGuardTests : IDisposable
{
    private const long Seed = 20261201;

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-study-input-guard-tests",
        Guid.NewGuid().ToString("N"));

    private readonly ImportService _importService;

    private string LeasePath =>
        Path.Combine(_directory, FileHostActivityGuard.FileName);

    public StudyInputGuardTests()
    {
        Directory.CreateDirectory(_directory);

        _importService = new ImportService(
            new TrainingStoreFactory(Path.Combine(_directory, "uam.db")));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static LabSessionGeneratorOptions Options() => new()
    {
        TrialsPerBlock = 16,
        WarmUpTrials = 8,
        DistancesPixels = [100, 200],
        Seed = Seed
    };

    private FileHostActivityGuard Guard() => new(LeasePath);

    private LabViewModel CreateLab() => new(
        new LabSessionService(_importService),
        new StubProbe(PointerAccelerationState.Disabled),
        activityGuard: Guard());

    private StudySessionViewModel CreateStudy(
        LabViewModel lab,
        FrozenLabGains? frozen = null,
        PilotLabGains? pilot = null) => new(
        lab,
        new StubStudySessionAttemptService(),
        Options(),
        frozen,
        new StubProbe(PointerAccelerationState.Disabled),
        seedSource: () => Seed,
        pilotGains: pilot,
        registrationSource: () => null,
        activityGuard: Guard());

    private static void SelectPlan(StudySessionViewModel study, StudySessionKind kind)
    {
        study.SelectedPlanType = study.PlanTypes.Single(x => x.Kind == kind);
    }

    [Fact]
    public void CalibrationNeedsNoGainSet()
    {
        // The checklist lists the gain rows only for experimental sessions.
        // Calibration and the instrument check are what produce the gains, so
        // requiring a gain set there would lock the study before it starts.
        var study = CreateStudy(CreateLab());
        study.ParticipantId = "participant-1";
        SelectPlan(study, StudySessionKind.Calibration);

        Assert.DoesNotContain(
            study.Requirements,
            x => x.Label.Contains("gain", StringComparison.OrdinalIgnoreCase));
        Assert.True(study.CanStartSession);
    }

    [Fact]
    public async Task CalibrationStartsWithNoGainFilesPresent()
    {
        var lab = CreateLab();
        var study = CreateStudy(lab);
        study.ParticipantId = "participant-1";
        SelectPlan(study, StudySessionKind.Calibration);

        await study.StartAsync();

        Assert.True(lab.IsRunning);
        Assert.Equal(string.Empty, study.ErrorMessage);
    }

    [Fact]
    public void AnInstrumentCheckNeedsNoGainSet()
    {
        var study = CreateStudy(CreateLab());
        study.ParticipantId = "participant-1";
        SelectPlan(study, StudySessionKind.InstrumentCheck);

        Assert.DoesNotContain(
            study.Requirements,
            x => x.Label.Contains("gain", StringComparison.OrdinalIgnoreCase));
        Assert.True(study.CanStartSession);
    }

    [Fact]
    public void AnExperimentalSessionWithoutGainsNamesTheMissingGainSet()
    {
        var study = CreateStudy(CreateLab());
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;
        SelectPlan(study, StudySessionKind.Experimental);

        Assert.False(study.CanStartSession);
        Assert.Contains(
            study.Requirements,
            x => x.Label == "Frozen gain set loaded" && !x.IsMet);
    }

    [Fact]
    public void APilotRehearsalWithoutPilotGainsNamesThePilotRow()
    {
        var study = CreateStudy(CreateLab());
        study.ParticipantId = "participant-1";
        study.ParticipantConsented = true;
        SelectPlan(study, StudySessionKind.Experimental);
        study.IsPilotMode = true;

        // Pilot mode has no pilot gain set, so Start stays disabled and a gain
        // row names what is missing.
        Assert.False(study.CanStartSession);
        Assert.Contains(
            study.Requirements,
            x => !x.IsMet &&
                 (x.Label.Contains("gain", StringComparison.OrdinalIgnoreCase) ||
                  x.Label.Contains("pilot", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task AStudySessionIsRefusedWhileInputTransformationRuns()
    {
        Assert.True(
            Guard().Acquire(
                HostInputActivity.InputTransformation,
                "notepad.exe").Acquired);

        var lab = CreateLab();
        var study = CreateStudy(lab);
        study.ParticipantId = "participant-1";
        SelectPlan(study, StudySessionKind.Calibration);

        Assert.False(study.CanStartSession);
        Assert.Contains(
            study.Requirements,
            x => !x.IsMet &&
                 x.Label.Contains("input transformation", StringComparison.OrdinalIgnoreCase));

        await study.StartAsync();

        Assert.False(lab.IsRunning);
        Assert.Contains(
            "input transformation",
            study.ErrorMessage,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("notepad.exe", study.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStudySessionIsRefusedWhileALabBlockRuns()
    {
        var lab = CreateLab();
        lab.StartSession();
        Assert.True(lab.IsRunning);

        var study = CreateStudy(lab);
        study.ParticipantId = "participant-1";
        SelectPlan(study, StudySessionKind.Calibration);

        await study.StartAsync();

        Assert.Contains("study session", study.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(lab.SessionId, study.ErrorMessage, StringComparison.Ordinal);

        lab.AbortSession();

        await study.StartAsync();

        Assert.True(lab.IsRunning);
    }

    [Fact]
    public async Task ACompletedStudySessionReleasesTheLease()
    {
        var lab = CreateLab();
        var study = CreateStudy(lab);
        study.ParticipantId = "participant-1";
        SelectPlan(study, StudySessionKind.Calibration);

        await study.StartAsync();
        Assert.Equal(HostInputActivity.StudySession, Guard().Read().Activity);

        while (lab.TargetCount > 0 && lab.HasCurrentTarget)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }

        await lab.CompleteSessionAsync();

        Assert.False(Guard().Read().IsActive);
        Assert.True(
            Guard().Acquire(
                HostInputActivity.InputTransformation,
                "notepad.exe").Acquired);
    }

    [Fact]
    public async Task ASessionThatRanDuringATransformationIsTagged()
    {
        var lab = CreateLab();
        var study = CreateStudy(lab);
        study.ParticipantId = "participant-1";
        SelectPlan(study, StudySessionKind.Calibration);

        await study.StartAsync();
        Assert.True(lab.IsRunning);

        var baseline = Guard().Read().TransformationStarts;

        // A transformation that started during the block without taking the
        // lease (an older build, or another tool) is exactly the case the tag
        // exists for: the session keeps its rows and is marked for exclusion.
        File.WriteAllText(
            LeasePath,
            JsonSerializer.Serialize(new
            {
                activity = "InputTransformation",
                ownerId = "notepad.exe",
                processId = Environment.ProcessId,
                processName = "uam.desktop",
                transformationStarts = baseline + 1
            }));

        while (lab.TargetCount > 0 && lab.HasCurrentTarget)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }

        await lab.CompleteSessionAsync();

        Assert.Equal(
            StudyExclusionReasons.InputTransformationActive,
            lab.LastResult!.Document.ExclusionReason);
    }

    [Fact]
    public void TheNewTagIsAcceptedByTheAuditedExclusionReasons()
    {
        Assert.True(
            StudyExclusionReasons.IsDefined(
                StudyExclusionReasons.InputTransformationActive));
        Assert.Contains(
            StudyExclusionReasons.InputTransformationActive,
            StudyExclusionReasons.All);
    }

    private sealed class StubProbe(PointerAccelerationState state)
        : IPointerAccelerationProbe
    {
        public PointerAccelerationState Read() => state;
    }
}
