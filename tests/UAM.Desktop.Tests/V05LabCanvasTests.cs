using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol section 5 and 6: the Lab canvas captures relative pointer deltas
/// with timestamps, moves its own clamped cursor with the frozen gains, and
/// records the trajectory. Sessions with OS pointer acceleration on are
/// excluded before any data is built.
/// </summary>
public sealed class V05LabCanvasTests
{
    private static readonly DateTime Now =
        new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    private static MotionGainTransform RightSectorDoubled()
    {
        var neutral = LabGainSet.Neutral();

        return new MotionGainTransform(
            new LabGainSet
            {
                GlobalGain = 1.0,
                DirectionalGains = neutral.DirectionalGains
                    .ToDictionary(x => x.Key, x => x.Key == 0 ? 2.0 : 1.0),
                SpeedGains = neutral.SpeedGains
            },
            windowMilliseconds: 40);
    }

    private static LabSessionCapture Capture(
        LabTrial trial,
        HardwareMetadata? hardware = null) => new()
    {
        SessionId = "canvas-session",
        GameId = "uam-lab",
        ScenarioId = "2d-flick-grid",
        StartedUtc = Now,
        Hardware = hardware,
        Trials = [trial]
    };

    private static LabTrial Trial(
        IReadOnlyList<LabTrajectoryPoint>? trajectory = null) => new()
    {
        Target = new LabTarget
        {
            Index = 0,
            X = 200,
            Y = 100,
            Radius = 20
        },
        Start = new LabPoint(100, 100),
        End = new LabPoint(200, 100),
        StartMilliseconds = 100,
        EndMilliseconds = 500,
        Hit = true,
        TrialIndex = 0,
        BlockIndex = 1,
        Trajectory = trajectory
    };

    [Fact]
    public void Surface_AppliesTheGainPerDeltaAndOwnsTheCursor()
    {
        var surface = new LabPointerSurface(
            520,
            320,
            RightSectorDoubled(),
            startX: 260,
            startY: 160);

        var first = surface.ApplyDelta(10, 0, 5);
        var second = surface.ApplyDelta(10, 0, 10);

        Assert.Equal(new LabPoint(280, 160), first);
        Assert.Equal(new LabPoint(300, 160), second);
        Assert.Equal(2, surface.Trajectory.Count);

        Assert.Equal(5, surface.Trajectory[0].TimeMilliseconds);
        Assert.Equal(10, surface.Trajectory[1].TimeMilliseconds);
        Assert.Equal(20, surface.Trajectory[0].DeltaX);
        Assert.Equal(20, surface.Trajectory[1].DeltaX);
    }

    [Fact]
    public void Surface_DoesNotChargeTheFirstDeltaWithElapsedSessionTime()
    {
        var neutral = LabGainSet.Neutral();
        var transform = new MotionGainTransform(
            new LabGainSet
            {
                GlobalGain = 1.0,
                DirectionalGains = neutral.DirectionalGains,
                SpeedGains = new Dictionary<SpeedBand, double>
                {
                    [SpeedBand.Slow] = 2.0,
                    [SpeedBand.Medium] = 3.0,
                    [SpeedBand.Fast] = 1.0
                }
            },
            windowMilliseconds: 40);

        var surface = new LabPointerSurface(
            520,
            320,
            transform,
            startX: 260,
            startY: 160);

        // 20 px over the 40 ms window is Medium, even though this is the first
        // sample and its absolute timestamp is five seconds into the session.
        var first = surface.ApplyDelta(20, 0, 5_000);

        Assert.Equal(new LabPoint(320, 160), first);
    }

    [Fact]
    public void Surface_ClampsItsOwnCursorToTheCanvas()
    {
        var surface = new LabPointerSurface(
            520,
            320,
            RightSectorDoubled(),
            startX: 260,
            startY: 160);

        Assert.Equal(new LabPoint(520, 160), surface.ApplyDelta(10_000, 0, 5));
        Assert.Equal(new LabPoint(520, 0), surface.ApplyDelta(0, -10_000, 10));

        Assert.All(
            surface.Trajectory,
            point => Assert.InRange(point.X, 0, 520));
        Assert.All(
            surface.Trajectory,
            point => Assert.InRange(point.Y, 0, 320));
    }

