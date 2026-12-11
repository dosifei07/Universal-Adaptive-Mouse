namespace UAM.Application;

/// <summary>
/// Matches a 2D canvas flick to an in-game flick. A 3D game needs
/// <c>angle / 360 × cm/360</c> centimetres of hand travel to turn
/// <c>angle</c> degrees. On a flat canvas the pointer covers
/// <c>DPI × OS multiplier</c> pixels per 2.54 cm, so the same hand travel is a
/// known number of pixels. The OS pointer speed is never changed; only the
/// target distance is.
/// </summary>
public sealed record Cm360Calibration
{
    public const double CentimetresPerInch = 2.54;

    public const double MinimumDpi = 1;

    public const double MaximumDpi = 64_000;

    public const double MinimumCmPer360 = 1;

    public const double MaximumCmPer360 = 1000;

    /// <summary>
    /// The desktop pointer multiplier band. Windows uses 1/32 through 3.5 in
    /// steps of 1/32 or less, so a value outside this band is a typo.
    /// </summary>
    public const double MinimumOsMultiplier = 0.03125;

    public const double MaximumOsMultiplier = 3.5;

    /// <summary>The mouse DPI the pointer reports to the operating system.</summary>
    public required double Dpi { get; init; }

    /// <summary>Hand travel, in centimetres, for one full 360 degree turn.</summary>
    public required double CmPer360 { get; init; }

    /// <summary>Desktop pointer multiplier. 1.0 at Windows pointer speed 6/11.</summary>
    public double OsMultiplier { get; init; } = 1.0;

    /// <summary>
    /// Throws when a value cannot describe a real mouse and desktop setting.
    /// The caller shows the message next to the field that asked for it.
    /// </summary>
    public void Validate()
    {
        RequireInRange(Dpi, MinimumDpi, MaximumDpi, "Mouse DPI");
        RequireInRange(CmPer360, MinimumCmPer360, MaximumCmPer360, "Game cm/360");
        RequireInRange(
            OsMultiplier,
            MinimumOsMultiplier,
            MaximumOsMultiplier,
            "OS pointer multiplier");
    }

    /// <summary>The hand travel a turn of <paramref name="angleDegrees"/> needs, in cm.</summary>
    public double PhysicalCentimetres(double angleDegrees)
    {
        ValidateAngle(angleDegrees);

        return angleDegrees / 360.0 * CmPer360;
    }

    /// <summary>The canvas distance that needs the same hand travel, in pixels.</summary>
    public double CanvasPixels(double angleDegrees) =>
        PhysicalCentimetres(angleDegrees) * PixelsPerCentimetre();

    /// <summary>How far the pointer moves per centimetre of hand travel.</summary>
    public double PixelsPerCentimetre()
    {
        Validate();

        return Dpi * OsMultiplier / CentimetresPerInch;
    }

    /// <summary>The hand travel a canvas distance needs, in cm.</summary>
    public double PhysicalCentimetresForPixels(double pixels)
    {
        if (!double.IsFinite(pixels) || pixels < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pixels),
                "The canvas distance must be finite and non-negative.");
        }

        return pixels / PixelsPerCentimetre();
    }

    private static void RequireInRange(
        double value,
        double minimum,
        double maximum,
        string label)
    {
        if (!double.IsFinite(value) || value < minimum || value > maximum)
        {
            throw new ArgumentOutOfRangeException(
                label,
                $"{label} must be between {minimum:R} and {maximum:R}.");
        }
    }

    private static void ValidateAngle(double angleDegrees)
    {
        if (!double.IsFinite(angleDegrees) || angleDegrees < 0 || angleDegrees > 360)
        {
            throw new ArgumentOutOfRangeException(
                nameof(angleDegrees),
                "The flick angle must be between 0 and 360 degrees.");
        }
    }
}
