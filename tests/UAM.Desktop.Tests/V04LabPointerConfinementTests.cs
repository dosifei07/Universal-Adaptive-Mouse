using System.Xml.Linq;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Desktop.Shared.Diagnostics;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// The real OS pointer is kept inside the Lab canvas while a block runs. The
/// canvas hides the OS cursor, uses Avalonia pointer capture and, on X11,
/// recentres the pointer when it reaches the edge. Recentre echoes are dropped
/// and counted; every genuine event still produces exactly one trajectory
/// sample, so the drawn cursor depends only on accumulated relative deltas.
/// When confinement is unavailable, the study panel warns and the session is
/// tagged for exclusion.
/// </summary>
public sealed class V04LabPointerConfinementTests
{
    private static LabSessionPlan Plan() =>
        new LabSessionGenerator().GenerateCalibration(
            "participant-1",
            20261201)[0];

    private static LabViewModel RunningLab(
        out CapturingLabService service,
        IPointerAccelerationProbe? probe = null)
    {
        service = new CapturingLabService();

        var lab = new LabViewModel(
            service,
            probe ?? new StubAccelerationProbe(PointerAccelerationState.Disabled));

        lab.StartPlannedSession(
            Plan(),
            "participant-1",
            participantConsented: true);

        return lab;
    }

    [Fact]
    public void DeltaTracker_UsesTheRecentrePointAsTheRelativeOrigin()
    {
        var tracker = new LabPointerDeltaTracker();
        var recentre = new LabPoint(320, 320);

        // The first event only establishes where the pointer is and asks the
        // platform to move it to the canvas centre. It is not a sample.
        Assert.False(tracker.TryReadDelta(
            new LabPoint(100, 100),
            recentre,
            out _,
            out var requested));
        Assert.Equal(recentre, requested);

        // The platform's own recentre event is an echo, not participant input.
        Assert.False(tracker.TryReadDelta(
            recentre,
            null,
            out _,
            out _));

        Assert.True(tracker.TryReadDelta(
            new LabPoint(321, 320),
            null,
            out var delta,
            out _));

        // The movement is measured from the recentre point, not from the far
        // corner where the pointer happened to be before the warp.
        Assert.Equal(new LabPoint(1, 0), delta);
        Assert.Equal(1, tracker.DroppedEventCount);
        Assert.Equal(1, tracker.SampleCount);
    }

    [Fact]
    public void DeltaTracker_DropsTheEchoOfAnInitialRecentre()
    {
        var tracker = new LabPointerDeltaTracker();
        var recentre = new LabPoint(320, 320);

        tracker.MarkRecentre(recentre);

        Assert.False(tracker.TryReadDelta(recentre, null, out _, out _));
        Assert.Equal(1, tracker.DroppedEventCount);
        Assert.Equal(0, tracker.SampleCount);

        Assert.True(tracker.TryReadDelta(
            new LabPoint(325, 320),
            null,
            out var delta,
            out _));
        Assert.Equal(new LabPoint(5, 0), delta);
    }

    [Fact]
    public void DeltaTracker_AbsorbsPixelRoundingInARecentreEcho()
    {
        var tracker = new LabPointerDeltaTracker();
        var recentre = new LabPoint(320, 320);

        tracker.MarkRecentre(recentre);

        // X11 reports whole physical pixels; converting back to canvas
        // coordinates can be a fraction of a logical pixel off the requested
        // point. That is still the warp echo, not participant movement.
        Assert.False(tracker.TryReadDelta(
            new LabPoint(320.5, 320.5),
            null,
            out _,
            out _));
        Assert.Equal(1, tracker.DroppedEventCount);
        Assert.Equal(0, tracker.SampleCount);

        Assert.True(tracker.TryReadDelta(
            new LabPoint(323, 320),
            null,
            out var delta,
            out _));
        Assert.Equal(new LabPoint(3, 0), delta);
    }