    [Fact]
    public void Surface_UpdateTransformKeepsTheCursorAndClock()
    {
        var surface = new LabPointerSurface(
            520,
            320,
            RightSectorDoubled(),
            startX: 260,
            startY: 160);

        surface.ApplyDelta(10, 0, 5);
        surface.UpdateTransform(new MotionGainTransform(
            LabGainSet.Neutral(),
            windowMilliseconds: 40));

        Assert.Equal(new LabPoint(280, 160), surface.Cursor);

        var after = surface.ApplyDelta(10, 0, 10);

        Assert.Equal(new LabPoint(290, 160), after);
        Assert.Equal(10, surface.Trajectory[^1].TimeMilliseconds);
    }

    [Fact]
    public void Surface_RejectsATimestampThatMovesBackwards()
    {
        var surface = new LabPointerSurface(
            520,
            320,
            RightSectorDoubled(),
            startX: 260,
            startY: 160);

        surface.ApplyDelta(1, 0, 10);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => surface.ApplyDelta(1, 0, 5));
    }

    [Fact]
    public void Surface_ValidatesItsCanvas()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new LabPointerSurface(0, 320, RightSectorDoubled(), 0, 0));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new LabPointerSurface(520, 320, RightSectorDoubled(), 600, 0));
    }

    [Fact]
    public void Engine_RejectsSessionsWithPointerAccelerationOn()
    {
        var engine = new LabSessionEngine();

        Assert.Throws<InvalidOperationException>(() =>
            engine.BuildDocuments(Capture(
                Trial(),
                new HardwareMetadata { PointerAccelerationEnabled = true })));

        Assert.Throws<InvalidOperationException>(() =>
            engine.BuildDocuments(Capture(
                Trial(),
                new HardwareMetadata
                {
                    PointerAccelerationEnabled = false,
                    PointerAcceleration = PointerAccelerationState.Enabled
                })));

        var allowed = engine.BuildDocument(Capture(
            Trial(),
            new HardwareMetadata
            {
                PointerAccelerationEnabled = false,
                PointerAcceleration = PointerAccelerationState.Disabled
            }));

        Assert.Equal(
            PointerAccelerationState.Disabled,
            allowed.Hardware!.PointerAcceleration);
    }

    [Fact]
    public void Engine_StoresTheTrajectoryInTheDocumentCapture()
    {
        var trajectory = new List<LabTrajectoryPoint>
        {
            new(110, 100, 20, 10, 0),
            new(120, 100, 40, 10, 0)
        };

        var document = new LabSessionEngine()
            .BuildDocument(Capture(Trial(trajectory)));

        Assert.NotNull(document.Capture);

        var trajectories = document.Capture!.Value
            .GetProperty("trajectories");

        Assert.Equal(1, trajectories.GetArrayLength());

        var stored = trajectories[0];
        Assert.Equal(0, stored.GetProperty("trialIndex").GetInt32());

        var points = stored.GetProperty("points");
        Assert.Equal(2, points.GetArrayLength());
        Assert.Equal(110, points[0][0].GetDouble());
        Assert.Equal(100, points[0][1].GetDouble());
        Assert.Equal(20, points[0][2].GetDouble());

        var reloaded = TrainingDocumentJson.Deserialize(
            TrainingDocumentJson.Serialize(document));

        var reloadedPoints = reloaded.Capture!.Value
            .GetProperty("trajectories")[0]
            .GetProperty("points");

        Assert.Equal(2, reloadedPoints.GetArrayLength());
        Assert.Equal(110, reloadedPoints[0][0].GetDouble());
        Assert.Equal(100, reloadedPoints[0][1].GetDouble());
        Assert.Equal(20, reloadedPoints[0][2].GetDouble());
    }

    [Fact]
    public void LabViewModel_RejectsAnAcceleratedSessionBeforeItStarts()
    {
        var plan = new LabSessionGenerator()
            .GenerateCalibration("participant-1", 42)[0];

        var vm = new LabViewModel(
            new FakeLabService(),
            new StubAccelerationProbe(PointerAccelerationState.Enabled));

        Assert.Throws<InvalidOperationException>(() =>
            vm.StartPlannedSession(
                plan,
                "participant-1",
                participantConsented: true));

        Assert.False(vm.IsRunning);
    }

    [Fact]
    public async Task LabViewModel_RecordsTheAccelerationStateOnTheCapture()
    {
        var plan = new LabSessionGenerator()
            .GenerateCalibration("participant-1", 42)[0];

        var service = new FakeLabService();
        var vm = new LabViewModel(
            service,
            new StubAccelerationProbe(PointerAccelerationState.Disabled));

        vm.StartPlannedSession(plan, "participant-1", participantConsented: true);

        for (var index = 0; index < vm.TargetCount; index++)
        {
            vm.RecordClick(vm.CurrentTargetX, vm.CurrentTargetY);
        }

        await vm.CompleteSessionAsync();

        Assert.NotNull(service.Capture);
        Assert.Equal(
            PointerAccelerationState.Disabled,
            service.Capture!.Hardware!.PointerAcceleration);
        Assert.False(service.Capture.Hardware.PointerAccelerationEnabled);
    }

    [Fact]
    public async Task LabViewModel_StoresTheSurfaceTrajectoryInTheCapture()
    {
        var plan = new LabSessionGenerator()
            .GenerateCalibration("participant-1", 42)[0];

        var service = new FakeLabService();
        var vm = new LabViewModel(
            service,
            new StubAccelerationProbe(PointerAccelerationState.Disabled));

        vm.StartPlannedSession(plan, "participant-1", participantConsented: true);

        var trajectory = new List<LabTrajectoryPoint>
        {
            new(100, 100, 10, 5, 0),
            new(110, 100, 20, 10, 0)
        };

        vm.RecordClick(
            vm.CurrentTargetX,
            vm.CurrentTargetY,
            trajectory);

        await vm.CompleteSessionAsync();

        var stored = service.Capture!.Trials[0].Trajectory;

        Assert.NotNull(stored);
        Assert.Equal(2, stored!.Count);
        Assert.Equal(10, stored[0].TimeMilliseconds);
        Assert.Equal(110, stored[1].X);
    }

    [Fact]
    public void LabViewModel_ExposesTheBlockGainsForTheCanvas()
    {
        var plan = new LabSessionGenerator()
            .GenerateCalibration("participant-1", 42)[0];

        var vm = new LabViewModel(
            new FakeLabService(),
            new StubAccelerationProbe(PointerAccelerationState.Disabled));

        vm.StartPlannedSession(plan, "participant-1", participantConsented: true);

        Assert.Equal(
            plan.Blocks[0].AppliedGains.ComputeHash(),
            vm.CurrentAppliedGains.ComputeHash());
        Assert.Equal(
            plan.GainWindowMilliseconds,
            vm.CurrentGainWindowMilliseconds);
    }

    private sealed class StubAccelerationProbe(PointerAccelerationState state)
        : IPointerAccelerationProbe
    {
        public PointerAccelerationState Read() => state;
    }

    private sealed class FakeLabService : ILabSessionService
    {
        public LabSessionCapture? Capture { get; private set; }

        public Task<LabSessionResult> CompleteAsync(
            LabSessionCapture capture,
            CancellationToken cancellationToken = default)
        {
            Capture = capture;

            var documents = new LabSessionEngine().BuildDocuments(capture);

            return Task.FromResult(new LabSessionResult
            {
                Document = documents[0],
                Import = new ImportResult
                {
                    Outcome = ImportOutcome.Imported,
                    Document = documents[0]
                },
                Documents = documents,
                Imports = [],
                TrialCount = capture.Trials.Count,
                HitCount = capture.Trials.Count(x => x.Hit)
            });
        }
    }
}
