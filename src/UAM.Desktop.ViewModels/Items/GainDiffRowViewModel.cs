using System.Globalization;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// One gain shown before and after: <c>1.000x → 1.006x (+0.6%)</c>. The
/// percentage is relative to the before value, so a small change reads as the
/// same fraction the player sees.
/// </summary>
public sealed class GainDiffRowViewModel
{
    /// <summary>A change smaller than this is shown as no change.</summary>
    public const double VisibleChange = 0.0005;

    /// <summary>A gain beyond this band is called out by the sanity check.</summary>
    public const double PlausibleBand = 0.05;

    public GainDiffRowViewModel(string label, double before, double after)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);

        Label = label;
        Before = before;
        After = after;

        BeforeText = Format(before);
        AfterText = Format(after);

        var relative = before == 0 ? 0 : ((after / before) - 1.0) * 100.0;

        ChangePercent = relative;
        ChangeText = relative.ToString(
            "+0.0;-0.0;0.0",
            CultureInfo.InvariantCulture) + "%";
        IsChanged = Math.Abs(after - before) >= VisibleChange;
        Arrow = !IsChanged ? "=" : after > before ? "→" : "→";
        IsOutsidePlausibleBand = after > 1.0 + PlausibleBand ||
            after < 1.0 - PlausibleBand;
    }

    public string Label { get; }

    public double Before { get; }

    public double After { get; }

    public string BeforeText { get; }

    public string AfterText { get; }

    /// <summary>Relative change in percent, positive when the gain rises.</summary>
    public double ChangePercent { get; }

    public string ChangeText { get; }

    public bool IsChanged { get; }

    public bool IsOutsidePlausibleBand { get; }

    /// <summary>The separator between the two values.</summary>
    public string Arrow { get; }

    public static string Format(double gain)
    {
        return gain.ToString("0.000", CultureInfo.InvariantCulture) + "x";
    }
}
