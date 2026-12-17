using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Core.Validation;
using UAM.Input;

namespace UAM.Input.Tests;

/// <summary>
/// The opt-in aggregate collector lives in the input layer and keeps only
/// fixed counters and coarse buckets. These tests pin its counters, sector
/// and magnitude classification, lifecycle statuses and cap behaviour.
/// </summary>
public sealed class TransformationRunCaptureTests
{
    private static TransformationRunCaptureContext Context() => new()
    {
        Id = "run_test",
        StartedAtUtc = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc),
        AppVersion = "1.2.7",
        Platform = "linux",
        ApplicationBoundary = "notepad.exe",
        GainModeDescription = InputTransformationRequest.SimpleGainModeDescription,
        HorizontalGain = 1.2,
        VerticalGain = 1.0,
        AdapterDescription = "test adapter"
    };

    [Fact]
    public void Collector_RecordsCountersAndCoarseBuckets()
    {
        var collector = new TransformationRunCollector(Context());

        collector.RecordBoundary(false);
        collector.RecordBoundary(true);
        collector.RecordBoundary(true);
        collector.RecordBoundary(false);
        collector.RecordBoundary(true);

        // Right 30 px, up 200 px, left 200 px, down-right 3/4 px (5 px).
        collector.RecordTransformed(30, 0);
        collector.RecordTransformed(0, -200);
        collector.RecordTransformed(-200, 0);
        collector.RecordTransformed(3, 4);
        collector.RecordPassedThrough();
        collector.RecordPassedThrough();
        collector.RecordPanic();
        collector.RecordResume();
        collector.RecordInjectionFailure();
        collector.RecordBoundaryProbeUnavailable();

        var summary = collector.Complete();

        Assert.Equal(TransformationRunStatus.Completed, summary.Status);
        Assert.Equal("run_test", summary.Id);
        Assert.Equal("linux", summary.Platform);
        Assert.Equal("notepad.exe", summary.ApplicationBoundary);
        Assert.Equal(1.2, summary.HorizontalGain);
        Assert.Equal(2, summary.BoundaryMatchCount);
        Assert.Equal(4, summary.TransformedEvents);
        Assert.Equal(2, summary.PassedThroughEvents);
        Assert.Equal(1, summary.PanicActivations);
        Assert.Equal(1, summary.ResumeActivations);
        Assert.Equal(1, summary.InjectionFailureCount);
        Assert.True(summary.BoundaryProbeUnavailable);
        Assert.False(summary.CapReached);
        Assert.False(summary.IsPartial);

        Assert.Equal([1, 0, 1, 0, 1, 0, 0, 1], summary.DirectionSectorCounts);
        Assert.Equal([0, 0, 1, 1, 0, 2], summary.MagnitudeBucketCounts);

        // The completed record still satisfies the versioned validator and
        // round-trips through the canonical JSON format.
        TransformationRunSummaryValidator.Validate(summary);
        var restored = TransformationRunSummaryJson.Deserialize(
            TransformationRunSummaryJson.Serialize(summary));
        Assert.Equal(summary.DirectionSectorCounts, restored.DirectionSectorCounts);
        Assert.Equal(summary.MagnitudeBucketCounts, restored.MagnitudeBucketCounts);
    }

    [Fact]
    public void Collector_FinalizesOnlyOnce()
    {
        var collector = new TransformationRunCollector(Context());
        collector.RecordTransformed(10, 0);

        var first = collector.Complete(TransformationRunStatus.ApplicationQuit);
        var second = collector.Complete(TransformationRunStatus.Completed);

        Assert.Same(first, second);
        Assert.Equal(TransformationRunStatus.ApplicationQuit, second.Status);
        Assert.Equal(1, first.TransformedEvents);
    }

    [Fact]
    public void Collector_MarksACappedRunTruncatedAndPartial()
    {
        var collector = new TransformationRunCollector(Context(), maximumTrackedEvents: 2);

        collector.RecordTransformed(10, 0);
        collector.RecordTransformed(20, 0);
        collector.RecordTransformed(30, 0);

        var summary = collector.Complete();

        Assert.Equal(TransformationRunStatus.Truncated, summary.Status);
        Assert.True(summary.CapReached);
        Assert.True(summary.IsPartial);
        Assert.Equal(3, summary.TransformedEvents);
        Assert.Equal(2, summary.DirectionSectorCounts.Sum());
        Assert.Equal(2, summary.MagnitudeBucketCounts.Sum());
    }

    [Fact]
    public void Collector_IgnoresNonFiniteAndZeroDeltas()
    {
        var collector = new TransformationRunCollector(Context());

        collector.RecordTransformed(double.NaN, 1);
        collector.RecordTransformed(1, double.PositiveInfinity);
        collector.RecordTransformed(0, 0);

        var summary = collector.Complete();

        Assert.Equal(0, summary.TransformedEvents);
        Assert.Equal(0, summary.DirectionSectorCounts.Sum());
    }

    [Fact]
    public void InterruptedAndFailedRecordsStayHonestAndValid()
    {
        var interrupted = TransformationRunCollector.CreateInterrupted(
            Context(),
            new DateTime(2026, 12, 17, 9, 1, 0, DateTimeKind.Utc));

        Assert.Equal(TransformationRunStatus.Interrupted, interrupted.Status);
        Assert.True(interrupted.IsPartial);
        Assert.Equal(0, interrupted.TransformedEvents);
        Assert.Equal(8, interrupted.DirectionSectorCounts.Count);
        Assert.Equal(6, interrupted.MagnitudeBucketCounts.Count);
        TransformationRunSummaryValidator.Validate(interrupted);

        var failed = TransformationRunCollector.CreateCaptureFailed(Context());

        Assert.Equal(TransformationRunStatus.CaptureFailed, failed.Status);
        Assert.True(failed.IsPartial);
        TransformationRunSummaryValidator.Validate(failed);
    }

    [Fact]
    public void Request_HasNoRunObserverUnlessTheUserOptedIn()
    {
        var request = new InputTransformationRequest
        {
            ApplicationBoundary = "notepad.exe",
            HorizontalGain = 1.2,
            UserActivated = true
        };

        Assert.Null(request.RunObserver);
    }
}
