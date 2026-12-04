using UAM.Application;
using UAM.Core.Models;
using UAM.Data;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Step 10 wiring: UAM Lab runs the generated v0.4 plan, keeps the participant
/// blind during experimental sessions, and imports every block tagged with the
/// study, seed, row and gain window.
/// </summary>
public sealed class V04LabUiTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-v04-lab-ui-tests",
        Guid.NewGuid().ToString("N"));

    private readonly ImportService _importService;

    public V04LabUiTests()
    {
        Directory.CreateDirectory(_directory);

        _importService = new ImportService(
            new TrainingStoreFactory(Path.Combine(_directory, "uam.db")));
    }

    private static LabSessionGeneratorOptions Options(int row = 0) => new()
    {
        TrialsPerBlock = 16,
        WarmUpTrials = 8,
        DistancesPixels = [100, 200],
        LatinSquareRow = row,
        Seed = 20261128,
        CalibrationGains = new LabGainSet
        {
            GlobalGain = 1.0,
            DirectionalGains = Enumerable.Range(0, 8)
                .ToDictionary(x => x, x => 1.0 + (x % 4) * 0.01),
            SpeedGains = Enum.GetValues<SpeedBand>()
                .ToDictionary(x => x, x => 1.0 - ((int)x + 1) * 0.01)
        }
    };

    private LabViewModel CreateViewModel() => new(
        new LabSessionService(_importService),
        new DisabledAccelerationProbe());

    private static void ClickAll(LabViewModel vm)
    {
        var total = vm.TargetCount;

        for (var index = 0; index < total; index++)
        {
            vm.RecordClick(vm.CurrentTargetX, vm.CurrentTargetY);
        }
    }

    [Fact]
    public void PlannedSession_UsesTheGeneratedTargetOrder()
    {
        var plan = new LabSessionGenerator()
            .GenerateCalibration("participant-1", 42)[0];

        var vm = CreateViewModel();
        vm.StartPlannedSession(plan, "participant-1", participantConsented: true);

        Assert.True(vm.IsProtocolSession);
        Assert.Equal(plan.Trials.Count(), vm.TargetCount);
        Assert.Equal(plan.Blocks.Count, vm.BlockCount);

        var first = plan.Trials.First();
        Assert.Equal(first.Target.X, vm.CurrentTarget!.X);
        Assert.Equal(first.Target.Y, vm.CurrentTarget.Y);

        var mapped = vm.CanvasMapping.MapTarget(first.Target);
        Assert.Equal(mapped.X, vm.CurrentTargetX);
        Assert.Equal(mapped.Y, vm.CurrentTargetY);
    }

    [Fact]
    public void CalibrationSession_MayShowItsConditionToTheParticipant()
    {
        var plan = new LabSessionGenerator()
            .GenerateCalibration("participant-1", 42)[0];

        var vm = CreateViewModel();
        vm.StartPlannedSession(plan, "participant-1", participantConsented: true);

        Assert.True(vm.IsConditionVisible);
        Assert.Equal("A", vm.CurrentConditionLabel);
    }

    [Fact]
    public void ExperimentalSession_HidesTheConditionAndGains()
    {
        var plan = new LabSessionGenerator().Generate(
            "experimental-1",
            Options(row: 0) with { IncludeNegativeControl = true });

        var vm = CreateViewModel();
        vm.StartPlannedSession(plan, "participant-1", participantConsented: true);

        Assert.True(vm.IsProtocolSession);
        Assert.False(vm.IsConditionVisible);
        Assert.False(vm.IsGainValuesVisible);
        Assert.Equal(string.Empty, vm.CurrentConditionLabel);
        Assert.Equal(string.Empty, vm.CurrentGainLabel);
    }

    [Fact]
    public void ExperimentalSession_RequiresParticipantConsent()
    {
        var plan = new LabSessionGenerator().Generate(
            "experimental-1",
            Options(row: 0));

        var vm = CreateViewModel();

        Assert.Throws<InvalidOperationException>(() =>
            vm.StartPlannedSession(
                plan,
                "participant-1",
                participantConsented: false));

        Assert.False(vm.IsRunning);
    }

    [Fact]
    public async Task PlannedCalibrationSession_ImportsTaggedCalibrationBlocks()
    {
        var plan = new LabSessionGenerator()
            .GenerateCalibration("participant-1", 42)[0];

        var vm = CreateViewModel();
        vm.StartPlannedSession(plan, "participant-1", participantConsented: true);

        ClickAll(vm);
        await vm.CompleteSessionAsync();

        Assert.False(vm.HasError);
        Assert.Equal(plan.Trials.Count(), vm.LastResult!.TrialCount);
        Assert.Equal(2, vm.LastResult.Documents.Count);
        Assert.All(vm.LastResult.Documents, document =>
        {
            Assert.Equal(StudyIds.UamV04, document.StudyId);
            Assert.Equal(
                MotionGainTransform.DefaultWindowMilliseconds,
                document.GainWindowMilliseconds);
            Assert.Equal(plan.Seed, document.RandomSeed);
            Assert.Equal(plan.LatinSquareRow, document.LatinSquareRow);
            Assert.Equal(StudyCondition.A, document.Condition);
            Assert.Equal(StudyPhase.Calibration, document.StudyPhase);
        });
    }

    [Fact]
    public async Task PlannedExperimentalSession_ImportsEveryBlockWithItsOwnGains()
    {
        var plan = new LabSessionGenerator().Generate(
            "experimental-1",
            Options(row: 0) with { IncludeNegativeControl = true });

        var vm = CreateViewModel();
        vm.StartPlannedSession(plan, "participant-1", participantConsented: true);

        ClickAll(vm);
        await vm.CompleteSessionAsync();

        Assert.False(vm.HasError);

        var result = vm.LastResult!;
        Assert.Equal(88, result.TrialCount);
        Assert.Equal(6, result.Documents.Count);
        Assert.Single(result.Documents, x => x.Condition == StudyCondition.N);

        Assert.All(result.Documents, document =>
        {
            Assert.Equal(StudyIds.UamV04, document.StudyId);
            Assert.Equal(plan.Seed, document.RandomSeed);
            Assert.Equal(plan.LatinSquareRow, document.LatinSquareRow);
            Assert.Equal(
                MotionGainTransform.DefaultWindowMilliseconds,
                document.GainWindowMilliseconds);

            Assert.All(document.Observations, observation =>
            {
                Assert.Equal(document.Condition, observation.Condition);
                Assert.Equal(document.BlockIndex, observation.BlockIndex);
                Assert.Equal(
                    document.AppliedGains!.ComputeHash(),
                    observation.GainsHash);
            });
        });

        await using var store = new TrainingStore(Path.Combine(_directory, "uam.db"));
        await store.InitializeAsync();
        var session = Assert.Single(await store.GetSessionsAsync());
        Assert.Equal(StudyIds.UamV04, session.StudyId);
    }

    private sealed class DisabledAccelerationProbe
        : IPointerAccelerationProbe
    {
        public PointerAccelerationState Read() =>
            PointerAccelerationState.Disabled;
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
