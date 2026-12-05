using UAM.Core.Models;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

public sealed class DirectionalBiasMapViewModelTests
{
    private static DirectionalBiasMapViewModel Map(params DirectionalEstimate[] estimates)
    {
        return DirectionalBiasMapViewModel.FromCells(
            HeatmapCellViewModel.BuildRing(estimates));
    }

    [Fact]
    public void NoEstimates_SitsAtTheOriginWithANoDataReadout()
    {
        var map = DirectionalBiasMapViewModel.NoData();

        Assert.False(map.HasData);
        Assert.Equal(0, map.BiasX, 12);
        Assert.Equal(0, map.BiasY, 12);
        Assert.Equal(0, map.NormalizedX, 12);
        Assert.Equal(0, map.NormalizedY, 12);
        Assert.Equal(0, map.SampleCount);
        Assert.Equal("No data", map.DirectionText);
        Assert.Equal("—", map.XText);
        Assert.Equal("—", map.YText);
        Assert.Equal((DirectionalBiasMapViewModel.PlotSize - DirectionalBiasMapViewModel.MarkerWidth) / 2, map.MarkerLeft, 12);
        Assert.Equal((DirectionalBiasMapViewModel.PlotSize - DirectionalBiasMapViewModel.MarkerHeight) / 2, map.MarkerTop, 12);
    }

    [Fact]
    public void RightOvershoot_PushesTheMarkerRightOnly()
    {
        var map = Map(Samples.Direction(0, 0.10));

        Assert.True(map.HasData);
        Assert.Equal(0.10, map.BiasX, 12);
        Assert.Equal(0, map.BiasY, 12);
        Assert.True(map.NormalizedX > 0);
        Assert.Equal("Right", map.DirectionText);
        Assert.Equal("→", map.DirectionArrow);
        Assert.True(
            map.MarkerLeft > (DirectionalBiasMapViewModel.PlotSize - DirectionalBiasMapViewModel.MarkerWidth) / 2);
    }

    [Fact]
    public void UpOvershoot_PushesTheMarkerUpOnScreen()
    {
        var map = Map(Samples.Direction(2, 0.10));

        Assert.Equal(0, map.BiasX, 12);
        Assert.Equal(0.10, map.BiasY, 12);
        Assert.Equal("Up", map.DirectionText);

        // Screen Y grows downwards, so "up" is a smaller top offset.
        Assert.True(
            map.MarkerTop < (DirectionalBiasMapViewModel.PlotSize - DirectionalBiasMapViewModel.MarkerHeight) / 2);
    }

    [Fact]
    public void LeftOvershoot_PushesTheMarkerLeft()
    {
        var map = Map(Samples.Direction(4, 0.10));

        Assert.Equal(-0.10, map.BiasX, 12);
        Assert.Equal(0, map.BiasY, 12);
        Assert.Equal("Left", map.DirectionText);
    }

    [Fact]
    public void OppositeSectorsOfEqualStrength_CancelIntoNoBias()
    {
        var map = Map(
            Samples.Direction(0, 0.12),
            Samples.Direction(4, 0.12));

        Assert.True(map.HasData);
        Assert.Equal(0, map.Magnitude, 12);
        Assert.Equal("Centered", map.DirectionText);
        Assert.StartsWith("No bias", map.SummaryText);
    }

    [Fact]
    public void UndershootInOppositeSectors_AlsoCancels()
    {
        // Both sectors undershoot: each error points inward, so the two cancel.
        var map = Map(
            Samples.Direction(0, -0.08),
            Samples.Direction(4, -0.08));

        Assert.Equal(0, map.BiasX, 12);
        Assert.Equal("Centered", map.DirectionText);
    }

    [Fact]
    public void MissingSectors_DoNotContribute()
    {
        var onlyRight = Map(Samples.Direction(0, 0.10));
        var rightPlusEmpty = Map(
            Samples.Direction(0, 0.10),
            Samples.Direction(1, 0.0, samples: 0, confidence: 0));

        Assert.Equal(onlyRight.BiasX, rightPlusEmpty.BiasX, 12);
        Assert.Equal(onlyRight.BiasY, rightPlusEmpty.BiasY, 12);
        Assert.Equal(onlyRight.SampleCount, rightPlusEmpty.SampleCount);
    }

    [Fact]
    public void LowConfidenceSectorsPullLessThanConfidentOnes()
    {
        var map = Map(
            Samples.Direction(0, 0.10, confidence: 0.9),
            Samples.Direction(6, 0.10, confidence: 0.1));

        // A strong right signal and a weak down signal: X dominates Y.
        Assert.True(map.BiasX > map.BiasY * 4);
    }

    [Fact]
    public void ZeroConfidenceEverywhere_StillShowsADirection()
    {
        var map = Map(Samples.Direction(3, 0.10, samples: 6, confidence: 0));

        Assert.True(map.HasData);
        Assert.True(map.Magnitude > 0);
        Assert.Equal("Upper left", map.DirectionText);
    }

    [Fact]
    public void ExtremeBias_StaysInsideThePlotFrame()
    {
        var map = Map(
            Samples.Direction(1, 9.0),
            Samples.Direction(2, 9.0),
            Samples.Direction(0, 9.0));

        Assert.InRange(map.MarkerLeft, 0, DirectionalBiasMapViewModel.PlotSize - DirectionalBiasMapViewModel.MarkerWidth);
        Assert.InRange(map.MarkerTop, 0, DirectionalBiasMapViewModel.PlotSize - DirectionalBiasMapViewModel.MarkerHeight);
        Assert.InRange(map.NormalizedX, -1, 1);
        Assert.InRange(map.NormalizedY, -1, 1);
        Assert.Equal(1, Math.Sqrt((map.NormalizedX * map.NormalizedX) + (map.NormalizedY * map.NormalizedY)), 9);
    }

    [Fact]
    public void Readout_CarriesTheNumericVectorAndSampleCount()
    {
        var map = Map(Samples.Direction(2, 0.10, samples: 321));

        // cos(90°) is not exactly zero, so only the sign of X is left loose.
        Assert.EndsWith("0.0000", map.XText);
        Assert.Equal("+0.1000", map.YText);
        Assert.Equal(321, map.SampleCount);
        Assert.Contains("Up", map.ToolTipText);
    }
}
