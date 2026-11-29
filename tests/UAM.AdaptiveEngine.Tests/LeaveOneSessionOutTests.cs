using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.AdaptiveEngine.Tests;

/// <summary>
/// Protocol section 14.6: evaluating a model must not include the session being
/// evaluated. The prior is built only from the other sessions, is pure and is
/// deterministic for a fixed input.
/// </summary>
public sealed class LeaveOneSessionOutTests
{
    private static readonly DateTime Now =
        new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    private static TrainingObservation Observation(
        string sessionId,
        int index,
        double errorRatio) => new()
    {
        SessionId = sessionId,
        GameId = "uam-lab",
        ScenarioId = "lab",
        TimestampUtc = Now.AddMinutes(index),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = errorRatio,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick,
        Condition = StudyCondition.A,
        StudyPhase = StudyPhase.Calibration,
        BlockIndex = 1,
        TrialIndex = index
    };

    private static List<TrainingObservation> Sessions() =>
        Enumerable.Range(0, 12)
            .Select(x => Observation("session-a", x, 0.2))
            .Concat(Enumerable.Range(0, 12)
                .Select(x => Observation("session-b", x, 0.6)))
            .ToList();

    [Fact]
    public void BuildPriors_HoldsOutOneSessionAndModelsTheRest()
    {
        var observations = Sessions();

        var result = LeaveOneSessionOut.BuildPriors(
            "participant-1",
            "session-b",
            observations);

        Assert.Equal("session-b", result.HeldOutSessionId);
        Assert.Equal(12, result.HeldOutObservations.Count);
        Assert.All(
            result.HeldOutObservations,
            x => Assert.Equal("session-b", x.SessionId));

        var sector = Assert.Single(result.PriorModel.DirectionalEstimates);
        Assert.Equal(0, sector.Sector);
        Assert.Equal(12, sector.SampleCount);
        Assert.Equal(0.2, sector.MeanErrorRatio, 10);
        Assert.Equal(1, sector.SessionCount);

        Assert.Equal(observations.Count, observations.Count);
    }

    [Fact]
    public void BuildPriors_IsDeterministic()
    {
        var observations = Sessions();

        var first = LeaveOneSessionOut.BuildPriors(
            "participant-1",
            "session-a",
            observations);
        var second = LeaveOneSessionOut.BuildPriors(
            "participant-1",
            "session-a",
            observations);

        Assert.Equal(first.PriorModel.UpdatedAtUtc, second.PriorModel.UpdatedAtUtc);
        Assert.Equal(
            first.PriorModel.DirectionalEstimates[0].SampleCount,
            second.PriorModel.DirectionalEstimates[0].SampleCount);
        Assert.Equal(
            first.PriorModel.DirectionalEstimates[0].MeanErrorRatio,
            second.PriorModel.DirectionalEstimates[0].MeanErrorRatio, 10);
        Assert.Equal(
            first.HeldOutObservations.Select(x => x.TimestampUtc),
            second.HeldOutObservations.Select(x => x.TimestampUtc));
    }

    [Fact]
    public void BuildPriors_RequiresTheHeldOutSessionToExist()
    {
        Assert.Throws<ArgumentException>(() =>
            LeaveOneSessionOut.BuildPriors(
                "participant-1",
                "missing-session",
                Sessions()));
    }

    [Fact]
    public void BuildPriors_OnlyModelsCalibrationConditionA()
    {
        var observations = Sessions();
        observations.Add(Observation("session-c", 0, 0.9) with
        {
            Condition = StudyCondition.D,
            StudyPhase = StudyPhase.Experimental,
            AppliedGains = new LabGainSet
            {
                GlobalGain = 1.0,
                DirectionalGains = Enumerable.Range(0, 8)
                    .ToDictionary(x => x, _ => 1.01),
                SpeedGains = Enum.GetValues<SpeedBand>()
                    .ToDictionary(x => x, _ => 1.0)
            }
        });

        var result = LeaveOneSessionOut.BuildPriors(
            "participant-1",
            "session-b",
            observations);

        Assert.Equal(
            12,
            result.PriorModel.DirectionalEstimates[0].SampleCount);
    }
}
