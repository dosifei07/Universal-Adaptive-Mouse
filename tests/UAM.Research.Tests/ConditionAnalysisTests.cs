using UAM.Core.Models;

namespace UAM.Research.Tests;

/// <summary>
/// The offline v0.4 condition analysis belongs to the research project: it is
/// deliberately unreachable from the application, desktop UI and CLI.
/// </summary>
public sealed class ConditionAnalysisTests
{
    private static readonly DateTime Now =
        new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    private static TrainingObservation Observation(
        int index,
        StudyCondition condition,
        double errorRatio) => new()
    {
        SessionId = "analysis-session",
        GameId = "uam-lab",
        ScenarioId = "lab",
        TimestampUtc = Now.AddSeconds(index),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = errorRatio,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick,
        Condition = condition,
        StudyPhase = StudyPhase.Experimental,
        BlockIndex = condition == StudyCondition.A ? 1 : 2,
        TrialIndex = index,
        TargetDistancePixels = 150,
        TargetDiameterPixels = 20,
        AppliedGains = condition == StudyCondition.A
            ? LabGainSet.Neutral()
            : new LabGainSet
            {
                GlobalGain = 1.0,
                DirectionalGains = Enumerable.Range(0, 8)
                    .ToDictionary(x => x, _ => 1.01),
                SpeedGains = Enum.GetValues<SpeedBand>()
                    .ToDictionary(x => x, _ => 1.0)
            }
    };

    [Fact]
    public void Analyze_ReportsBaselineAndEachCondition()
    {
        var observations = Enumerable.Range(0, 16)
            .Select(x => Observation(x, StudyCondition.A, 0.20))
            .Concat(Enumerable.Range(16, 16)
                .Select(x => Observation(x, StudyCondition.D, 0.05)))
            .ToList();

        var report = new ConditionAnalysisTool(
            new ConditionAnalysisOptions { WarmUpTrialsPerBlock = 0 })
            .Analyze("participant-1", observations);

        Assert.Equal("A", report.BaselineLabel);
        Assert.Equal(2, report.Conditions.Count);
        Assert.Equal(16, report.Conditions.Single(x => x.Condition == StudyCondition.A)
            .ScoredCount);

        var comparison = Assert.Single(
            report.Comparisons,
            x => x.ConditionLabel == "D");

        Assert.True(comparison.AbsoluteErrorDelta < 0);
        Assert.Equal(
            [0],
            report.Conditions
                .Single(x => x.Condition == StudyCondition.A)
                .Sectors
                .Select(x => x.Sector)
                .ToArray());
    }

    [Fact]
    public void Analyze_ExcludesTheFirstTrialsOfAScoredBlock()
    {
        var observations = Enumerable.Range(0, 20)
            .Select(x => Observation(x, StudyCondition.A, 0.1))
            .ToList();

        var report = new ConditionAnalysisTool(
            new ConditionAnalysisOptions { WarmUpTrialsPerBlock = 16 })
            .Analyze("participant-1", observations);

        var metrics = Assert.Single(report.Conditions);
        Assert.Equal(16, metrics.BlockWarmUpExcludedCount);
        Assert.Equal(4, metrics.ScoredCount);
    }

    [Fact]
    public void Analyze_OmitsExclusionTaggedSessions()
    {
        var observations = Enumerable.Range(0, 16)
            .Select(x => Observation(x, StudyCondition.A, 0.1) with
            {
                ExclusionReason =
                    StudyExclusionReasons.PointerConfinementUnavailable
            })
            .ToList();

        var report = new ConditionAnalysisTool(
            new ConditionAnalysisOptions { WarmUpTrialsPerBlock = 0 })
            .Analyze("participant-1", observations);

        Assert.Empty(report.Conditions);
        Assert.Empty(report.Comparisons);
        Assert.False(report.HasData);
        Assert.Null(report.BaselineLabel);
    }
}
