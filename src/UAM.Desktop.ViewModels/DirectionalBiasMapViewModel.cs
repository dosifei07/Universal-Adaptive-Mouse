using System.Globalization;
using UAM.Desktop.Shared.Formatting;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Two-dimensional projection of the eight-sector directional bias ring, drawn
/// as a mouse marker on a small X/Y plot.
///
/// Bias model (see <c>DirectionalEstimate</c>): every sector stores a signed
/// mean error ratio measured along its outward radial direction, where a
/// positive value means the player overshoots that target. Sector 0 points to
/// screen right and the sectors run counter-clockwise, so sector i points at
/// angle i × 45° with X = cos(angle) (right positive) and Y = sin(angle) (up
/// positive).
///
/// The map turns those eight radial errors into one resultant vector by summing
/// each sector's error along its unit vector, weighted by the analyzer's
/// confidence for that sector. A sector with no samples contributes nothing, and
/// a low-confidence sector moves the marker less than a high-confidence sector
/// with the same error. The sum is divided by the total weight, so the plotted
/// magnitude stays on the same scale as a single sector's error ratio
/// (<see cref="FullScaleErrorRatio"/> maps to the plot radius) whether one or
/// all eight sectors carry data.
///
/// If every sampled sector reports zero confidence (the analyzer says the
/// evidence is insufficient) the weights fall back to 1 so a direction is still
/// visible; the readout never claims more certainty than the data has, and a
/// sector's missing data is never invented.
/// </summary>
public sealed class DirectionalBiasMapViewModel
{
    public const int SectorCount = HeatmapCellViewModel.SectorCount;

    /// <summary>
    /// Error ratio that maps to the plot radius. Matches the heatmap's display
    /// scale so both views agree on how large a bias looks.
    /// </summary>
    public const double FullScaleErrorRatio = EstimateTone.FullScaleErrorRatio;

    /// <summary>Edge length in pixels of the plot the view draws.</summary>
    public const double PlotSize = 200;

    /// <summary>
    /// Rendered marker size in pixels. The traced artwork (Traced_Mouse.svg) is
    /// 276.5 × 533 view units once cropped, so it is drawn tall, not square.
    /// </summary>
    public const double MarkerWidth = 46;

    public const double MarkerHeight = 89;

    /// <summary>
    /// Largest centre offset in pixels. Chosen so the marker stays wholly inside
    /// the plot (25…177 on X, 3.5…196.5 on Y) even at full scale.
    /// </summary>
    public const double MaxOffset = 52;

    /// <summary>Resultant magnitude below this reads as "no bias".</summary>
    private const double CenteredThreshold = 0.005;

    private DirectionalBiasMapViewModel(
        bool hasData,
        int sampleCount,
        double biasX,
        double biasY,
        double magnitude,
        double normalizedX,
        double normalizedY,
        double markerLeft,
        double markerTop,
        string directionText,
        string directionArrow,
        string xText,
        string yText,
        string summaryText,
        string toolTipText)
    {
        HasData = hasData;
        SampleCount = sampleCount;
        BiasX = biasX;
        BiasY = biasY;
        Magnitude = magnitude;
        NormalizedX = normalizedX;
        NormalizedY = normalizedY;
        MarkerLeft = markerLeft;
        MarkerTop = markerTop;
        DirectionText = directionText;
        DirectionArrow = directionArrow;
        XText = xText;
        YText = yText;
        SummaryText = summaryText;
        ToolTipText = toolTipText;
    }

    /// <summary>True when at least one sector has observations.</summary>
    public bool HasData { get; }

    /// <summary>Total observations behind the vector, across all sectors.</summary>
    public int SampleCount { get; }

    /// <summary>Resultant bias along screen right (+X).</summary>
    public double BiasX { get; }

    /// <summary>Resultant bias along screen up (+Y).</summary>
    public double BiasY { get; }

    /// <summary>Length of the resultant bias vector in error-ratio units.</summary>
    public double Magnitude { get; }

    /// <summary>Resultant X mapped to the plot's −1…1 range.</summary>
    public double NormalizedX { get; }

    /// <summary>Resultant Y mapped to the plot's −1…1 range (up positive).</summary>
    public double NormalizedY { get; }

    /// <summary>Marker left edge in plot pixels; safely inside the plot frame.</summary>
    public double MarkerLeft { get; }

    /// <summary>Marker top edge in plot pixels; safely inside the plot frame.</summary>
    public double MarkerTop { get; }

    /// <summary>Nearest of the eight sectors, "Centered", or "No data".</summary>
    public string DirectionText { get; }

