using System.Text.Json.Serialization;

namespace UAM.Desktop.ViewModels;

/// <summary>The shapes the custom crosshair can draw.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CrosshairShape
{
    Cross,
    Dot,
    Circle,
    CrossWithDot
}

/// <summary>
/// The user's crosshair appearance. It is presentation only: the Lab grid
/// draws this crosshair at its own cursor, and UAM never draws it over a game
/// or changes the OS pointer.
/// </summary>
public sealed record CrosshairSettings
{
    public const string DefaultColor = "#00FF00";
    public const string DefaultOutlineColor = "#000000";

    public const double MinimumLength = 1;
    public const double MaximumLength = 60;
    public const double MinimumGap = 0;
    public const double MaximumGap = 40;
    public const double MinimumThickness = 1;
    public const double MaximumThickness = 20;
    public const double MinimumDotSize = 1;
    public const double MaximumDotSize = 20;
    public const double MinimumOutlineThickness = 0;
    public const double MaximumOutlineThickness = 10;
    public const double MinimumOpacity = 0;
    public const double MaximumOpacity = 100;
    public const double MinimumOffset = -100;
    public const double MaximumOffset = 100;

    public CrosshairShape Shape { get; init; } = CrosshairShape.Cross;

    public string Color { get; init; } = DefaultColor;

    public string OutlineColor { get; init; } = DefaultOutlineColor;

    public double Length { get; init; } = 10;

    public double Gap { get; init; } = 4;

    public double Thickness { get; init; } = 2;

    public double DotSize { get; init; } = 3;

    public double OutlineThickness { get; init; } = 1;

    public double Opacity { get; init; } = 100;

    public double OffsetX { get; init; }

    public double OffsetY { get; init; }

    public static CrosshairSettings Default => new();

    /// <summary>True when the text is a six-digit hex colour, with or without '#'.</summary>
    public static bool IsValidHexColor(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        var digits = trimmed.StartsWith('#') ? trimmed[1..] : trimmed;

        return digits.Length == 6 &&
               digits.All(Uri.IsHexDigit);
    }

    /// <summary>Returns one uppercase #RRGGBB value, or the fallback.</summary>
    public static string NormalizeHexColor(string? text, string fallback)
    {
        if (!IsValidHexColor(text))
        {
            return fallback;
        }

        var digits = text!.Trim().TrimStart('#');

        return "#" + digits.ToUpperInvariant();
    }

    /// <summary>
    /// Limits every value to a drawable range and replaces an unknown shape or
    /// an unreadable colour with the default. A stored or loaded crosshair is
    /// always safe to render.
    /// </summary>
    public CrosshairSettings Normalize()
    {
        var defaults = Default;

        return this with
        {
            Shape = Enum.IsDefined(Shape) ? Shape : defaults.Shape,
            Color = NormalizeHexColor(Color, defaults.Color),
            OutlineColor = NormalizeHexColor(OutlineColor, defaults.OutlineColor),
            Length = Clamp(Length, MinimumLength, MaximumLength, defaults.Length),
            Gap = Clamp(Gap, MinimumGap, MaximumGap, defaults.Gap),
            Thickness = Clamp(
                Thickness, MinimumThickness, MaximumThickness, defaults.Thickness),
            DotSize = Clamp(DotSize, MinimumDotSize, MaximumDotSize, defaults.DotSize),
            OutlineThickness = Clamp(
                OutlineThickness,
                MinimumOutlineThickness,
                MaximumOutlineThickness,
                defaults.OutlineThickness),
            Opacity = Clamp(Opacity, MinimumOpacity, MaximumOpacity, defaults.Opacity),
            OffsetX = Clamp(OffsetX, MinimumOffset, MaximumOffset, defaults.OffsetX),
            OffsetY = Clamp(OffsetY, MinimumOffset, MaximumOffset, defaults.OffsetY)
        };
    }

    private static double Clamp(
        double value,
        double minimum,
        double maximum,
        double fallback)
    {
        return double.IsFinite(value)
            ? Math.Clamp(value, minimum, maximum)
            : fallback;
    }
}
