using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.AdaptiveEngine.Tests;

/// <summary>
/// The session trend that the History page and `UAM.Cli progress` share. It is
/// descriptive: a lower mean absolute error is better, so a negative slope is
/// an improvement.
/// </summary>
public sealed class ProgressAnalyzerTests
{
    private static readonly DateTime Start = TestData.BaseTimestamp.AddDays(-5);

    private static IReadOnlyList<TrainingObservation> Session(
        string sessionId,
        double errorRatio,
        int dayOffset,
        int count = 10,
        bool hit = true)
    {
        var start = Start.AddDays(dayOffset);

        return Enumerable.Range(0, count)
            .Select(index => TestData.Observation(
                sessionId: sessionId,
                errorRatio: errorRatio,
                timestampUtc: start.AddSeconds(index),
                hit: hit))
            .ToList();
    }

    [Fact]
    public void Build_OrdersSessionsByStartAndComputesMetrics()
    {
        var trend = ProgressAnalyzer.Build(
        [
            .. Session("later", 0.10, dayOffset: 1),
            .. Session("earlier", 0.20, dayOffset: 0)
        ]);

        Assert.Equal(2, trend.SessionCount);
        Assert.Equal("earlier", trend.Sessions[0].SessionId);
        Assert.Equal("later", trend.Sessions[1].SessionId);

        var first = trend.Sessions[0];
        Assert.Equal(10, first.TrialCount);
        Assert.Equal(10, first.HitCount);
        Assert.Equal(1.0, first.HitRate, precision: 6);
        Assert.Equal(0.20, first.MeanAbsoluteErrorRatio, precision: 6);
        Assert.Equal(400, first.MeanAcquisitionTimeMs, precision: 6);
        Assert.True(first.EndedUtc > first.StartedUtc);
    }

    [Fact]
    public void Build_SkipsTaggedAndWarmUpRows()
    {
        var rows = Session("session", 0.10, dayOffset: 0).ToList();

        rows.Add(TestData.Observation(
            sessionId: "session",
            errorRatio: 1.0,
            timestampUtc: Start.AddMinutes(10)) with
        {
            IsWarmUp = true
        });

        rows.Add(TestData.Observation(
            sessionId: "session",
            errorRatio: 1.0,
            timestampUtc: Start.AddMinutes(11)) with
        {
            ExclusionReason = "hardware-fault"
        });

        var point = Assert.Single(ProgressAnalyzer.Build(rows).Sessions);

        Assert.Equal(10, point.TrialCount);
        Assert.Equal(0.10, point.MeanAbsoluteErrorRatio, precision: 6);
    }

    [Fact]
    public void Build_IgnoresAdjustedConditions()
    {
        var row = TestData.Observation(
            sessionId: "experimental",
            errorRatio: 0.5,
            timestampUtc: Start) with
        {
            Condition = StudyCondition.B
        };

        Assert.Empty(ProgressAnalyzer.Build([row]).Sessions);
    }

    [Fact]
    public void Build_DropsSessionsWithoutAScoredTrial()
    {
        var rows = Session("excluded", 0.10, dayOffset: 0)
            .Select(row => row with { ExclusionReason = "participant-withdrew" })
            .ToList();

        Assert.Empty(ProgressAnalyzer.Build(rows).Sessions);
    }

    [Fact]
    public void Trend_ReportsWhenTheErrorFalls()
    {
        var trend = ProgressAnalyzer.Build(
        [
            .. Session("s1", 0.20, 0),
            .. Session("s2", 0.16, 1),
            .. Session("s3", 0.12, 2),
            .. Session("s4", 0.08, 3)
        ]);

        Assert.True(trend.HasTrend);
        Assert.True(trend.IsImproving);
        Assert.Equal(-0.04, trend.SlopePerSession, precision: 6);
        Assert.Equal(-0.6, trend.ChangeRatio, precision: 6);
        Assert.Equal(0.20, trend.FirstError, precision: 6);
        Assert.Equal(0.08, trend.LastError, precision: 6);
        Assert.Equal("s4", trend.BestSession?.SessionId);
    }