    [Fact]
    public void DeltaTracker_AccumulatesOnlyRelativeDeltasAndNeverAddsWarpSamples()
    {
        var tracker = new LabPointerDeltaTracker();
        var recentre = new LabPoint(320, 320);

        tracker.TryReadDelta(
            new LabPoint(100, 100),
            recentre,
            out _,
            out _);

        // Warp echo.
        tracker.TryReadDelta(recentre, null, out _, out _);

        var sum = new LabPoint(0, 0);

        foreach (var position in new[]
                 {
                     new LabPoint(330, 320),
                     new LabPoint(340, 330),
                     new LabPoint(350, 330)
                 })
        {
            Assert.True(tracker.TryReadDelta(
                position,
                null,
                out var delta,
                out _));

            sum = new LabPoint(sum.X + delta.X, sum.Y + delta.Y);
        }

        Assert.Equal(new LabPoint(30, 10), sum);
        Assert.Equal(3, tracker.SampleCount);
        Assert.Equal(1, tracker.DroppedEventCount);
    }

    [Fact]
    public void DeltaTracker_DropsOnlyTheRecentreEcho()
    {
        var tracker = new LabPointerDeltaTracker();
        var recentre = new LabPoint(320, 320);

        tracker.TryReadDelta(new LabPoint(10, 10), recentre, out _, out _);
        tracker.TryReadDelta(recentre, null, out _, out _);
        tracker.TryReadDelta(new LabPoint(320, 320), null, out var delta, out _);

        // A genuine event that happens to report the same position is still a
        // sample: the pointer has not moved, but no input was discarded.
        Assert.Equal(new LabPoint(0, 0), delta);
        Assert.Equal(1, tracker.DroppedEventCount);
        Assert.Equal(1, tracker.SampleCount);

        tracker.Reset();
        Assert.Equal(0, tracker.DroppedEventCount);
        Assert.Equal(0, tracker.SampleCount);
    }

    [Fact]
    public void DeltaTracker_KeepsAGenuineMoveRightAfterARecentreWarp()
    {
        var tracker = new LabPointerDeltaTracker();
        var recentre = new LabPoint(320, 320);

        // Approach the edge, then ask the platform to recentre.
        tracker.TryReadDelta(
            new LabPoint(10, 10),
            recentre,
            out _,
            out var requested);
        Assert.Equal(recentre, requested);

        // The warp echo is not a sample.
        Assert.False(tracker.TryReadDelta(recentre, null, out _, out _));

        // The participant's very next real movement is kept, measured from the
        // recentre point rather than from the edge where the warp started.
        Assert.True(tracker.TryReadDelta(
            new LabPoint(recentre.X + 2, recentre.Y - 3),
            null,
            out var delta,
            out _));
        Assert.Equal(new LabPoint(2, -3), delta);
        Assert.Equal(1, tracker.DroppedEventCount);
        Assert.Equal(1, tracker.SampleCount);
    }

    [Fact]
    public void DeltaTracker_DropsAnEchoThatArrivesAfterAClick()
    {
        var tracker = new LabPointerDeltaTracker();
        var recentre = new LabPoint(320, 320);

        tracker.Reset(new LabPoint(100, 100));

        // The click's own movement is a genuine sample and asks the platform
        // to recentre afterwards.
        Assert.True(tracker.TryReadDelta(
            new LabPoint(105, 100),
            recentre,
            out var click,
            out var requested));
        Assert.Equal(new LabPoint(5, 0), click);
        Assert.Equal(recentre, requested);
        Assert.Equal(1, tracker.SampleCount);

        // The echo caused by that click's recentre arrives next and is dropped.
        Assert.False(tracker.TryReadDelta(recentre, null, out _, out _));
        Assert.Equal(1, tracker.DroppedEventCount);
        Assert.Equal(1, tracker.SampleCount);

        // The next real movement is still measured from the recentre point.
        Assert.True(tracker.TryReadDelta(
            new LabPoint(recentre.X + 1, recentre.Y),
            null,
            out var afterClick,
            out _));
        Assert.Equal(new LabPoint(1, 0), afterClick);
        Assert.Equal(2, tracker.SampleCount);
    }

