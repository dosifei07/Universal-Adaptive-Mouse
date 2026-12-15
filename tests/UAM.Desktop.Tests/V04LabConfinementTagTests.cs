using Avalonia.Headless.XUnit;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Controls;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// A session may only be tagged pointer-confinement-unavailable when a block
/// that was actually confined lost its confinement, or when the platform
/// refused to start it. A canvas that sees a block open while it is not in the
/// visual tree — the page was rebuilt after navigation, so the old canvas is
/// still subscribed to the page's view model — must not tag the session.
/// </summary>
public sealed class V04LabConfinementTagTests
{
    private const string ConfinedDetail = "X11 pointer capture and recentre.";

    /// <summary>
    /// The app's session start, canvas side: the page hands the canvas its view
    /// model on DataContextChanged (the control is not attached yet), then the
    /// block opens — SessionId changes, the surface resets, the session state
    /// is updated — and only then does the attached canvas begin confinement.
    /// </summary>
    [AvaloniaFact]
    public async Task ASessionThatStartsWhileTheCanvasIsDetachedIsLeftUntagged()
    {
        var service = new CapturingLabService();
        var lab = new LabViewModel(
            service,
            new StubAccelerationProbe(PointerAccelerationState.Disabled));

        var canvas = new LabCanvasControl { Lab = lab };

        lab.StartSession();

        Assert.True(lab.IsRunning);
        Assert.False(lab.HasPointerConfinementWarning);
        Assert.Equal(string.Empty, lab.PointerConfinementWarning);

        // The block ran to the end with nothing confined by this canvas, and
        // the session it produces carries no exclusion tag.
        ClickTargets(lab, lab.TargetCount);
        await lab.CompleteSessionAsync();

        Assert.Null(service.Capture!.ExclusionReason);
    }

    /// <summary>
    /// Ending confinement that was never started is a no-op for tagging even
    /// with a block running: the canvas cleans up, but no failure happened.
    /// </summary>
    [AvaloniaFact]
    public void EndingConfinementThatWasNeverStartedLeavesARunningBlockUntagged()
    {
        var service = new CapturingLabService();
        var lab = new LabViewModel(
            service,
            new StubAccelerationProbe(PointerAccelerationState.Disabled));

        lab.StartSession();

        Assert.True(lab.IsRunning);

        // A second canvas is given the running session's view model while it is
        // not attached; its first session-state update ends confinement.
        var canvas = new LabCanvasControl { Lab = lab };

        Assert.False(lab.HasPointerConfinementWarning);
        Assert.False(lab.IsPointerConfinementActive);

        ClickTargets(lab, lab.TargetCount);
        Assert.Equal(lab.TargetCount, lab.TrialCount);
    }

    /// <summary>
    /// Every failure that happens while the block really was confined still
    /// reports: losing focus, the canvas leaving the visual tree, the pointer
    /// being seen outside the canvas, and a failed warp.
    /// </summary>
    [AvaloniaFact]
    public void EndingConfinementThatWasRunningReportsTheFailure()
    {
        var reasons = new[]
        {
            "The Lab window lost focus.",
            "The Lab canvas left the visual tree.",
            LabPointerConfinementPolicy.DescribeOutside(
                LabBounds.FromSize(640, 640),
                700,
                320),
            "The X11 pointer warp failed."
        };

        foreach (var reason in reasons)
        {
            var state = new LabPointerConfinementState();

            state.Started(ConfinedDetail);

            Assert.True(state.IsActive);
            Assert.True(state.End(reason));
            Assert.False(state.IsActive);
            Assert.Equal(reason, state.Detail);
        }
    }

    /// <summary>
    /// A platform that refuses to confine still tags the block, but the refusal
    /// is reported where it happens; a later end has nothing running and must
    /// not report again.
    /// </summary>
    [AvaloniaFact]
    public void ARefusedStartIsReportedOnceAndNotAgainWhenItEnds()
    {
        var state = new LabPointerConfinementState();

        state.Refused("No X11 pointer warp is available on this platform.");

        Assert.False(state.IsActive);
        Assert.Equal(
            "No X11 pointer warp is available on this platform.",
            state.Detail);
        Assert.False(state.End("The Lab is not attached."));
    }

    private static void ClickTargets(LabViewModel lab, int count)
    {
        for (var index = 0; index < count && lab.HasCurrentTarget; index++)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }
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