    [Fact]
    public void Trend_ReportsWhenTheErrorRises()
    {
        var trend = ProgressAnalyzer.Build(
        [
            .. Session("s1", 0.08, 0),
            .. Session("s2", 0.10, 1),
            .. Session("s3", 0.12, 2)
        ]);

        Assert.True(trend.HasTrend);
        Assert.False(trend.IsImproving);
        Assert.True(trend.SlopePerSession > 0);
        Assert.True(trend.ChangeRatio > 0);
        Assert.Equal("s1", trend.BestSession?.SessionId);
    }

    [Fact]
    public void Trend_StaysFlatWhenTheChangeIsSmallerThanTheSpread()
    {
        // The error drops a little from the first to the last session, but one
        // noisy middle session spreads the means wider than that drop.
        var trend = ProgressAnalyzer.Build(
        [
            .. Session("s1", 0.10, 0),
            .. Session("s2", 0.18, 1),
            .. Session("s3", 0.09, 2)
        ]);

        Assert.True(trend.HasTrend);
        Assert.True(trend.SlopePerSession < 0);
        Assert.True(Math.Abs(trend.ChangeAcrossSessions) <= trend.Consistency);
        Assert.False(trend.IsImproving);
        Assert.False(trend.IsGettingWorse);
        Assert.True(trend.IsFlat);
        Assert.Equal(TrendDirection.Flat, trend.Direction);
    }

    [Fact]
    public void Trend_NeedsThreeSessions()
    {
        var trend = ProgressAnalyzer.Build(
        [
            .. Session("s1", 0.12, 0),
            .. Session("s2", 0.10, 1)
        ]);

        Assert.False(trend.HasTrend);
        Assert.False(trend.IsImproving);
        Assert.Equal(2, trend.SessionCount);
        Assert.Equal("s2", trend.BestSession?.SessionId);
    }

    [Fact]
    public void Trend_DetectsAPlateauInTheLastThreeSessions()
    {
        var trend = ProgressAnalyzer.Build(
        [
            .. Session("s1", 0.20, 0),
            .. Session("s2", 0.080, 1),
            .. Session("s3", 0.085, 2),
            .. Session("s4", 0.089, 3)
        ]);

        Assert.True(trend.IsPlateau);
    }

    [Fact]
    public void Trend_IsNotAPlateauWhenTheLastThreeSessionsDiffer()
    {
        var trend = ProgressAnalyzer.Build(
        [
            .. Session("s1", 0.20, 0),
            .. Session("s2", 0.18, 1),
            .. Session("s3", 0.10, 2),
            .. Session("s4", 0.08, 3)
        ]);

        Assert.False(trend.IsPlateau);
    }

    [Fact]
    public void Trend_ConsistencyIsTheSpreadOfTheSessionMeans()
    {
        var same = ProgressAnalyzer.Build(
        [
            .. Session("s1", 0.10, 0),
            .. Session("s2", 0.10, 1),
            .. Session("s3", 0.10, 2)
        ]);

        Assert.Equal(0, same.Consistency, precision: 9);

        var spread = ProgressAnalyzer.Build(
        [
            .. Session("s1", 0.10, 0),
            .. Session("s2", 0.08, 1),
            .. Session("s3", 0.12, 2)
        ]);

        Assert.True(spread.Consistency > 0.01);
    }

    [Fact]
    public void EmptyInput_GivesAnEmptyTrend()
    {
        var trend = ProgressAnalyzer.Build([]);

        Assert.Equal(0, trend.SessionCount);
        Assert.False(trend.HasTrend);
        Assert.Null(trend.BestSession);
        Assert.Equal(0, trend.ChangeRatio);
    }
}
