using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.Research.Tests;

/// <summary>
/// Protocol sections 8.1, 8.2 and 14.5: every bucket reports its dispersion
/// and its reliability across sessions, not only a mean.
/// </summary>
public sealed class DispersionTests
{
    private static readonly DateTime Now =
        new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    private static TrainingObservation Observation(
        string sessionId,
        int index,
        double errorRatio,
        double directionDegrees = 0,
        double speed = 650) => new()
    {
        SessionId = sessionId,
        GameId = "uam-lab",
        ScenarioId = "lab",
        TimestampUtc = Now.AddMinutes(index),
        DirectionDegrees = directionDegrees,
        SpeedPixelsPerSecond = speed,
        SignedErrorRatio = errorRatio,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick,
        Condition = StudyCondition.A,
        StudyPhase = StudyPhase.Calibration,
        BlockIndex = 1,
        TrialIndex = index
    };

    [Fact]
    public void Build_ReportsVarianceAndSessionReliabilityPerBucket()
    {
        var observations = Enumerable.Range(0, 12)
            .Select(x => Observation("session-a", x, 0.1 + x * 0.01))
            .Concat(Enumerable.Range(0, 12)
                .Select(x => Observation("session-b", x, 0.4 + x * 0.01)))
            .ToList();

        var model = new PerformanceAnalyzer()
            .Analyze("participant-1", observations);

        var report = Dispersion.Build(model);

        Assert.Equal("participant-1", report.PlayerId);
        Assert.True(report.HasData);

        var sector = Assert.Single(
            report.Buckets,
            x => x.Kind == DispersionBucketKinds.Sector && x.Label == "0");

        Assert.Equal(24, sector.SampleCount);
        Assert.Equal(2, sector.SessionCount);
        Assert.True(sector.Variance > 0);
        Assert.InRange(sector.CrossSessionReliability, 0, 1);
        Assert.True(sector.CrossSessionReliability > 0);

        var speed = Assert.Single(
            report.Buckets,
            x => x.Kind == DispersionBucketKinds.Speed &&
                 x.Label == nameof(SpeedBand.Medium));

        Assert.Equal(24, speed.SampleCount);
        Assert.Equal(2, speed.SessionCount);
    }

    [Fact]
    public void Build_UsesOneEntryPerSectorAndSpeedBand()
    {
        var observations = Enumerable.Range(0, 8)
            .SelectMany(sector => Enumerable.Range(0, 12)
                .Select(x => Observation(
                    "session-a",
                    x,
                    0.05,
                    directionDegrees: sector * 45.0,
                    speed: sector < 3 ? 200 : sector < 6 ? 650 : 1000)))
            .ToList();

        var model = new PerformanceAnalyzer()
            .Analyze("participant-1", observations);

        var report = Dispersion.Build(model);

        Assert.Equal(8, report.Buckets.Count(x =>
            x.Kind == DispersionBucketKinds.Sector));
        Assert.Equal(3, report.Buckets.Count(x =>
            x.Kind == DispersionBucketKinds.Speed));
    }

    [Fact]
    public void Build_EmptyModelHasNoBuckets()
    {
        var report = Dispersion.Build(PlayerModel.Empty("participant-1"));

        Assert.False(report.HasData);
        Assert.Empty(report.Buckets);
    }
}
