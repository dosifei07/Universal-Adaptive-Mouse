using System.Xml.Linq;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Leaving a running block: Escape aborts the session without importing and
/// releases the pointer, and the page stops scrolling under the canvas for as
/// long as the block runs. The recentre warp is resolved from the canvas's
/// current screen position, and the first position after a recentre can never
/// be mistaken for the pointer escaping the canvas.
/// </summary>
public sealed class V04LabSessionExitTests
{
    private const string ConfinedDetail = "X11 pointer capture and recentre.";

    private static LabViewModel RunningLab(out CapturingLabService service)
    {
        service = new CapturingLabService();

        var lab = new LabViewModel(
            service,
            new StubAccelerationProbe(PointerAccelerationState.Disabled));

        lab.StartSession();

        return lab;
    }

    private static void ClickTargets(LabViewModel lab, int count)
    {
        for (var index = 0; index < count && lab.HasCurrentTarget; index++)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }
    }

    [Fact]
    public async Task EscapeAbortsThePlainLabWithoutImportingOrTagging()
    {
        var lab = RunningLab(out var service);

        lab.ReportPointerConfinement(true, ConfinedDetail);
        ClickTargets(lab, 4);

        Assert.True(lab.AbortSession());

        Assert.False(lab.IsRunning);
        Assert.False(lab.IsComplete);
        Assert.False(lab.CanComplete);
        Assert.Equal(0, lab.TrialCount);
        Assert.Empty(lab.Targets);
        Assert.False(lab.IsPointerConfinementActive);
        Assert.False(lab.HasPointerConfinementWarning);
        Assert.Contains("aborted", lab.StatusMessage, StringComparison.OrdinalIgnoreCase);

        // Nothing reached the import path.
        Assert.Null(service.Capture);

        // The next session starts clean: an aborted block leaves no tag.
        lab.StartSession();
        lab.ReportPointerConfinement(true, ConfinedDetail);
        ClickTargets(lab, lab.TargetCount);
        await lab.CompleteSessionAsync();

        Assert.Null(service.Capture!.ExclusionReason);
    }

    [Fact]
    public void EscapeAbortCleansUpTheStudyPanelFlowTheSameWay()
    {
        var (study, service) = CalibrationStudy();

        study.Start();

        Assert.True(study.IsRunning, study.ErrorMessage);

        var lab = study.Lab;

        lab.ReportPointerConfinement(true, ConfinedDetail);
        ClickTargets(lab, 4);

        study.Abort();

        Assert.False(study.IsRunning);
        Assert.False(lab.IsRunning);
        Assert.Equal(0, lab.TrialCount);
        Assert.False(lab.IsPointerConfinementActive);
        Assert.False(lab.HasPointerConfinementWarning);
        Assert.Contains("aborted", study.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(service.Capture);
    }

    [Fact]
    public async Task AbortingATaggedBlockLeavesNoExclusionTagBehind()
    {
        var lab = RunningLab(out var service);

        lab.ReportPointerConfinement(true, ConfinedDetail);
        ClickTargets(lab, 2);
        lab.ReportPointerConfinement(false, "The Lab window lost focus.");

        Assert.True(lab.HasPointerConfinementWarning);

        lab.AbortSession();

        Assert.False(lab.HasPointerConfinementWarning);

        lab.StartSession();
        lab.ReportPointerConfinement(true, ConfinedDetail);
        ClickTargets(lab, lab.TargetCount);
        await lab.CompleteSessionAsync();

        Assert.Null(service.Capture!.ExclusionReason);
    }

    [Fact]
    public void ScrollLockFollowsTheBlockAndTheWindowFocus()
    {
        var lab = RunningLab(out _);

        Assert.True(lab.IsScrollLocked);

        // Focus loss ends confinement, so the page may scroll again even
        // though the block itself is still running.
        lab.ReportWindowFocus(false);
        Assert.False(lab.IsScrollLocked);

        lab.ReportWindowFocus(true);
        Assert.True(lab.IsScrollLocked);

        ClickTargets(lab, lab.TargetCount);
        Assert.False(lab.IsScrollLocked);
    }

    [Fact]
    public void CompletionAbortAndResetEachReleaseTheScrollLock()
    {
        var completed = RunningLab(out _);
        ClickTargets(completed, completed.TargetCount);
        Assert.False(completed.IsScrollLocked);

        var aborted = RunningLab(out _);
        aborted.AbortSession();
        Assert.False(aborted.IsScrollLocked);

        var reset = RunningLab(out _);
        reset.Reset();
        Assert.False(reset.IsScrollLocked);
    }

    [Fact]
    public void EveryScrollKeyAndTheWheelAreSwallowedOnlyWhileLocked()
    {
        Assert.False(LabScrollLockPolicy.ShouldSwallowWheel(isScrollLocked: false));
        Assert.True(LabScrollLockPolicy.ShouldSwallowWheel(isScrollLocked: true));

        foreach (var key in new[]
                 {
                     LabScrollKey.Up,
                     LabScrollKey.Down,
                     LabScrollKey.PageUp,
                     LabScrollKey.PageDown,
                     LabScrollKey.Home,
                     LabScrollKey.End,
                     LabScrollKey.Space
                 })
        {
            Assert.False(LabScrollLockPolicy.ShouldSwallowScrollKey(false, key));
            Assert.True(LabScrollLockPolicy.ShouldSwallowScrollKey(true, key));
        }

        // Keys that do not scroll are never swallowed, even during a block.
        Assert.False(LabScrollLockPolicy.ShouldSwallowScrollKey(
            isScrollLocked: true,
            LabScrollKey.Other));
    }

    [Fact]
    public void TheFirstPositionAfterARecentreIsNotJudgedAsAnEscape()
    {
        var lab = RunningLab(out _);

        lab.ReportPointerConfinement(true, ConfinedDetail);

        var canvas = lab.CanvasMapping.Canvas;
        var gate = new LabPointerRecentreGate();

        // A block start or a refocus warps the pointer to the canvas centre.
        gate.Arm();

        var stale = new LabPoint(canvas.Left - 120, canvas.Height / 2);
        var inside = LabPointerConfinementPolicy.Contains(
            canvas,
            stale.X,
            stale.Y);

        if (gate.AllowsBoundsEvaluation(inside))
        {
            lab.ReportPointerMoved(
                stale.X,
                stale.Y,
                canvas,
                "The pointer was seen outside the canvas.");
        }

        Assert.False(lab.HasPointerConfinementWarning);
        Assert.True(lab.ReportPointerMoved(
            canvas.Width / 2,
            canvas.Height / 2,
            canvas,
            ConfinedDetail));
    }

    [Fact]
    public async Task AGenuineEscapeAfterTheRecentreStillTagsTheSession()
    {
        var lab = RunningLab(out var service);

        lab.ReportPointerConfinement(true, ConfinedDetail);

        var canvas = lab.CanvasMapping.Canvas;
        var gate = new LabPointerRecentreGate();

        gate.Arm();

        // The stale position that predates the warp is consumed.
        Assert.False(gate.AllowsBoundsEvaluation(isInsideCanvas: false));

        // The next out-of-bounds position is real.
        var escaped = new LabPoint(canvas.Right + 40, canvas.Height / 2);

        Assert.True(gate.AllowsBoundsEvaluation(
            LabPointerConfinementPolicy.Contains(canvas, escaped.X, escaped.Y)));
        Assert.False(lab.ReportPointerMoved(
            escaped.X,
            escaped.Y,
            canvas,
            LabPointerConfinementPolicy.DescribeOutside(
                canvas,
                escaped.X,
                escaped.Y)));

        Assert.True(lab.HasPointerConfinementWarning);

        ClickTargets(lab, lab.TargetCount);
        await lab.CompleteSessionAsync();

        Assert.Equal(
            StudyExclusionReasons.PointerConfinementUnavailable,
            service.Capture!.ExclusionReason);
    }

    [Fact]
    public void TheWarpTargetFollowsTheCanvasWhenItsOffsetChanges()
    {
        var canvasPoint = new LabPoint(320, 320);

        // The canvas sits at one page offset, then the page scrolls it down.
        var beforeScroll = LabWarpTarget.ToScreen(
            canvasPoint,
            new LabPoint(100, 80));
        var afterScroll = LabWarpTarget.ToScreen(
            canvasPoint,
            new LabPoint(100, 380));

        Assert.Equal(new LabPoint(420, 400), beforeScroll);
        Assert.Equal(new LabPoint(420, 700), afterScroll);

        // The warp follows the canvas exactly; a cached target would have
        // left the pointer 300 px above the canvas centre.
        Assert.Equal(
            380 - 80,
            afterScroll.Y - beforeScroll.Y);
        Assert.Equal(beforeScroll.X, afterScroll.X);
    }

    [Fact]
    public void TheWarpTargetScalesWithTheDisplay()
    {
        Assert.Equal(
            new LabPoint(740, 720),
            LabWarpTarget.ToScreen(
                new LabPoint(320, 320),
                new LabPoint(100, 80),
                renderScale: 2.0));
    }

    [Fact]
    public void ThePageShowsTheEscapeHintWhileABlockRuns()
    {
        var document = XDocument.Load(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "UAM.Desktop",
            "Views",
            "Pages",
            "IntegrationsView.axaml"));

        var ns = document.Root!.Name.Namespace;

        Assert.Contains(
            document.Descendants(ns + "TextBlock"),
            text => text.Attribute("Text")?.Value == "{Binding Lab.AbortHint}" &&
                    text.Attribute("IsVisible")?.Value == "{Binding Lab.IsRunning}");
    }

    [Fact]
    public void ThePageInterceptsWheelAndEscapeBeforeTheScrollViewerSeesThem()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "UAM.Desktop",
            "Views",
            "Pages",
            "IntegrationsView.axaml.cs"));

        // A tunnelling handler on the page runs before the ScrollViewer's own
        // wheel handling, which is what actually scrolls the page.
        Assert.Contains("PointerWheelChangedEvent", source);
        Assert.Contains("RoutingStrategies.Tunnel", source);
        Assert.Contains("IsScrollLocked", source);

        // Escape routes to whichever flow owns the running session.
        Assert.Contains("Key.Escape", source);
        Assert.Contains("AbortSession()", source);
        Assert.Contains("Study.Abort()", source);
    }

    private static (StudySessionViewModel Study, CapturingLabService Service)
        CalibrationStudy()
    {
        var service = new CapturingLabService();
        var lab = new LabViewModel(
            service,
            new StubAccelerationProbe(PointerAccelerationState.Disabled));
        var study = new StudySessionViewModel(
            lab,
            new StubStudySessionAttemptService(),
            new LabSessionGeneratorOptions
            {
                TrialsPerBlock = 8,
                WarmUpTrials = 8,
                DistancesPixels = [100]
            },
            probe: new StubAccelerationProbe(PointerAccelerationState.Disabled),
            seedSource: () => 20261201);

        study.SelectedPlanType = study.PlanTypes.Single(
            x => x.Kind == StudySessionKind.Calibration);
        study.ParticipantId = "participant-1";

        return (study, service);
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

    private sealed class StubAccelerationProbe(PointerAccelerationState state)
        : IPointerAccelerationProbe
    {
        public PointerAccelerationState Read() => state;
    }

    private sealed class CapturingLabService : ILabSessionService
    {
        public LabSessionCapture? Capture { get; private set; }

        public Task<LabSessionResult> CompleteAsync(
            LabSessionCapture capture,
            CancellationToken cancellationToken = default)
        {
            Capture = capture;

            var document = new LabSessionEngine().BuildDocument(capture);

            return Task.FromResult(new LabSessionResult
            {
                Document = document,
                Import = new ImportResult
                {
                    Outcome = ImportOutcome.Imported,
                    Document = document
                },
                Documents = [document],
                Imports = [],
                TrialCount = capture.Trials.Count,
                HitCount = capture.Trials.Count(x => x.Hit)
            });
        }
    }
}
