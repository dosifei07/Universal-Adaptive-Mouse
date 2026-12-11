using UAM.Application;

namespace UAM.Desktop.Tests;

/// <summary>
/// The cm/360 match must turn an in-game flick angle into the canvas distance
/// that needs the same hand travel at the OS pointer speed. These checks use
/// the numbers from the request: 800 DPI, 32 cm/360, 45 degrees, 4.0 cm.
/// </summary>
public sealed class Cm360CalibrationTests
{
    private static Cm360Calibration Calibration(
        double dpi = 800,
        double cmPer360 = 32,
        double multiplier = 1.0) => new()
        {
            Dpi = dpi,
            CmPer360 = cmPer360,
            OsMultiplier = multiplier
        };

    [Fact]
    public void AFortyFiveDegreeFlickIsFourCentimetres()
    {
        var calibration = Calibration();

        Assert.Equal(4.0, calibration.PhysicalCentimetres(45), 9);
        Assert.Equal(1259.8425, calibration.CanvasPixels(45), 2);
    }

    [Fact]
    public void TheOsPointerSpeedScalesTheCanvasDistance()
    {
        var standard = Calibration(multiplier: 1.0).CanvasPixels(15);
        var slower = Calibration(multiplier: 0.75).CanvasPixels(15);

        Assert.Equal(standard * 0.75, slower, 6);
    }

    [Fact]
    public void ADoubledDpiDoublesTheCanvasDistanceForTheSameTravel()
    {
        var low = Calibration(dpi: 800).CanvasPixels(10);
        var high = Calibration(dpi: 1600).CanvasPixels(10);

        Assert.Equal(low * 2.0, high, 6);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(15)]
    [InlineData(45)]
    [InlineData(180)]
    public void CanvasDistanceRoundTripsToThePhysicalDistance(double angle)
    {
        var calibration = Calibration(dpi: 1600, cmPer360: 40, multiplier: 0.5);

        var pixels = calibration.CanvasPixels(angle);
        var centimetres = calibration.PhysicalCentimetresForPixels(pixels);

        Assert.Equal(calibration.PhysicalCentimetres(angle), centimetres, 9);
    }

    [Fact]
    public void AValueOutsideTheMouseBandIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Calibration(dpi: 0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Calibration(cmPer360: 0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Calibration(multiplier: 4.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Calibration().PhysicalCentimetres(-1));
    }
}
