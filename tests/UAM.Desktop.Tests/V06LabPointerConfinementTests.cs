using System.Xml.Linq;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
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
public sealed class V06LabPointerConfinementTests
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
    }

    [Fact]
    public void TheStudyPanelExposesTheConfinementWarning()
    {
        var lab = RunningLab(out _);
        var study = new StudySessionViewModel(
            lab,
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