    [Fact]
    public void Engine_RecordsDroppedEchoesPerBlockInTheCapture()
    {
        static LabTrial Trial(int blockIndex, int trialIndex, int dropped) => new()
        {
            Target = new LabTarget
            {
                Index = trialIndex,
                X = 320,
                Y = 320,
                Radius = 13
            },
            Start = new LabPoint(300, 320),
            End = new LabPoint(320, 320),
            StartMilliseconds = trialIndex * 200,
            EndMilliseconds = (trialIndex + 1) * 200,
            Hit = true,
            BlockIndex = blockIndex,
            TrialIndex = trialIndex,
            DroppedEchoes = dropped
        };

        var capture = new LabSessionCapture
        {
            SessionId = "dropped-echoes",
            StartedUtc = new DateTime(
                2026,
                12,
                1,
                12,
                0,
                0,
                DateTimeKind.Utc),
            Trials =
            [
                Trial(1, 0, 2),
                Trial(1, 1, 1),
                Trial(2, 0, 3)
            ]
        };

        var documents = new LabSessionEngine().BuildDocuments(capture);

        Assert.Equal(
            3,
            documents.Single(x => x.BlockIndex == 1)
                .Capture!.Value.GetProperty("droppedEchoes").GetInt32());
        Assert.Equal(
            3,
            documents.Single(x => x.BlockIndex == 2)
                .Capture!.Value.GetProperty("droppedEchoes").GetInt32());
    }

    private static LabViewModel StartedTwoBlockLab(
        out CapturingLabService service,
        out LabSessionPlan plan)
    {
        plan = new LabSessionGenerator().GenerateInstrumentCheck(
            "echo-block-boundary",
            20261201,
            new LabSessionGeneratorOptions
            {
                TrialsPerBlock = 8,
                DistancesPixels = [100]
            });
        service = new CapturingLabService();
        var lab = new LabViewModel(
            service,
            new StubAccelerationProbe(PointerAccelerationState.Disabled));

        lab.StartPlannedSession(
            plan,
            "participant-1",
            participantConsented: true);

        return lab;
    }

