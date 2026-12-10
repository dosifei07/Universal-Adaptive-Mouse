using UAM.Input;

namespace UAM.Input.Tests;

/// <summary>
/// The 8-sector model must keep the movement angle, distinguish opposing
/// diagonals, and blend without a corner at a sector boundary. The sub-pixel
/// accumulator must keep a small gain that a rounding step would drop.
/// </summary>
public sealed class SectorGainTests
{
    private static SectorGainProfile Profile(params (int Sector, double Gain)[] gains)
    {
        var sectors = Enumerable.Repeat(1.0, 8).ToArray();

        foreach (var (sector, gain) in gains)
        {
            sectors[sector] = gain;
        }

        return new SectorGainProfile { SectorGains = sectors };
    }

    // The deltas come from a screen hook, where y grows downward: dy of -1 is
    // an upward movement. The angle still reads counter-clockwise from screen
    // right, so up is 90°.
    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(1, -1, 45)]
    [InlineData(0, -1, 90)]
    [InlineData(-1, -1, 135)]
    [InlineData(-1, 0, 180)]
    [InlineData(-1, 1, 225)]
    [InlineData(0, 1, 270)]
    [InlineData(1, 1, 315)]
    public void TheAngleMatchesTheScreenRightCounterClockwiseConvention(
        double dx,
        double dy,
        double expectedDegrees)
    {
        Assert.Equal(
            expectedDegrees,
            SectorGainInterpolation.MovementAngleDegrees(dx, dy),
            10);
    }

    [Fact]
    public void TheSectorAtAnExactAngleAppliesItsOwnGain()
    {
        var profile = Profile((1, 1.02), (3, 1.03));

        Assert.Equal(1.0, SectorGainInterpolation.EffectiveGain(profile, 1, 0), 12);
        Assert.Equal(1.02, SectorGainInterpolation.EffectiveGain(profile, 1, -1), 12);
        Assert.Equal(1.0, SectorGainInterpolation.EffectiveGain(profile, 0, -1), 12);
        Assert.Equal(1.03, SectorGainInterpolation.EffectiveGain(profile, -1, -1), 12);
    }

    [Fact]
    public void ABlendMidpointIsTheMeanOfTheTwoSectors()
    {
        // 22.5° sits halfway between the 0° and 45° sectors, where the cosine
        // ease is exactly 0.5.
        var profile = Profile((0, 1.0), (1, 1.02));
        var angle = 22.5;

        var (lower, upper, blend) = SectorGainInterpolation.Locate(angle);

        Assert.Equal(0, lower);
        Assert.Equal(1, upper);
        Assert.Equal(0.5, blend, 12);
        Assert.Equal(0.5, SectorGainInterpolation.CosineBlend(blend), 12);

        // Screen coordinates: the upward part of the angle is a negative dy.
        var dx = Math.Cos(angle * Math.PI / 180.0);
        var dy = -Math.Sin(angle * Math.PI / 180.0);

        Assert.Equal(
            1.01,
            SectorGainInterpolation.EffectiveGain(profile, dx, dy),
            12);
    }

    [Fact]
    public void TheBlendWrapsFromTheLastSectorBackToTheFirst()
    {
        var profile = Profile((0, 1.0), (7, 1.1));

        var (lower, upper, _) = SectorGainInterpolation.Locate(330);

        Assert.Equal(7, lower);
        Assert.Equal(0, upper);

        // 359.9° is almost sector 0, so the gain is close to its value.
        Assert.Equal(
            1.0,
            SectorGainInterpolation.EffectiveGain(profile, 1, -0.0017),
            2);
    }

    [Fact]
    public void OpposingDiagonalsGetTheirOwnGain()
    {
        // The point of eight sectors: upper right can differ from lower right.
        var profile = Profile((1, 1.02), (7, 0.98));

        // Up and right is a negative screen dy; down and right is positive.
        Assert.Equal(
            1.02,
            SectorGainInterpolation.EffectiveGain(profile, 10, -10),
            12);
        Assert.Equal(
            0.98,
            SectorGainInterpolation.EffectiveGain(profile, 10, 10),
            12);
    }

    [Fact]
    public void ScalingBothComponentsKeepsTheMovementAngle()
    {
        var transform = new SectorGainTransform(Profile((1, 1.02)));

        var (x, y) = transform.Apply(100, -100);

        Assert.Equal(102, x);
        Assert.Equal(-102, y);
    }

    [Fact]
    public void ASmallGainKeepsItsRemainderInsteadOfRoundingToZero()
    {
        var transform = new SectorGainTransform(Profile((0, 1.006)));

        var first = transform.Apply(1, 0);

        Assert.Equal(1, first.X);

        var total = first.X;

        for (var i = 1; i < 1000; i++)
        {
            total += transform.Apply(1, 0).X;
        }

        // 1.006 × 1000 is 1006; a binary fraction may land one pixel short of
        // the exact value, so the useful check is the neighbourhood, not one
        // digit.
        Assert.InRange(total, 1005, 1006);
    }

    [Fact]
    public void TheRemainderIsCarriedUntilItFillsOnePixel()
    {
        var transform = new SectorGainTransform(Profile((0, 0.5)));

        Assert.Equal(0, transform.Apply(1, 0).X);
        Assert.Equal(1, transform.Apply(1, 0).X);
    }

    [Fact]
    public void ResetDropsTheRemainder()
    {
        var transform = new SectorGainTransform(Profile((0, 1.5)));

        Assert.Equal(1, transform.Apply(1, 0).X);

        transform.Reset();

        Assert.Equal(1, transform.Apply(1, 0).X);
    }

    [Fact]
    public void AProfileNeedsEightGainsInRange()
    {
        Assert.Throws<ArgumentException>(
            () => new SectorGainProfile { SectorGains = [1, 1, 1] }.Validate());

        Assert.Throws<ArgumentOutOfRangeException>(
            () => Profile((4, 0)).Validate());

        Assert.Throws<ArgumentOutOfRangeException>(
            () => Profile((4, 11)).Validate());
    }

    [Fact]
    public void ANeutralProfileIsAnIdentity()
    {
        Assert.True(SectorGainProfile.Neutral.IsIdentity);
        Assert.False(Profile((2, 1.01)).IsIdentity);
    }

    [Fact]
    public void AProfileFromASectorMapLeavesMissingSectorsNeutral()
    {
        var profile = SectorGainProfile.FromSectors(
            new Dictionary<int, double> { [0] = 1.02, [5] = 0.98 });

        Assert.Equal(1.02, profile.GainFor(0));
        Assert.Equal(1.0, profile.GainFor(1));
        Assert.Equal(0.98, profile.GainFor(5));
        Assert.False(profile.IsIdentity);
    }

    [Fact]
    public void TheSimpleTransformStaysPerAxis()
    {
        var transform = new SimpleGainTransform(gainX: 1.2, gainY: 0.9);

        var (x, y) = transform.Apply(10, 10);

        Assert.Equal(12, x);
        Assert.Equal(9, y);
        Assert.False(transform.IsIdentity);
    }

    [Fact]
    public void AnEightSectorRequestNeedsEightSectorGains()
    {
        var request = new InputTransformationRequest
        {
            ApplicationBoundary = "notepad.exe",
            GainMode = InputGainMode.EightSector,
            SectorGains = [1, 1, 1]
        };

        Assert.Throws<ArgumentException>(request.Validate);
    }

    [Fact]
    public void AnEightSectorRequestReportsItsModeAndIdentity()
    {
        var adjusted = new InputTransformationRequest
        {
            ApplicationBoundary = "notepad.exe",
            GainMode = InputGainMode.EightSector,
            SectorGains = Profile((2, 1.02)).SectorGains
        };

        adjusted.Validate();

        Assert.Equal(
            InputTransformationRequest.EightSectorGainModeDescription,
            adjusted.GainModeDescription);
        Assert.False(adjusted.IsIdentity);

        var neutral = adjusted with { SectorGains = SectorGainProfile.Neutral.SectorGains };

        Assert.True(neutral.IsIdentity);
    }

    [Fact]
    public void AGainIsClampedAndAnExtremeGainNeedsConfirmation()
    {
        var clamped = TransformationGainLimits.Evaluate("11.0", "Horizontal");

        Assert.True(clamped.Ok);
        Assert.Equal(TransformationGainLimits.Maximum, clamped.Gain);
        Assert.True(clamped.NeedsConfirmation);
        Assert.Contains("clamped", clamped.Notice);

        var extreme = TransformationGainLimits.Evaluate("3.0", "Vertical");

        Assert.Equal(3.0, extreme.Gain);
        Assert.True(extreme.NeedsConfirmation);

        var plausible = TransformationGainLimits.Evaluate("1.10", "Vertical");

        Assert.True(plausible.Ok);
        Assert.False(plausible.NeedsConfirmation);
        Assert.Null(plausible.Notice);

        Assert.False(TransformationGainLimits.Evaluate("fast", "Vertical").Ok);
        Assert.False(TransformationGainLimits.Evaluate("0", "Vertical").Ok);
    }
}
