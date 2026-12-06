using UAM.Research.Aimlabs;

namespace UAM.Research.Tests;

/// <summary>
/// Trials are built from the replay's own hit/miss outcome events. These tests
/// pin the provenance rules: a hit keeps its decoded target id, a miss is
/// explicitly attributed to the nearest candidate, and the target centre is the
/// visible body (position plus the shape's half-height), not the bare pivot.
/// </summary>
public sealed class AimlabsGameplayTrainingDeriverTests
{
    [Fact]
    public void Hit_UsesVisualCentreAndKeepsDecodedOutcome()
    {
        // The pivot sits at y = 0 and the capsule is 2 units tall, so its
        // visible centre is y = 2 — exactly the camera height. Reading the
        // pivot as the centre would introduce a large false error.
        var gameplay = Build(
            playerPositionY: 2,
            targets: [Target(1, spawn: 0, destroy: 10, y: 0, scalingY: 2)],
            events: [Event(AimlabsEventType.TargetHit, 5, receiver: 1)]);
        var warnings = new List<string>();

        var trials = AimlabsGameplayTrainingDeriver.Derive(gameplay, warnings);

        var trial = Assert.Single(trials);
        Assert.True(trial.IsHit);
        Assert.Equal(1, trial.TargetId);
        Assert.Equal("target-hit-event", trial.TrialSource);
        Assert.True(trial.AbsoluteEndpointErrorDegrees < 0.01);
        Assert.True(trial.TargetAngularRadiusDegrees > 0);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Miss_IsAttributedToNearestActiveTargetAndSaysSo()
    {
        var gameplay = Build(
            playerPositionY: 2,
            targets:
            [
                Target(1, spawn: 0, destroy: 10, y: 0, scalingY: 2),
                Target(2, spawn: 0, destroy: 10, y: 0, scalingY: 2, x: 20)
            ],
            events: [Event(AimlabsEventType.TargetMiss, 5, receiver: -1)]);
        var warnings = new List<string>();

        var trials = AimlabsGameplayTrainingDeriver.Derive(gameplay, warnings);

        var trial = Assert.Single(trials);
        Assert.False(trial.IsHit);
        Assert.Equal(1, trial.TargetId);
        Assert.Equal(
            "target-miss-event+nearest-active-target",
            trial.TrialSource);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Miss_AfterEveryTargetExpiredFallsBackToNearestSpawnedTarget()
    {
        var gameplay = Build(
            playerPositionY: 2,
            targets: [Target(1, spawn: 0, destroy: 1, y: 0, scalingY: 2)],
            events: [Event(AimlabsEventType.TargetMiss, 5, receiver: -1)]);
        var warnings = new List<string>();

        var trials = AimlabsGameplayTrainingDeriver.Derive(gameplay, warnings);

        var trial = Assert.Single(trials);
        Assert.Equal(
            "target-miss-event+nearest-spawned-target",
            trial.TrialSource);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Miss_AtTheSpawnTimestampIsKept()
    {
        var gameplay = Build(
            playerPositionY: 2,
            targets: [Target(1, spawn: 5, destroy: 10, y: 0, scalingY: 2)],
            events: [Event(AimlabsEventType.TargetMiss, 5, receiver: -1)]);
        var warnings = new List<string>();

        var trials = AimlabsGameplayTrainingDeriver.Derive(gameplay, warnings);

        Assert.Single(trials);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Hit_ForAnUnknownTargetIsReportedAsAnOrphan()
    {
        var gameplay = Build(
            playerPositionY: 2,
            targets: [Target(1, spawn: 0, destroy: 10, y: 0, scalingY: 2)],
            events: [Event(AimlabsEventType.TargetHit, 5, receiver: 99)]);
        var warnings = new List<string>();

        var trials = AimlabsGameplayTrainingDeriver.Derive(gameplay, warnings);

        Assert.Empty(trials);
        Assert.Contains(warnings, x => x.Contains("not in the replay's target"));
    }

    [Fact]
    public void NoOutcomeEvents_ProducesAWarningAndNoTrials()
    {
        var gameplay = Build(
            playerPositionY: 2,
            targets: [Target(1, spawn: 0, destroy: 10, y: 0, scalingY: 2)],
            events: []);
        var warnings = new List<string>();

        var trials = AimlabsGameplayTrainingDeriver.Derive(gameplay, warnings);

        Assert.Empty(trials);
        Assert.Contains(warnings, x => x.Contains("no target-hit"));
    }

    private static AimlabsGameplayData Build(
        double playerPositionY,
        IReadOnlyList<AimlabsTargetData> targets,
        IReadOnlyList<AimlabsGameplayEvent> events)
    {
        var position = new AimlabsKeyedVector3
        {
            Keys = [0],
            Values = [new AimlabsVector3(0, playerPositionY, 0)]
        };

        return new AimlabsGameplayData
        {
            SchemaVersion = "2.1",
            Player = new AimlabsPlayerTracks
            {
                Position = position,
                Rotation = new AimlabsKeyedVector3
                {
                    Keys = [0, 10],
                    Values =
                    [
                        new AimlabsVector3(0, 0, 0),
                        new AimlabsVector3(0, 0, 0)
                    ]
                },
                Fov = new AimlabsKeyedFloat { Keys = [], Values = [] }
            },
            Targets = targets,
            Events = events,
            Stats = new AimlabsGameplayStats
            {
                Score = new AimlabsKeyedFloat { Keys = [], Values = [] },
                Accuracy = new AimlabsKeyedFloat { Keys = [], Values = [] }
            },
            Pauses = []
        };
    }

    private static AimlabsTargetData Target(
        int id,
        double spawn,
        double destroy,
        double y,
        double scalingY,
        double x = 0)
    {
        return new AimlabsTargetData
        {
            Id = id,
            Type = 9,
            SpawnTime = spawn,
            DestroyTime = destroy,
            TimeToLive = -1,
            Position = new AimlabsKeyedVector3
            {
                Keys = [spawn],
                Values = [new AimlabsVector3(x, y, 10)]
            },
            Scaling = new AimlabsKeyedVector3
            {
                Keys = [spawn],
                Values = [new AimlabsVector3(1, scalingY, 1)]
            },
            Visible = new AimlabsKeyedBool { Keys = [], Values = [] }
        };
    }

    private static AimlabsGameplayEvent Event(
        int type,
        double time,
        int receiver)
    {
        return new AimlabsGameplayEvent
        {
            Type = type,
            Time = time,
            SenderId = 1,
            ReceiverId = receiver
        };
    }
}