    private static void ClickTargets(LabViewModel lab, int from, int to)
    {
        for (var index = from; index < to; index++)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }
    }

    private static int BlockDroppedEchoes(
        IReadOnlyList<TrainingDocument> documents,
        int blockIndex)
    {
        var capture = documents.Single(x => x.BlockIndex == blockIndex).Capture;

        return capture is null
            ? 0
            : capture.Value.GetProperty("droppedEchoes").GetInt32();
    }

    [Fact]
    public async Task EchoBetweenBlocksGoesToTheFinishedBlock()
    {
        var lab = StartedTwoBlockLab(out var service, out var plan);
        var firstBlockTrials = plan.Blocks[0].Trials.Count;

        ClickTargets(lab, 0, firstBlockTrials);

        // The echo arrived after the last click but before the next block was
        // armed, so it still belongs to the block that just finished.
        lab.ReportPointerConfinement(
            isActive: true,
            detail: "X11 pointer capture and recentre.",
            droppedEvents: 1);
        lab.ArmCurrentBlock();

        ClickTargets(lab, firstBlockTrials, lab.TargetCount);
        await lab.CompleteSessionAsync();

        var documents = new LabSessionEngine().BuildDocuments(service.Capture!);

        Assert.Equal(1, BlockDroppedEchoes(documents, 0));
        Assert.Equal(0, BlockDroppedEchoes(documents, 1));
    }

    [Fact]
    public async Task EchoDuringTheFirstMovementOfTheNewBlockStaysWithItsFirstTrial()
    {
        var lab = StartedTwoBlockLab(out var service, out var plan);
        var firstBlockTrials = plan.Blocks[0].Trials.Count;

        ClickTargets(lab, 0, firstBlockTrials);
        lab.ArmCurrentBlock();

        // The next movement is part of the new block, so its dropped echo is
        // attributed to that block's first trial.
        lab.ReportPointerConfinement(
            isActive: true,
            detail: "X11 pointer capture and recentre.",
            droppedEvents: 1);

        ClickTargets(lab, firstBlockTrials, lab.TargetCount);
        await lab.CompleteSessionAsync();

        var documents = new LabSessionEngine().BuildDocuments(service.Capture!);

        Assert.Equal(0, BlockDroppedEchoes(documents, 0));
        Assert.Equal(1, BlockDroppedEchoes(documents, 1));
    }

    [Fact]
    public async Task BlockStartRecentreEchoGoesToTheNewBlock()
    {
        var lab = StartedTwoBlockLab(out var service, out var plan);
        var firstBlockTrials = plan.Blocks[0].Trials.Count;

        ClickTargets(lab, 0, firstBlockTrials);
        lab.ArmCurrentBlock();

        // Arming happens before the block-start recentre, so the warp echo it
        // causes is the new block's, not the finished block's.
        lab.ReportPointerConfinement(
            isActive: true,
            detail: "X11 pointer capture and recentre.",
            droppedEvents: 1);

        ClickTargets(lab, firstBlockTrials, lab.TargetCount);
        await lab.CompleteSessionAsync();

        var documents = new LabSessionEngine().BuildDocuments(service.Capture!);

        Assert.Equal(0, BlockDroppedEchoes(documents, 0));
        Assert.Equal(1, BlockDroppedEchoes(documents, 1));
    }

    [Fact]
    public async Task SingleBlockAndLegacySessionsKeepTheirEchoAttribution()
    {
        var twoBlocks = new LabSessionGenerator().GenerateInstrumentCheck(
            "single-block-echo",
            20261201,
            new LabSessionGeneratorOptions
            {
                TrialsPerBlock = 8,
                DistancesPixels = [100]
            });
        var singleBlock = twoBlocks with { Blocks = [twoBlocks.Blocks[1]] };

        var plannedService = new CapturingLabService();
        var planned = new LabViewModel(
            plannedService,
            new StubAccelerationProbe(PointerAccelerationState.Disabled));

        planned.StartPlannedSession(
            singleBlock,
            "participant-1",
            participantConsented: true);

        ClickTargets(planned, 0, planned.TargetCount / 2);
        planned.ReportPointerConfinement(
            isActive: true,
            detail: "X11 pointer capture and recentre.",
            droppedEvents: 1);
        ClickTargets(planned, planned.TargetCount / 2, planned.TargetCount);
        await planned.CompleteSessionAsync();

        var plannedDocuments =
            new LabSessionEngine().BuildDocuments(plannedService.Capture!);

        Assert.Single(plannedDocuments);
        Assert.Equal(1, BlockDroppedEchoes(plannedDocuments, 1));

        var legacyService = new CapturingLabService();
        var legacy = new LabViewModel(
            legacyService,
            new StubAccelerationProbe(PointerAccelerationState.Disabled));

        legacy.StartSession(6);
        ClickTargets(legacy, 0, 3);
        legacy.ReportPointerConfinement(
            isActive: true,
            detail: "X11 pointer capture and recentre.",
            droppedEvents: 1);
        ClickTargets(legacy, 3, legacy.TargetCount);
        await legacy.CompleteSessionAsync();

        var legacyTrials = legacyService.Capture!.Trials;
        Assert.Equal(1, legacyTrials.Sum(x => x.DroppedEchoes));
        Assert.All(legacyTrials, x => Assert.Equal(0, x.BlockIndex ?? 0));
    }

    [Fact]
    public async Task ASimulatedClickSequenceKeepsConfinementActiveAndUntagged()
    {
        var lab = RunningLab(out var service);
        var canvas = lab.CanvasMapping.Canvas;

        lab.ReportPointerConfinement(
            isActive: true,
            detail: "X11 pointer capture and recentre.");

        // Press: the canvas captures the pointer.
        lab.ReportPointerCaptureGained("The Lab captured the pointer on press.");

        // Release: Avalonia releases the implicit capture after PointerReleased.
        // That is the app's own click handling, not a confinement failure.
        lab.ReportPointerCaptureLost(
            "Avalonia released capture after the Lab's own button release.",
            appInitiated: true,
            windowFocused: true);

        Assert.True(lab.IsPointerConfinementActive);
        Assert.False(lab.HasPointerConfinementWarning);
        Assert.Empty(lab.PointerConfinementWarning);

        // Next move: capture has been reacquired and the pointer is still in
        // bounds, so confinement remains active.
        Assert.True(lab.ReportPointerMoved(
            canvas.Width / 2,
            canvas.Height / 2,
            canvas,
            "X11 pointer capture and recentre."));

        Assert.True(lab.IsPointerConfinementActive);
        Assert.False(lab.HasPointerConfinementWarning);

        for (var index = 0; index < lab.TargetCount; index++)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }

        await lab.CompleteSessionAsync();

        Assert.Null(service.Capture!.ExclusionReason);
    }

    [Fact]
    public async Task CaptureLossFromWindowDeactivationStillTags()
    {
        var lab = RunningLab(out var service);

        lab.ReportPointerConfinement(
            isActive: true,
            detail: "X11 pointer capture and recentre.");

        lab.ReportPointerCaptureLost(
            "The Lab window lost focus.",
            appInitiated: false,
            windowFocused: false);

        Assert.False(lab.IsPointerConfinementActive);
        Assert.True(lab.HasPointerConfinementWarning);
        Assert.Contains("focus", lab.PointerConfinementWarning);

        for (var index = 0; index < lab.TargetCount; index++)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }

        await lab.CompleteSessionAsync();

        Assert.Equal(
            StudyExclusionReasons.PointerConfinementUnavailable,
            service.Capture!.ExclusionReason);
    }

    [Fact]
    public async Task APointerSeenOutsideTheCanvasStillTags()
    {
        var lab = RunningLab(out var service);
        var canvas = lab.CanvasMapping.Canvas;

        lab.ReportPointerConfinement(
            isActive: true,
            detail: "X11 pointer capture and recentre.");

        Assert.False(lab.ReportPointerMoved(
            canvas.Right + 1,
            canvas.Height / 2,
            canvas,
            "X11 pointer capture and recentre."));

        Assert.False(lab.IsPointerConfinementActive);
        Assert.True(lab.HasPointerConfinementWarning);
        Assert.Contains("outside", lab.PointerConfinementWarning);

        for (var index = 0; index < lab.TargetCount; index++)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }

        await lab.CompleteSessionAsync();

        Assert.Equal(
            StudyExclusionReasons.PointerConfinementUnavailable,
            service.Capture!.ExclusionReason);
    }

    [Fact]
    public void ResetAndANewSessionClearTheConfinementWarning()
    {
        var lab = RunningLab(out _);

        lab.ReportPointerConfinement(
            isActive: false,
            detail: "Wayland does not expose an X11 pointer warp.");

        Assert.True(lab.HasPointerConfinementWarning);

        lab.Reset();

        Assert.False(lab.IsRunning);
        Assert.False(lab.IsPointerConfinementActive);
        Assert.False(lab.HasPointerConfinementWarning);
        Assert.Empty(lab.PointerConfinementWarning);

        lab.StartPlannedSession(
            Plan(),
            "participant-1",
            participantConsented: true);

        Assert.True(lab.IsRunning);
        Assert.False(lab.HasPointerConfinementWarning);
        Assert.Empty(lab.PointerConfinementWarning);
    }

    [Fact]
    public async Task UnavailableConfinementWarnsAndTagsTheCompletedSession()
    {
        var lab = RunningLab(out var service);

        lab.ReportPointerConfinement(
            isActive: false,
            detail: "Wayland does not expose an X11 pointer warp.",
            droppedEvents: 2);

        Assert.True(lab.HasPointerConfinementWarning);
        Assert.Contains("Wayland", lab.PointerConfinementWarning);
        Assert.Contains(
            "exclud",
            lab.PointerConfinementWarning,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, lab.DroppedPointerEvents);

        for (var index = 0; index < lab.TargetCount; index++)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }

        await lab.CompleteSessionAsync();

        Assert.NotNull(service.Capture);
        Assert.Equal(
            StudyExclusionReasons.PointerConfinementUnavailable,
            service.Capture!.ExclusionReason);

        var documents = new LabSessionEngine().BuildDocuments(service.Capture);
        Assert.NotEmpty(documents);
        Assert.All(
            documents,
            document => Assert.Equal(
                StudyExclusionReasons.PointerConfinementUnavailable,
                document.ExclusionReason));

        Assert.Equal(
            2,
            documents
                .Where(x => x.Capture is not null)
                .Sum(x => x.Capture!.Value
                    .GetProperty("droppedEchoes")
                    .GetInt32()));
    }

    [Fact]
    public void TheExclusionTagRoundTripsInTheCanonicalDocument()
    {
        var capture = new LabSessionCapture
        {
            SessionId = "tagged-session",
            StartedUtc = new DateTime(
                2026,
                12,
                1,
                12,
                0,
                0,
                DateTimeKind.Utc),
            ExclusionReason =
                StudyExclusionReasons.PointerConfinementUnavailable,
            Trials =
            [
                new LabTrial
                {
                    Target = new LabTarget
                    {
                        Index = 0,
                        X = 320,
                        Y = 320,
                        Radius = 13
                    },
                    Start = new LabPoint(300, 320),
                    End = new LabPoint(320, 320),
                    StartMilliseconds = 0,
                    EndMilliseconds = 200,
                    Hit = true
                }
            ]
        };

        var document = new LabSessionEngine().BuildDocument(capture);
        var reloaded = TrainingDocumentJson.Deserialize(
            TrainingDocumentJson.Serialize(document));

        Assert.Equal(
            StudyExclusionReasons.PointerConfinementUnavailable,
            reloaded.ExclusionReason);
    }

    [Fact]
    public async Task ConfinementRecoveringStillKeepsTheExclusionTag()
    {
        var lab = RunningLab(out var service);

        lab.ReportPointerConfinement(
            isActive: false,
            detail: "The window lost focus.");
        lab.ReportPointerConfinement(
            isActive: true,
            detail: "X11 pointer capture and recentre.");

        Assert.False(lab.HasPointerConfinementWarning);

        for (var index = 0; index < lab.TargetCount; index++)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }

        await lab.CompleteSessionAsync();

        Assert.Equal(
            StudyExclusionReasons.PointerConfinementUnavailable,
            service.Capture!.ExclusionReason);
    }

    [Fact]
    public async Task AConfinedSessionHasNoWarningAndNoExclusionTag()
    {
        var lab = RunningLab(out var service);

        lab.ReportPointerConfinement(
            isActive: true,
            detail: "X11 pointer capture and recentre.",
            droppedEvents: 3);

        Assert.False(lab.HasPointerConfinementWarning);
        Assert.Equal(3, lab.DroppedPointerEvents);

        for (var index = 0; index < lab.TargetCount; index++)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }

        await lab.CompleteSessionAsync();

        Assert.Null(service.Capture!.ExclusionReason);

        var documents = new LabSessionEngine().BuildDocuments(service.Capture);
        Assert.Equal(
            3,
            documents
                .Where(x => x.Capture is not null)
                .Sum(x => x.Capture!.Value
                    .GetProperty("droppedEchoes")
                    .GetInt32()));
    }

    [Fact]
    public void TheStudyPanelExposesTheConfinementWarning()
    {
        var lab = RunningLab(out _);
        var study = new StudySessionViewModel(
            lab,
            new StubStudySessionAttemptService(),
            new LabSessionGeneratorOptions
            {
                TrialsPerBlock = 4,
                WarmUpTrials = 0,
                DistancesPixels = [100]
            },
            probe: new StubAccelerationProbe(
                PointerAccelerationState.Disabled),
            seedSource: () => 20261201);

        lab.ReportPointerConfinement(
            isActive: false,
            detail: "Wayland does not expose an X11 pointer warp.");

        Assert.True(study.HasPointerConfinementWarning);
        Assert.Equal(
            lab.PointerConfinementWarning,
            study.PointerConfinementWarning);
    }

    [Fact]
    public void TheStudyPanelRendersTheConfinementWarning()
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

        Assert.Contains(
            document.Descendants(ns + "TextBlock"),
            text => text.Attribute("Text")?.Value ==
                    "{Binding Study.PointerConfinementWarning}" &&
                    text.Attribute("IsVisible")?.Value ==
                    "{Binding Study.HasPointerConfinementWarning}");
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    public void TheOsCursorIsHiddenOnlyDuringAFocusedBlock(
        bool isRunning,
        bool isFocused,
        bool expected)
    {
        Assert.Equal(
            expected,
            LabPointerCursorPolicy.ShouldHideOsCursor(isRunning, isFocused));
    }

    [Fact]
    public void TheCanvasStartsWithoutHidingTheCursor()
    {
        // The OS cursor is hidden for a block, not for the whole lifetime of
        // the page, so a stopped Lab must still show a normal cursor.
        var path = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "UAM.Desktop",
            "Controls",
            "LabCanvasControl.cs");

        var source = File.ReadAllText(path);

        Assert.DoesNotContain(
            "Cursor = new Cursor(StandardCursorType.None);",
            source);
        Assert.Contains("StandardCursorType.None", source);
        Assert.Contains("PointerCaptureLost", source);
        Assert.Contains("X11", source);
    }

    private const string ConfinedDetail = "X11 pointer capture and recentre.";

    [Fact]
    public async Task AFullSessionWithoutAFailureSavesUntagged()
    {
        var lab = RunningLab(out var service);

        lab.ReportPointerConfinement(true, ConfinedDetail);

        ClickTargets(lab, 0, lab.TargetCount);

        Assert.True(lab.IsComplete);
        Assert.False(lab.IsRunning);

        await lab.CompleteSessionAsync();

        Assert.Null(service.Capture!.ExclusionReason);
    }

    [Fact]
    public async Task PointerExitAndCaptureReleaseAfterTheFinalTargetSaveUntagged()
    {
        var lab = RunningLab(out var service);
        var canvas = lab.CanvasMapping.Canvas;

        lab.ReportPointerConfinement(true, ConfinedDetail);

        ClickTargets(lab, 0, lab.TargetCount);

        // Teardown after the final target: the cursor is restored, Avalonia
        // releases capture, the pointer travels to Save & import (outside the
        // canvas) and the window can lose focus. None of it is a failure.
        lab.ReportPointerConfinement(
            false,
            "The session ended; the OS cursor was restored.");
        lab.ReportPointerCaptureLost(
            "Avalonia released capture when the session completed.",
            appInitiated: true,
            windowFocused: true);
        Assert.False(lab.ReportPointerMoved(
            canvas.Right + 60,
            canvas.Height / 2,
            canvas,
            "The pointer left the canvas on its way to Save & import."));
        lab.ReportPointerCaptureLost(
            "The Lab window lost focus.",
            appInitiated: false,
            windowFocused: false);

        Assert.False(lab.HasPointerConfinementWarning);

        await lab.CompleteSessionAsync();

        Assert.Null(service.Capture!.ExclusionReason);
    }

    [Fact]
    public async Task AFailureDuringABlockStillTagsTheSession()
    {
        var lab = RunningLab(out var service);
        var half = lab.TargetCount / 2;

        lab.ReportPointerConfinement(true, ConfinedDetail);
        ClickTargets(lab, 0, half);

        lab.ReportPointerConfinement(
            false,
            "The initial X11 pointer recentre failed.");

        Assert.True(lab.IsRunning);
        Assert.True(lab.HasPointerConfinementWarning);

        ClickTargets(lab, half, lab.TargetCount);
        await lab.CompleteSessionAsync();

        Assert.Equal(
            StudyExclusionReasons.PointerConfinementUnavailable,
            service.Capture!.ExclusionReason);
    }

    [Fact]
    public async Task FocusLossDuringABlockStillTagsTheSession()
    {
        var lab = RunningLab(out var service);
        var half = lab.TargetCount / 2;

        lab.ReportPointerConfinement(true, ConfinedDetail);
        ClickTargets(lab, 0, half);

        lab.ReportPointerCaptureLost(
            "The Lab window lost focus.",
            appInitiated: false,
            windowFocused: false);

        Assert.True(lab.HasPointerConfinementWarning);

        ClickTargets(lab, half, lab.TargetCount);
        await lab.CompleteSessionAsync();

        Assert.Equal(
            StudyExclusionReasons.PointerConfinementUnavailable,
            service.Capture!.ExclusionReason);
    }

    [Fact]
    public async Task FocusLossAfterTheFinalTargetDoesNotTagTheSession()
    {
        var lab = RunningLab(out var service);

        lab.ReportPointerConfinement(true, ConfinedDetail);
        ClickTargets(lab, 0, lab.TargetCount);

        lab.ReportPointerCaptureLost(
            "The Lab window lost focus.",
            appInitiated: false,
            windowFocused: false);

        Assert.False(lab.HasPointerConfinementWarning);

        await lab.CompleteSessionAsync();

        Assert.Null(service.Capture!.ExclusionReason);
    }

    [Fact]
    public async Task TheStudyPanelCalibrationFlowTagsExactlyLikeThePlainLabFlow()
    {
        var plain = RunningLab(out var plainService);

        plain.ReportPointerConfinement(true, ConfinedDetail);
        ClickTargets(plain, 0, plain.TargetCount);
        plain.ReportPointerConfinement(
            false,
            "The session ended; the OS cursor was restored.");
        plain.ReportPointerCaptureLost(
            "The Lab window lost focus.",
            appInitiated: false,
            windowFocused: false);
        await plain.CompleteSessionAsync();

        Assert.Null(plainService.Capture!.ExclusionReason);

        // The study panel runs the same LabViewModel, so the same sequence must
        // reach the same verdict for a calibration session.
        var (study, studyService) = CalibrationStudy();

        study.Start();

        Assert.True(study.IsRunning, study.ErrorMessage);

        var lab = study.Lab;

        lab.ReportPointerConfinement(true, ConfinedDetail);
        ClickTargets(lab, 0, lab.TargetCount);
        lab.ReportPointerConfinement(
            false,
            "The session ended; the OS cursor was restored.");
        lab.ReportPointerCaptureLost(
            "The Lab window lost focus.",
            appInitiated: false,
            windowFocused: false);
        await lab.CompleteSessionAsync();

        Assert.Equal(
            plainService.Capture.ExclusionReason,
            studyService.Capture!.ExclusionReason);
        Assert.Null(studyService.Capture.ExclusionReason);
        Assert.All(
            new LabSessionEngine().BuildDocuments(studyService.Capture),
            document => Assert.Null(document.ExclusionReason));
    }

    [Fact]
    public async Task AStudyPanelCalibrationFailureDuringABlockStillTags()
    {
        var (study, service) = CalibrationStudy();

        study.Start();

        var lab = study.Lab;
        var half = lab.TargetCount / 2;

        lab.ReportPointerConfinement(true, ConfinedDetail);
        ClickTargets(lab, 0, half);

        lab.ReportPointerCaptureLost(
            "The Lab window lost focus.",
            appInitiated: false,
            windowFocused: false);

        Assert.True(study.HasPointerConfinementWarning, study.ErrorMessage);

        ClickTargets(lab, half, lab.TargetCount);
        await lab.CompleteSessionAsync();

        Assert.Equal(
            StudyExclusionReasons.PointerConfinementUnavailable,
            service.Capture!.ExclusionReason);
    }

    private static (StudySessionViewModel Study, CapturingLabService Service) CalibrationStudy()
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

    [Fact]
    public async Task TheTraceSinkWritesTimestampedEventsOnlyWhenEnabled()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "uam-trace-tests",
            Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, UamTrace.DefaultFileName);

        UamTrace.DetachListener();

        try
        {
            Environment.SetEnvironmentVariable(UamTrace.EnableVariable, "1");
            Environment.SetEnvironmentVariable(UamTrace.FileVariable, path);

            var lab = StartedTwoBlockLab(out _, out var plan);
            var firstBlockTrials = plan.Blocks[0].Trials.Count;

            lab.ReportPointerConfinement(true, ConfinedDetail);
            ClickTargets(lab, 0, firstBlockTrials);
            lab.ArmCurrentBlock();
            lab.ReportPointerConfinement(
                false,
                "The initial X11 pointer recentre failed.");

            ClickTargets(lab, firstBlockTrials, lab.TargetCount);
            await lab.CompleteSessionAsync();

            Assert.True(UamTrace.IsEnabled);

            // Close the sink first: on Windows a reader that does not share
            // write access cannot open a file the trace writer still holds.
            UamTrace.DetachListener();

            var lines = File.ReadAllLines(path);

            Assert.NotEmpty(lines);
            Assert.All(
                lines,
                line => Assert.Matches(
                    @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z ",
                    line));
            Assert.Contains(
                lines,
                line => line.Contains("Lab block armed", StringComparison.Ordinal));
            Assert.Contains(
                lines,
                line => line.Contains(
                    StudyExclusionReasons.PointerConfinementUnavailable,
                    StringComparison.Ordinal));
            Assert.Contains(
                lines,
                line => line.Contains("Lab session save", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable(UamTrace.EnableVariable, null);
            Environment.SetEnvironmentVariable(UamTrace.FileVariable, null);
            UamTrace.DetachListener();

            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void TheTraceSinkStaysOffUnlessTheEnvironmentEnablesIt()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "uam-trace-tests",
            Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, UamTrace.DefaultFileName);

        UamTrace.DetachListener();

        try
        {
            Environment.SetEnvironmentVariable(UamTrace.EnableVariable, null);
            Environment.SetEnvironmentVariable(UamTrace.FileVariable, path);

            UamTrace.Write("this line must not reach the file");

            Assert.False(UamTrace.IsEnabled);
            Assert.False(File.Exists(path));
        }
        finally
        {
            Environment.SetEnvironmentVariable(UamTrace.EnableVariable, null);
            Environment.SetEnvironmentVariable(UamTrace.FileVariable, null);
            UamTrace.DetachListener();
        }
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