    public string DirectionArrow { get; }

    public string XText { get; }

    public string YText { get; }

    public string SummaryText { get; }

    public string ToolTipText { get; }

    /// <summary>Centred marker with an explicit "no data" state.</summary>
    public static DirectionalBiasMapViewModel NoData()
    {
        return FromCells(null);
    }

    /// <summary>
    /// Builds the map from an already-built eight-sector ring. Estimates the
    /// ring does not carry (missing sectors) simply do not contribute.
    /// </summary>
    public static DirectionalBiasMapViewModel FromCells(
        IEnumerable<HeatmapCellViewModel>? cells)
    {
        var sampled = (cells ?? [])
            .Where(cell => cell.HasData &&
                           cell.SampleCount > 0 &&
                           !double.IsNaN(cell.MeanErrorRatio))
            .ToList();

        var hasData = sampled.Count > 0;
        var sampleCount = sampled.Sum(cell => cell.SampleCount);

        // Confidence weighting: an unmeasured or weak sector should not pull the
        // marker as hard as a well-evidenced one.
        var weights = sampled
            .Select(cell => double.IsNaN(cell.Confidence)
                ? 0
                : Math.Clamp(cell.Confidence, 0, 1))
            .ToList();
        var useConfidence = weights.Sum() > 0;

        double weightedX = 0;
        double weightedY = 0;
        double weightTotal = 0;

        for (var index = 0; index < sampled.Count; index++)
        {
            var cell = sampled[index];
            var weight = useConfidence ? weights[index] : 1;
            if (weight <= 0)
            {
                continue;
            }

            var angle = cell.Sector * (Math.PI / 4);
            weightedX += weight * cell.MeanErrorRatio * Math.Cos(angle);
            weightedY += weight * cell.MeanErrorRatio * Math.Sin(angle);
            weightTotal += weight;
        }

        var biasX = weightTotal > 0 ? weightedX / weightTotal : 0;
        var biasY = weightTotal > 0 ? weightedY / weightTotal : 0;
        var magnitude = Math.Sqrt((biasX * biasX) + (biasY * biasY));

        // Scale to the plot, then clamp the length (not each axis separately) so
        // an extreme value slides along the rim instead of leaving the frame.
        var normalizedX = biasX / FullScaleErrorRatio;
        var normalizedY = biasY / FullScaleErrorRatio;
        var length = Math.Sqrt((normalizedX * normalizedX) + (normalizedY * normalizedY));
        if (length > 1)
        {
            normalizedX /= length;
            normalizedY /= length;
        }

        var markerLeft = ((PlotSize - MarkerWidth) / 2) + (normalizedX * MaxOffset);
        var markerTop = ((PlotSize - MarkerHeight) / 2) - (normalizedY * MaxOffset);

        var (directionText, directionArrow) = Describe(hasData, magnitude, biasX, biasY);

        var xText = hasData ? UamFormat.Error(biasX) : "—";
        var yText = hasData ? UamFormat.Error(biasY) : "—";

        var summaryText = !hasData
            ? "No data · mouse at (0, 0)"
            : magnitude < CenteredThreshold
                ? "No bias · mouse at (0, 0)"
                : $"{magnitude.ToString("0.000", CultureInfo.CurrentCulture)} resultant bias";

        var toolTipText = hasData
            ? $"Resultant bias X {xText}, Y {yText} · dominant {directionText} · " +
              $"{UamFormat.Count(sampleCount)} samples"
            : "No directional bias data yet; the mouse is centred at (0, 0).";

        return new DirectionalBiasMapViewModel(
            hasData,
            sampleCount,
            biasX,
            biasY,
            magnitude,
            normalizedX,
            normalizedY,
            markerLeft,
            markerTop,
            directionText,
            directionArrow,
            xText,
            yText,
            summaryText,
            toolTipText);
    }

    private static (string Text, string Arrow) Describe(
        bool hasData,
        double magnitude,
        double biasX,
        double biasY)
    {
        if (!hasData)
        {
            return ("No data", "•");
        }

        if (magnitude < CenteredThreshold)
        {
            return ("Centered", "•");
        }

        // Nearest sector to the resultant angle; Atan2 takes Y up because the
        // bias model measures up as positive (the view flips the sign for pixels).
        var index = (int)Math.Floor((Math.Atan2(biasY, biasX) / (Math.PI / 4)) + 0.5);
        index = ((index % SectorCount) + SectorCount) % SectorCount;

        return (UamFormat.Direction(index), UamFormat.DirectionArrow(index));
    }
}
