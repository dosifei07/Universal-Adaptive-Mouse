namespace UAM.Input;

/// <summary>The gain model a transformation applies.</summary>
public enum InputGainMode
{
    /// <summary>One gain for the horizontal axis and one for the vertical axis.</summary>
    Simple,

    /// <summary>Eight gains, one per 45° sector, blended by movement angle.</summary>
    EightSector
}

/// <summary>
/// Eight directional gains in UAM's convention: index 0 is screen right and the
/// index rises counter-clockwise, so 2 is up, 4 is left and 6 is down. A
/// two-axis model cannot tell upper left from lower right; this one can.
/// </summary>
public sealed record SectorGainProfile
{
    public const int SectorCount = 8;

    /// <summary>Exactly eight gains, index 0 right, rising counter-clockwise.</summary>
    public required IReadOnlyList<double> SectorGains { get; init; }

    /// <summary>One multiplier for all sectors; 1.0 keeps the sector values.</summary>
    public double GlobalGain { get; init; } = 1.0;

    public static SectorGainProfile Neutral { get; } = new()
    {
        SectorGains = Enumerable.Repeat(1.0, SectorCount).ToArray()
    };

    /// <summary>
    /// Builds a profile from a sector-keyed map. A missing sector stays at 1.0,
    /// so an approved profile that carries only some sectors is still usable.
    /// </summary>
    public static SectorGainProfile FromSectors(
        IReadOnlyDictionary<int, double>? gains,
        double globalGain = 1.0)
    {
        var sectors = new double[SectorCount];

        for (var sector = 0; sector < SectorCount; sector++)
        {
            sectors[sector] = gains is not null &&
                gains.TryGetValue(sector, out var gain)
                    ? gain
                    : 1.0;
        }

        return new SectorGainProfile
        {
            SectorGains = sectors,
            GlobalGain = globalGain
        };
    }

    /// <summary>True when no gain can change a movement.</summary>
    public bool IsIdentity =>
        GlobalGain == 1.0 && SectorGains.All(gain => gain == 1.0);

    /// <summary>The gain for a sector, with the index wrapped into 0..7.</summary>
    public double GainFor(int sector)
    {
        var index = ((sector % SectorCount) + SectorCount) % SectorCount;
        return SectorGains[index];
    }

    public void Validate()
    {
        if (SectorGains is null || SectorGains.Count != SectorCount)
        {
            throw new ArgumentException(
                $"An 8-sector profile needs exactly {SectorCount} gains, one " +
                "per 45° sector.",
                nameof(SectorGains));
        }

        if (!TransformationGainLimits.IsAccepted(GlobalGain))
        {
            throw new ArgumentOutOfRangeException(
                nameof(GlobalGain),
                "A transformation gain must be finite, greater than 0 and at " +
                $"most {TransformationGainLimits.Maximum:0.##}.");
        }

        foreach (var gain in SectorGains)
        {
            if (!TransformationGainLimits.IsAccepted(gain))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(SectorGains),
                    "Every sector gain must be finite, greater than 0 and at " +
                    $"most {TransformationGainLimits.Maximum:0.##}.");
            }
        }
    }
}

/// <summary>
/// Maps a movement vector to an angle and blends the two nearest sector gains.
///
/// The angle uses <c>atan2(-dy, dx)</c>, which matches UAM's screen-right,
/// counter-clockwise convention: 0° right, 45° upper right, 90° up, and so on.
/// The blend is cosine eased, so the gain curve has no corner at a sector
/// boundary and movement across a diagonal does not jitter.
///
/// Both components are scaled by the same gain, so the movement angle is
/// unchanged; only its length changes.
/// </summary>
public static class SectorGainInterpolation
{
    public const double SectorWidthDegrees = 45.0;

    /// <summary>Direction of a movement in degrees, 0..360 counter-clockwise.</summary>
    public static double MovementAngleDegrees(double deltaX, double deltaY)
    {
        if (deltaX == 0 && deltaY == 0)
        {
            return 0;
        }

        return Normalize(Math.Atan2(-deltaY, deltaX) * 180.0 / Math.PI);
    }

    /// <summary>The lower sector, the next sector and the blend factor between them.</summary>
    public static (int Lower, int Upper, double BlendFactor) Locate(
        double angleDegrees)
    {
        var position = Normalize(angleDegrees) / SectorWidthDegrees;
        var lower = (int)Math.Floor(position);
        var blend = position - lower;
        var index = ((lower % SectorGainProfile.SectorCount) +
                     SectorGainProfile.SectorCount) %
                    SectorGainProfile.SectorCount;

        return (index, (index + 1) % SectorGainProfile.SectorCount, blend);
    }

    /// <summary>Cosine easing: 0 at 0, 0.5 at the midpoint, 1 at 1.</summary>
    public static double CosineBlend(double blendFactor)
    {
        var t = Math.Clamp(blendFactor, 0, 1);
        return 0.5 * (1.0 - Math.Cos(Math.PI * t));
    }

