using UAM.Application;
using UAM.Core.Models;

namespace UAM.Desktop.Tests;

/// <summary>Item 3: deterministic synthetic dataset generator unit tests.</summary>
public sealed class SyntheticDatasetTests
{
    [Fact]
    public void SameSeedProducesIdenticalObservations()
    {
        var options = new SyntheticDatasetOptions
        {
            ObservationCount = 250,
            SessionCount = 5,
            Seed = 12345
        };

        var first = SyntheticDatasetGenerator.Generate(options);
        var second = SyntheticDatasetGenerator.Generate(options);

        Assert.Equal(250, first.ObservationCount);
        Assert.Equal(5, first.SessionCount);
        Assert.Equal(first.Observations.Count, second.Observations.Count);
        for (var i = 0; i < first.Observations.Count; i++)
        {
            Assert.Equal(first.Observations[i], second.Observations[i]);
        }
    }

    [Fact]
    public void DifferentSeedsAndGameOptionsChangeTheRows()
    {
        var baseline = SyntheticDatasetGenerator.Generate(new SyntheticDatasetOptions
        {
            ObservationCount = 100,
            SessionCount = 2,
            Seed = 1
        });
        var otherSeed = SyntheticDatasetGenerator.Generate(new SyntheticDatasetOptions
        {
            ObservationCount = 100,
            SessionCount = 2,
            Seed = 2
        });
        var otherGame = SyntheticDatasetGenerator.Generate(new SyntheticDatasetOptions
        {
            ObservationCount = 100,
            SessionCount = 2,
            Seed = 1,
            GameId = "cs2",
            ScenarioId = "arena",
            ParticipantId = "p2"
        });

        Assert.NotEqual(baseline.Observations[0], otherSeed.Observations[0]);
        Assert.All(otherGame.Observations, x =>
        {
            Assert.Equal("cs2", x.GameId);
            Assert.Equal("arena", x.ScenarioId);
            Assert.Equal("p2", x.ParticipantId);
        });
    }

    [Fact]
    public void RowsSpanSessionsSectorsSpeedBandsAndAreValid()
    {
        var dataset = SyntheticDatasetGenerator.Generate(new SyntheticDatasetOptions
        {
            ObservationCount = 600,
            SessionCount = 3,
            Seed = 7
        });

        Assert.Equal(3, dataset.Observations
            .Select(x => x.SessionId)
            .Distinct()
            .Count());
        Assert.Contains(dataset.Observations, x => x.SpeedPixelsPerSecond < 360);
        Assert.Contains(dataset.Observations,
            x => x.SpeedPixelsPerSecond >= 500 && x.SpeedPixelsPerSecond < 950);
        Assert.Contains(dataset.Observations, x => x.SpeedPixelsPerSecond >= 1050);
        Assert.True(dataset.Observations
            .Select(x => Math.Round(x.DirectionDegrees / 45.0))
            .Distinct()
            .Count() > 4);
        Assert.All(dataset.Observations, x =>
        {
            Assert.InRange(x.SignedErrorRatio, -0.75, 0.75);
            Assert.InRange(x.AcquisitionTimeMs, 40, 4000);
            Assert.True(x.SpeedPixelsPerSecond > 0);
            Assert.True(x.TimestampUtc.Kind == DateTimeKind.Utc);
            Assert.Equal(StudyConditions.Default, x.Condition);
        });
    }

    [Fact]
    public void InvalidOptionsAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SyntheticDatasetGenerator.Generate(new SyntheticDatasetOptions
            {
                ObservationCount = 0
            }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SyntheticDatasetGenerator.Generate(new SyntheticDatasetOptions
            {
                ObservationCount = 10,
                SessionCount = 0
            }));
        Assert.Throws<ArgumentException>(() =>
            SyntheticDatasetGenerator.Generate(new SyntheticDatasetOptions
            {
                ObservationCount = 10,
                SessionCount = 2,
                GameId = " "
            }));
    }

    [Fact]
    public void SessionCountIsCappedAtObservationCount()
    {
        var dataset = SyntheticDatasetGenerator.Generate(new SyntheticDatasetOptions
        {
            ObservationCount = 4,
            SessionCount = 10
        });

        Assert.Equal(4, dataset.SessionCount);
        Assert.Equal(4, dataset.Observations
            .Select(x => x.SessionId)
            .Distinct()
            .Count());
    }
}
