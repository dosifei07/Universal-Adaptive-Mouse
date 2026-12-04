using UAM.Application;
using UAM.Core.Models;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol section 5: gain selection uses the direction and speed of a
/// trailing window of input, not of a single delta, and W is recorded with the
/// session. Single integer-pixel deltas quantize direction and speed too
/// coarsely for reliable sector or band selection.
/// </summary>
public sealed class V04MotionGainTests
{
    private static LabGainSet Gains(
        IReadOnlyDictionary<int, double>? directional = null,
        IReadOnlyDictionary<SpeedBand, double>? speed = null)
    {
        var neutral = LabGainSet.Neutral();

        return new LabGainSet
        {
            GlobalGain = 1.0,
            DirectionalGains = directional is null
                ? neutral.DirectionalGains
                : directional,
            SpeedGains = speed is null
                ? neutral.SpeedGains
                : speed
        };
    }

    [Fact]
    public void Apply_UsesWindowedDirection_NotTheCurrentDelta()
    {
        // Only the right-hand sector (0) is amplified. The window as a whole
        // points right, while the final delta points up.
        var transform = new MotionGainTransform(
            Gains(new Dictionary<int, double>
            {
                [0] = 2.0,
                [1] = 1.0,
                [2] = 1.0,
                [3] = 1.0,
                [4] = 1.0,
                [5] = 1.0,
                [6] = 1.0,
                [7] = 1.0
            }),
            windowMilliseconds: 40);

        for (var index = 0; index < 4; index++)
        {
            transform.Apply(10, 0, 0.005);
        }

        var result = transform.Apply(0, -10, 0.005);

        Assert.Equal(new LabPoint(0, -20), result);
    }

    [Fact]
    public void Apply_UsesWindowedSpeed_NotTheCurrentDelta()
    {
        // The current delta alone is fast; the window average is medium. Only
        // the medium band is amplified.
        var transform = new MotionGainTransform(
            Gains(speed: new Dictionary<SpeedBand, double>
            {
                [SpeedBand.Slow] = 1.0,
                [SpeedBand.Medium] = 2.0,
                [SpeedBand.Fast] = 1.0
            }),
            windowMilliseconds: 40);

        for (var index = 0; index < 6; index++)
        {
            transform.Apply(0.1, 0, 0.005);
        }

        var result = transform.Apply(10, 0, 0.001);

        Assert.Equal(new LabPoint(20, 0), result);
    }

    [Fact]
    public void Apply_TreatsTheFirstDeltaAsSpanningTheWindow()
    {
        // The surface reports zero elapsed time for its first sample. Dividing
        // by that span would report zero speed (Slow) and skip the Medium gain
        // that 20 px over the 40 ms window actually selects.
        var transform = new MotionGainTransform(
            Gains(speed: new Dictionary<SpeedBand, double>
            {
                [SpeedBand.Slow] = 2.0,
                [SpeedBand.Medium] = 3.0,
                [SpeedBand.Fast] = 1.0
            }),
            windowMilliseconds: 40);

        var result = transform.Apply(20, 0, 0);

        Assert.Equal(new LabPoint(60, 0), result);
    }

    [Fact]
    public void Apply_DropsSamplesOutsideTheTrailingWindow()
    {
        // The early right-hand samples must be evicted after more than W of
        // elapsed time, otherwise they would dominate the net direction.
        var transform = new MotionGainTransform(
            Gains(new Dictionary<int, double>
            {
                [0] = 1.0,
                [1] = 1.0,
                [2] = 2.0,
                [3] = 1.0,
                [4] = 1.0,
                [5] = 1.0,
                [6] = 1.0,
                [7] = 1.0
            }),
            windowMilliseconds: 40);

        for (var index = 0; index < 4; index++)
        {
            transform.Apply(100, 0, 0.005);
        }

        transform.Apply(0, -0.1, 0.1);
        var result = transform.Apply(0, -10, 0.005);

        Assert.Equal(new LabPoint(0, -20), result);
    }

    [Fact]
    public void Constructor_RecordsTheWindowAndRejectsNonPositiveValues()
    {
        var transform = new MotionGainTransform(
            LabGainSet.Neutral(),
            windowMilliseconds: 40);

        Assert.Equal(40, transform.WindowMilliseconds);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MotionGainTransform(LabGainSet.Neutral(), windowMilliseconds: 0));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MotionGainTransform(
                LabGainSet.Neutral(),
                windowMilliseconds: double.NaN));
    }

    [Fact]
    public void Apply_UsesNeutralGain_WhenWindowedMovementIsBelowTheMinimum()
    {
        var transform = new MotionGainTransform(
            Gains(Enumerable.Range(0, 8).ToDictionary(x => x, _ => 2.0)),
            windowMilliseconds: 40,
            minimumWindowMovementPixels: 1.0);

        var result = transform.Apply(0.6, 0, 0.005);

        // Net movement of 0.6 px is quantization noise, so no gain applies.
        Assert.Equal(new LabPoint(0, 0), result);
    }

    [Fact]
    public void Apply_AppliesTheGain_AtTheConfiguredMinimumMovement()
    {
        var transform = new MotionGainTransform(
            Gains(Enumerable.Range(0, 8).ToDictionary(x => x, _ => 2.0)),
            windowMilliseconds: 40,
            minimumWindowMovementPixels: 1.0);

        var result = transform.Apply(1.0, 0, 0.005);

        Assert.Equal(new LabPoint(2, 0), result);
    }

    [Fact]
    public void Constructor_RejectsANegativeMinimumMovement()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MotionGainTransform(
                LabGainSet.Neutral(),
                minimumWindowMovementPixels: -1));
    }

    [Fact]
    public void Apply_ProratesASampleThatStraddlesTheWindowStart()
    {
        // One 100 ms sample of 20 px: only its final 40 ms are inside the
        // trailing window, so the speed is 8 px / 40 ms = 200 px/s (Slow).
        // Counting the whole sample would give 20 px / 40 ms = 500 px/s
        // (Medium) and skip the Slow-only gain.
        var transform = new MotionGainTransform(
            Gains(speed: new Dictionary<SpeedBand, double>
            {
                [SpeedBand.Slow] = 2.0,
                [SpeedBand.Medium] = 1.0,
                [SpeedBand.Fast] = 1.0
            }),
            windowMilliseconds: 40);

        var result = transform.Apply(20, 0, 0.1);

        Assert.Equal(new LabPoint(40, 0), result);
    }

    [Fact]
    public void Reset_ClearsWindowHistoryAndSubPixelCarry()
    {
        var transform = new MotionGainTransform(
            Gains(new Dictionary<int, double>
            {
                [0] = 2.0,
                [1] = 1.0,
                [2] = 1.0,
                [3] = 1.0,
                [4] = 1.0,
                [5] = 1.0,
                [6] = 1.0,
                [7] = 1.0
            }),
            windowMilliseconds: 40);

        transform.Apply(10, 0, 0.005);
        transform.Reset();

        var result = transform.Apply(0, -10, 0.005);

        // With the history cleared the up delta is the whole window, so it
        // selects the neutral up sector and is not doubled.
        Assert.Equal(new LabPoint(0, -10), result);
    }
}