    /// <summary>The gain for this movement direction.</summary>
    public static double EffectiveGain(
        SectorGainProfile profile,
        double deltaX,
        double deltaY)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();

        if (deltaX == 0 && deltaY == 0)
        {
            return profile.GlobalGain;
        }

        var (lower, upper, blend) = Locate(MovementAngleDegrees(deltaX, deltaY));
        var weight = CosineBlend(blend);

        return profile.GlobalGain *
            ((1.0 - weight) * profile.GainFor(lower) +
             weight * profile.GainFor(upper));
    }

    private static double Normalize(double degrees)
    {
        var normalized = degrees % 360.0;

        if (normalized < 0)
        {
            normalized += 360.0;
        }

        return normalized;
    }
}

/// <summary>
/// Whole-pixel output with a carried remainder. A 1 px movement at 1.006x
/// becomes 1 px and leaves 0.006, so the sixth thousandth of a pixel is not
/// rounded away and +1 px arrives every ~167 events.
/// </summary>
public struct SubPixelAccumulator
{
    public double RemainderX;

    public double RemainderY;

    /// <summary>
    /// Truncates the carried total toward zero and keeps the fraction for the
    /// next call. Movement of zero consumes nothing.
    /// </summary>
    public (int X, int Y) Accumulate(double targetX, double targetY)
    {
        var totalX = targetX + RemainderX;
        var totalY = targetY + RemainderY;

        var outputX = (int)Math.Truncate(totalX);
        var outputY = (int)Math.Truncate(totalY);

        RemainderX = totalX - outputX;
        RemainderY = totalY - outputY;

        return (outputX, outputY);
    }

    public void Reset()
    {
        RemainderX = 0;
        RemainderY = 0;
    }
}

/// <summary>What a transformation session applies to one movement.</summary>
public interface IGainTransform
{
    /// <summary>The gain model, for the status readout.</summary>
    string ModeDescription { get; }

    /// <summary>True when no gain can change a movement.</summary>
    bool IsIdentity { get; }

    /// <summary>Scales one movement and returns the whole-pixel output.</summary>
    (int X, int Y) Apply(double deltaX, double deltaY);

    /// <summary>Drops the carried sub-pixel remainder.</summary>
    void Reset();
}

/// <summary>The two-axis model: horizontal gain on dx, vertical gain on dy.</summary>
public sealed class SimpleGainTransform : IGainTransform
{
    private readonly double _gainX;
    private readonly double _gainY;
    private SubPixelAccumulator _accumulator;

    public SimpleGainTransform(double gainX, double gainY)
    {
        if (!TransformationGainLimits.IsAccepted(gainX))
        {
            throw new ArgumentOutOfRangeException(
                nameof(gainX),
                "A transformation gain must be finite, greater than 0 and at " +
                $"most {TransformationGainLimits.Maximum:0.##}.");
        }

        if (!TransformationGainLimits.IsAccepted(gainY))
        {
            throw new ArgumentOutOfRangeException(
                nameof(gainY),
                "A transformation gain must be finite, greater than 0 and at " +
                $"most {TransformationGainLimits.Maximum:0.##}.");
        }

        _gainX = gainX;
        _gainY = gainY;
        _accumulator = default;
    }

    public double HorizontalGain => _gainX;

    public double VerticalGain => _gainY;

    public string ModeDescription =>
        InputTransformationRequest.SimpleGainModeDescription;

    public bool IsIdentity => _gainX == 1.0 && _gainY == 1.0;

    public (int X, int Y) Apply(double deltaX, double deltaY)
    {
        if (!double.IsFinite(deltaX) || !double.IsFinite(deltaY))
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaX),
                "Input deltas must be finite.");
        }

        if (deltaX == 0 && deltaY == 0)
        {
            return (0, 0);
        }

        return _accumulator.Accumulate(deltaX * _gainX, deltaY * _gainY);
    }

    public void Reset()
    {
        _accumulator.Reset();
    }
}

/// <summary>
/// The 8-sector model: one gain per direction, blended by the movement angle
/// and applied to both components so the angle is unchanged.
/// </summary>
public sealed class SectorGainTransform : IGainTransform
{
    private readonly SectorGainProfile _profile;
    private SubPixelAccumulator _accumulator;

    public SectorGainTransform(SectorGainProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();

        _profile = profile;
        _accumulator = default;
    }

    public SectorGainProfile Profile => _profile;

    public string ModeDescription =>
        InputTransformationRequest.EightSectorGainModeDescription;

    public bool IsIdentity => _profile.IsIdentity;

    public (int X, int Y) Apply(double deltaX, double deltaY)
    {
        if (!double.IsFinite(deltaX) || !double.IsFinite(deltaY))
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaX),
                "Input deltas must be finite.");
        }

        if (deltaX == 0 && deltaY == 0)
        {
            return (0, 0);
        }

        var gain = SectorGainInterpolation.EffectiveGain(
            _profile,
            deltaX,
            deltaY);

        return _accumulator.Accumulate(deltaX * gain, deltaY * gain);
    }

    public void Reset()
    {
        _accumulator.Reset();
    }
}
