using System.Globalization;

namespace UAM.Input;

/// <summary>
/// The one gain rule the Settings page and the CLI both use. The input layer
/// accepts a gain the hook can apply; a value far from 1.0 is treated as a
/// possible typo (11.0 for 1.10) and needs the user's confirmation.
///
/// The numbers are engineering limits, not a calibrated sensitivity range.
/// </summary>
public static class TransformationGainLimits
{
    /// <summary>The largest gain the input layer accepts.</summary>
    public const double Maximum = 10.0;

    /// <summary>The smallest gain the input layer accepts.</summary>
    public const double Minimum = 0.1;

    /// <summary>A gain above this value is treated as a possible typo.</summary>
    public const double MaximumPlausible = 2.0;

    /// <summary>A gain below this value is treated as a possible typo.</summary>
    public const double MinimumPlausible = 0.5;

    /// <summary>True when the value is finite and inside the accepted range.</summary>
    public static bool IsAccepted(double gain)
    {
        return double.IsFinite(gain) && gain >= Minimum && gain <= Maximum;
    }

    /// <summary>True when the value can be a gain at all, before clamping.</summary>
    public static bool IsPositive(double gain)
    {
        return double.IsFinite(gain) && gain > 0;
    }

    /// <summary>True when the value is far enough from 1.0 to look like a typo.</summary>
    public static bool IsExtreme(double gain)
    {
        return gain > MaximumPlausible || gain < MinimumPlausible;
    }

    /// <summary>Moves a positive value into the accepted range.</summary>
    public static double Clamp(double gain)
    {
        return Math.Clamp(gain, Minimum, Maximum);
    }

    /// <summary>Reads a gain typed by a user, using the invariant culture.</summary>
    public static bool TryParse(string? text, out double gain)
    {
        return double.TryParse(
                   text,
                   NumberStyles.Float,
                   CultureInfo.InvariantCulture,
                   out gain) &&
               IsPositive(gain);
    }

    /// <summary>
    /// Reads one gain the way the Settings page shows it: the value that will be
    /// applied, the notice that explains a clamp or an extreme value, and
    /// whether the user must confirm before the hook may start.
    /// </summary>
    public static GainLimitEvaluation Evaluate(string? text, string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);

        if (!TryParse(text, out var gain))
        {
            return new GainLimitEvaluation
            {
                Ok = false,
                Gain = 0
            };
        }

        if (gain > Maximum)
        {
            return new GainLimitEvaluation
            {
                Ok = true,
                Gain = Maximum,
                NeedsConfirmation = true,
                Notice =
                    $"{label} gain {gainToString(gain)} is above {Maximum:0.##} " +
                    $"and will be clamped to {Maximum:0.##}."
            };
        }

        if (gain < Minimum)
        {
            return new GainLimitEvaluation
            {
                Ok = true,
                Gain = Minimum,
                NeedsConfirmation = true,
                Notice =
                    $"{label} gain {gainToString(gain)} is below {Minimum:0.##} " +
                    $"and will be clamped to {Minimum:0.##}."
            };
        }

        if (IsExtreme(gain))
        {
            return new GainLimitEvaluation
            {
                Ok = true,
                Gain = gain,
                NeedsConfirmation = true,
                Notice =
                    $"{label} gain {gainToString(gain)} is an extreme value. " +
                    "Check that it is not a typo such as 11.0 for 1.10."
            };
        }

        return new GainLimitEvaluation
        {
            Ok = true,
            Gain = gain
        };
    }

    private static string gainToString(double gain)
    {
        return gain.ToString("0.###", CultureInfo.InvariantCulture);
    }
}

/// <summary>The result of <see cref="TransformationGainLimits.Evaluate"/>.</summary>
public sealed record GainLimitEvaluation
{
    /// <summary>False when the text is not a positive number.</summary>
    public required bool Ok { get; init; }

    /// <summary>The value to apply, already clamped when that was needed.</summary>
    public required double Gain { get; init; }

    /// <summary>A sentence for the user, or null when the value is plausible.</summary>
    public string? Notice { get; init; }

    /// <summary>True when a clamp or an extreme value needs confirmation.</summary>
    public bool NeedsConfirmation { get; init; }
}
