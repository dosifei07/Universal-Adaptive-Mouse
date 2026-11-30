using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Regression coverage for targets drawn outside the Lab canvas. The protocol
/// generates targets in arena pixels; the view must map them into the canvas's
/// own local coordinate space and keep the whole circle inside the same bounds
/// the drawn cursor is clamped to.
/// </summary>
public sealed class V06LabTargetMappingTests
{
    private static LabSessionGeneratorOptions Options(long seed, int row = 0) => new()
    {
        TrialsPerBlock = 24,
        WarmUpTrials = 8,
        DistancesPixels = [100, 200, 300],
        LatinSquareRow = row,
        Seed = seed
    };

    private static IEnumerable<(string Name, LabSessionPlan Plan)> Plans()
    {
        var generator = new LabSessionGenerator();

        foreach (var plan in generator.GenerateCalibration(
                     "participant-1",
                     20261130,
                     Options(20261130)))
        {
            yield return ($"calibration {plan.SessionId}", plan);
        }

        yield return (
            "instrument check",
            generator.GenerateInstrumentCheck(
                "instrument-check",
                20261131,
                Options(20261131)));

        for (var row = 0; row < LabLatinSquare.Count; row++)
        {
            yield return (
                $"experimental row {row} with N",
                generator.Generate(
                    $"experimental-{row}",
                    Options(20261132 + row, row) with { IncludeNegativeControl = true }));

            yield return (
                $"experimental row {row} without N",
                generator.Generate(
                    $"experimental-{row}-plain",
                    Options(20261140 + row, row)));
        }
    }

    [Fact]
    public void EveryGeneratedTargetIsDrawnInsideTheCanvas()
    {
        foreach (var (name, plan) in Plans())
        {
            var vm = new LabViewModel(
                new NoopLabService(),
                new DisabledAccelerationProbe());

            vm.StartPlannedSession(plan, "participant-1", participantConsented: true);

            foreach (var planned in plan.Trials)
            {
                var diameter = vm.CurrentTargetDiameter;
                var left = vm.CurrentTargetLeft;
                var top = vm.CurrentTargetTop;

                Assert.True(
                    left >= 0 &&
                    top >= 0 &&
                    left + diameter <= vm.SurfaceWidth &&
                    top + diameter <= vm.SurfaceHeight,
                    $"{name}: target {planned.Target.Index} at " +
                    $"({planned.Target.X:R}, {planned.Target.Y:R}) maps to " +
                    $"({left:R}, {top:R}) with diameter {diameter:R}, outside " +
                    $"the {vm.SurfaceWidth:R} x {vm.SurfaceHeight:R} canvas.");

                vm.RecordClick(vm.CurrentTargetX, vm.CurrentTargetY);
            }
        }
    }

    private sealed class DisabledAccelerationProbe
        : IPointerAccelerationProbe
    {
        public PointerAccelerationState Read() =>
            PointerAccelerationState.Disabled;
    }

    private sealed class NoopLabService : ILabSessionService
    {
        public Task<LabSessionResult> CompleteAsync(
            LabSessionCapture capture,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }
}
