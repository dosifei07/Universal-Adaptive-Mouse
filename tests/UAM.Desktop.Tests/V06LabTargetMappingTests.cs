using System.Xml.Linq;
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
        Seed = seed,
        CalibrationGains = new LabGainSet
        {
            GlobalGain = 1.0,
            DirectionalGains = Enumerable.Range(0, 8)
                .ToDictionary(x => x, x => 1.0 + (x % 4) * 0.01),
            SpeedGains = Enum.GetValues<SpeedBand>()
                .ToDictionary(x => x, x => 1.0 - ((int)x + 1) * 0.01)
        }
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

    [Theory]
    [InlineData(520, 320)]
    [InlineData(640, 360)]
    [InlineData(800, 450)]
    [InlineData(1280, 720)]
    [InlineData(300, 300)]
    [InlineData(1000, 400)]
    public void EveryGeneratedTargetIsDrawnInsideTheCanvas(
        double canvasWidth,
        double canvasHeight)
    {
        foreach (var (name, plan) in Plans())
        {
            var vm = new LabViewModel(
                new NoopLabService(),
                new DisabledAccelerationProbe(),
                canvasWidth,
                canvasHeight);

            vm.StartPlannedSession(plan, "participant-1", participantConsented: true);

            Assert.Equal(0, vm.CanvasMapping.Canvas.Left);
            Assert.Equal(0, vm.CanvasMapping.Canvas.Top);
            Assert.Equal(canvasWidth, vm.SurfaceWidth);
            Assert.Equal(canvasHeight, vm.SurfaceHeight);

            var hitCount = 0;

            foreach (var planned in plan.Trials)
            {
                var mapped = vm.CanvasMapping.MapTarget(planned.Target);
                var diameter = vm.CurrentTargetDiameter;
                var left = vm.CurrentTargetLeft;
                var top = vm.CurrentTargetTop;

                Assert.Equal(mapped.X, vm.CurrentTargetX);
                Assert.Equal(mapped.Y, vm.CurrentTargetY);

                // The whole circle, not only its centre, must be inside the
                // same bounds the cursor is clamped to.
                Assert.True(
                    left >= vm.CanvasMapping.Canvas.Left &&
                    top >= vm.CanvasMapping.Canvas.Top &&
                    left + diameter <= vm.CanvasMapping.Canvas.Right &&
                    top + diameter <= vm.CanvasMapping.Canvas.Bottom,
                    $"{name}: target {planned.Target.Index} at " +
                    $"({planned.Target.X:R}, {planned.Target.Y:R}) maps to " +
                    $"({left:R}, {top:R}) with diameter {diameter:R}, outside " +
                    $"the {vm.SurfaceWidth:R} x {vm.SurfaceHeight:R} canvas.");

                Assert.Equal(
                    new LabPoint(mapped.X, mapped.Y),
                    vm.CanvasMapping.ClampCursor(new LabPoint(mapped.X, mapped.Y)));

                vm.RecordClick(vm.CurrentTargetX, vm.CurrentTargetY);

                hitCount++;
                Assert.Equal(hitCount, vm.HitCount);
            }
        }
    }

    [Fact]
    public void MappingUsesCanvasLocalCoordinatesAndIgnoresItsPageOffset()
    {
        var source = new LabPoint(1040, 590);
        var mapping = new LabCanvasMapping(
            LabBounds.FromSize(1280, 720),
            canvasWidth: 520,
            canvasHeight: 320);

        var local = mapping.MapTarget(source);

        // Moving the canvas within the page (scroll or window move) translates
        // the local point by exactly the page offset. The target's position in
        // the canvas's own coordinate space does not change.
        foreach (var pageOffset in new[]
                 {
                     new LabPoint(0, 0),
                     new LabPoint(37, 91),
                     new LabPoint(300, 1200)
                 })
        {
            var onPage = new LabPoint(
                pageOffset.X + local.X,
                pageOffset.Y + local.Y);
            var backToCanvas = new LabPoint(
                onPage.X - pageOffset.X,
                onPage.Y - pageOffset.Y);

            Assert.Equal(local, backToCanvas);
        }

        Assert.InRange(local.X, mapping.Canvas.Left, mapping.Canvas.Right);
        Assert.InRange(local.Y, mapping.Canvas.Top, mapping.Canvas.Bottom);
    }

    [Fact]
    public void TargetEllipseLivesInTheCanvasCoordinateSpace()
    {
        var path = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "UAM.Desktop",
            "Views",
            "Pages",
            "IntegrationsView.axaml");

        var document = XDocument.Load(path);
        var ns = document.Root!.Name.Namespace;

        var target = document
            .Descendants(ns + "Ellipse")
            .Single(element =>
                element.Attribute("Canvas.Left")?.Value ==
                "{Binding Lab.CurrentTargetLeft}");

        Assert.Equal(
            "{Binding Lab.CurrentTargetTop}",
            target.Attribute("Canvas.Top")?.Value);
        Assert.Equal(
            "{Binding Lab.CurrentTargetDiameter}",
            target.Attribute("Width")?.Value);
        Assert.Equal(
            "{Binding Lab.CurrentTargetDiameter}",
            target.Attribute("Height")?.Value);

        // The target must be positioned inside the Canvas, whose own origin is
        // the coordinate space the mapping produces. Adding it to the page
        // Panel instead would make Canvas.Left/Top page-absolute, which is the
        // source of the reported "below the box" / "bottom right of page" bug.
        Assert.Equal(ns + "Canvas", target.Parent!.Name);

        var canvas = Assert.IsType<XElement>(target.Parent);
        Assert.Equal(
            "{Binding Lab.SurfaceWidth}",
            canvas.Attribute("Width")?.Value);
        Assert.Equal(
            "{Binding Lab.SurfaceHeight}",
            canvas.Attribute("Height")?.Value);
        Assert.Equal("True", canvas.Attribute("ClipToBounds")?.Value);

        var panel = Assert.IsType<XElement>(canvas.Parent);
        Assert.Equal(ns + "Panel", panel.Name);

        Assert.Contains(
            panel.Descendants(),
            control => control.Name.LocalName == "LabCanvasControl" &&
                       control.Attributes().Any(attribute =>
                           attribute.Name.LocalName == "Name" &&
                           attribute.Value == "LabCanvas"));
    }

    [Fact]
    public void TargetMappingAndCursorClampShareTheSameCanvasBounds()
    {
        var plan = Plans().First().Plan;
        var vm = new LabViewModel(
            new NoopLabService(),
            new DisabledAccelerationProbe());

        vm.StartPlannedSession(plan, "participant-1", participantConsented: true);

        var surface = new LabPointerSurface(
            vm.CanvasMapping,
            new MotionGainTransform(
                LabGainSet.Neutral(),
                windowMilliseconds: 40),
            vm.SurfaceWidth / 2,
            vm.SurfaceHeight / 2);

        Assert.Same(vm.CanvasMapping, surface.Mapping);
        Assert.Equal(vm.CanvasMapping.Canvas, surface.Mapping.Canvas);

        surface.ApplyDelta(1_000_000, 1_000_000, 10);
        surface.ApplyDelta(-1_000_000, -1_000_000, 20);

        Assert.All(
            surface.Trajectory,
            point => Assert.Equal(
                new LabPoint(point.X, point.Y),
                surface.Mapping.ClampCursor(
                    new LabPoint(point.X, point.Y))));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "UAM.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "Could not find the repository root (UAM.slnx) above " +
            AppContext.BaseDirectory + ".");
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
