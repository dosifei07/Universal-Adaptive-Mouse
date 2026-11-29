using UAM.Core.Models;

namespace UAM.Research.Tests;

/// <summary>
/// Protocol section 14.6: research evaluation of a session must use a prior
/// fitted without that session, and report the prior's dispersion alongside it.
/// </summary>
public sealed class SessionEvaluationTests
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
    public void BuildForSession_EvaluatesAgainstAPriorThatExcludesTheSession()
    {
        var evaluation = SessionEvaluation.BuildForSession(
            "participant-1",
            "session-b",
            Sessions());

        Assert.Equal("session-b", evaluation.HeldOutSessionId);
        Assert.Equal(12, evaluation.HeldOutObservations.Count);
        Assert.All(
            evaluation.HeldOutObservations,
            x => Assert.Equal("session-b", x.SessionId));

        var sector = Assert.Single(evaluation.PriorDispersion.Buckets,
            x => x.Kind == DispersionBucketKinds.Sector);

        Assert.Equal("0", sector.Label);
        Assert.Equal(12, sector.SampleCount);
        Assert.Equal(0.2, sector.MeanErrorRatio, 10);
        Assert.Equal(
            sector.SampleCount,
            evaluation.PriorModel.DirectionalEstimates[0].SampleCount);
    }

    [Fact]
    public void BuildForSession_IsDeterministic()
    {
        var first = SessionEvaluation.BuildForSession(
            "participant-1",
            "session-a",
            Sessions());
        var second = SessionEvaluation.BuildForSession(
            "participant-1",
            "session-a",
            Sessions());

        Assert.Equal(
            first.PriorModel.DirectionalEstimates[0].MeanErrorRatio,
            second.PriorModel.DirectionalEstimates[0].MeanErrorRatio, 10);
        Assert.Equal(
            first.PriorDispersion.Buckets.Select(x => x.Label),
            second.PriorDispersion.Buckets.Select(x => x.Label));
        Assert.Equal(first.PriorModel.UpdatedAtUtc, second.PriorModel.UpdatedAtUtc);
    }
}
