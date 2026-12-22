using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.AdaptiveEngine.Tests;

public sealed class SpeedBandCalibrationTests
{
    private static TrainingObservation Obs(
        double speed,
        string sessionId,
        int index)
    {
        return TestData.Observation(
            sector: index % 8,
            speed: speed,
            sessionId: sessionId,
            timestampUtc: TestData.BaseTimestamp.AddSeconds(index));
    }

    private static List<TrainingObservation> Spread(
        int count,
        int sessions = 2,
        double min = 100,
        double max = 1000)
    {
        return Enumerable.Range(0, count)
            .Select(index =>
            {
                var fraction = count == 1 ? 0.5 : index / (double)(count - 1);
                var speed = min + ((max - min) * fraction);
                return Obs(
                    speed,
                    $"session-{index % sessions:000}",
                    index);
            })
            .ToList();
    }

    [Fact]
    public void TooFewObservations_FallBackToDefaultsWithAVisibleNote()
    {
        var observations = Spread(59);

        var calibration = SpeedBandCalibration.Fit(observations);

        Assert.False(calibration.IsCalibrated);
        Assert.Equal(300.0, calibration.SlowSpeedUpperBound);
        Assert.Equal(900.0, calibration.FastSpeedLowerBound);
        Assert.Equal(59, calibration.ObservationCount);
        Assert.Contains("global defaults", calibration.Note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("needs 60", calibration.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void EnoughObservationsInOneSession_StillUsesTheDefaultsWithANote()
    {
        var observations = Spread(80, sessions: 1);

        var calibration = SpeedBandCalibration.Fit(observations);

        Assert.False(calibration.IsCalibrated);
        Assert.Equal(300.0, calibration.SlowSpeedUpperBound);
        Assert.Equal(900.0, calibration.FastSpeedLowerBound);
        Assert.Contains("needs 2 sessions", calibration.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void FlatSpeedDistribution_FallsBackToDefaultsInsteadOfDegenerateBands()
    {
        var observations = Enumerable.Range(0, 80)
            .Select(index => Obs(500, $"session-{index % 2}", index))
            .ToList();

        var calibration = SpeedBandCalibration.Fit(observations);

        Assert.False(calibration.IsCalibrated);
        Assert.Equal(300.0, calibration.SlowSpeedUpperBound);
        Assert.Equal(900.0, calibration.FastSpeedLowerBound);
        Assert.Contains("wide enough range", calibration.Note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnoughSpread_FitsTertilesFromThePlayersOwnData()
    {
        // 60 speeds evenly from 100 to 1000: tertiles are 400 and 700.
        var calibration = SpeedBandCalibration.Fit(Spread(60));

        Assert.True(calibration.IsCalibrated);
        Assert.Equal(400.0, calibration.SlowSpeedUpperBound, precision: 6);
        Assert.Equal(700.0, calibration.FastSpeedLowerBound, precision: 6);
        Assert.Equal(60, calibration.ObservationCount);
        Assert.Equal(2, calibration.SessionCount);
        Assert.Contains("calibrated from your own data", calibration.Note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("400", calibration.Note, StringComparison.Ordinal);
        Assert.Contains("700", calibration.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void CalibratedBands_ChangeTheAnalyzersBandAssignment()
    {
        // All speeds are far above the defaults' fast bound, so with the
        // defaults every trial would land in the fast band. The player's own
        // tertiles split them across all three bands instead.
        var observations = Enumerable.Range(0, 90)
            .Select(index => Obs(
                950 + (index * 3),
                $"session-{index % 2}",
                index))
            .ToList();

        var calibration = SpeedBandCalibration.Fit(observations);
        Assert.True(calibration.IsCalibrated);

        var analyzer = new PerformanceAnalyzer(
            calibration.Apply(),
            TestData.CreateValidator());

        var model = analyzer.Analyze("player-001", observations);

        Assert.Equal(3, model.SpeedEstimates.Count);
        Assert.All(
            model.SpeedEstimates,
            estimate => Assert.Equal(30, estimate.SampleCount));
    }

    [Fact]
    public void NonModelFittingAndInvalidRows_DoNotMoveTheBands()
    {
        var valid = Spread(60);
        var contaminated = valid
            .Concat(Enumerable.Range(0, 100).Select(index => TestData.Observation(
                sector: index % 8,
                speed: 5000 + index,
                sessionId: "experimental-session",
                scenarioId: "scenario-exp",
                timestampUtc: TestData.BaseTimestamp.AddSeconds(1000 + index),
                movementKind: MovementKind.Flick) with
            {
                StudyPhase = StudyPhase.Experimental
            }))
            .ToList();

        var baseline = SpeedBandCalibration.Fit(valid);
        var withContamination = SpeedBandCalibration.Fit(contaminated);

        Assert.True(withContamination.IsCalibrated);
        Assert.Equal(baseline.SlowSpeedUpperBound, withContamination.SlowSpeedUpperBound);
        Assert.Equal(baseline.FastSpeedLowerBound, withContamination.FastSpeedLowerBound);
        Assert.Equal(60, withContamination.ObservationCount);
    }

    [Fact]
    public void EmptyInput_UsesDefaultsWithANote()
    {
        var calibration = SpeedBandCalibration.Fit([]);

        Assert.False(calibration.IsCalibrated);
        Assert.Equal(300.0, calibration.SlowSpeedUpperBound);
        Assert.Equal(900.0, calibration.FastSpeedLowerBound);
        Assert.Contains("global defaults", calibration.Note, StringComparison.OrdinalIgnoreCase);
    }
}
