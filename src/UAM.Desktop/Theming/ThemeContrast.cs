using System;
using System.Collections.Generic;
using Avalonia.Media;

namespace UAM.Desktop.Theming;

/// <summary>
/// Reports text/background pairs in a palette whose contrast is too low to
/// read comfortably. The check follows the WCAG 2 relative-luminance formula
/// and is advisory: a user can still save a palette, but the editor says which
/// pair is hard to read and the ratio it measured.
/// </summary>
public static class ThemeContrast
{
    /// <summary>WCAG AA threshold for normal-sized text.</summary>
    public const double MinimumRatio = 4.5;

    public static double RelativeLuminance(Color color)
    {
        static double Channel(byte value)
        {
            var s = value / 255.0;
            return s <= 0.03928
                ? s / 12.92
                : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) +
               0.7152 * Channel(color.G) +
               0.0722 * Channel(color.B);
    }

    public static double ContrastRatio(Color first, Color second)
    {
        var a = RelativeLuminance(first);
        var b = RelativeLuminance(second);
        var lighter = Math.Max(a, b);
        var darker = Math.Min(a, b);
        return (lighter + 0.05) / (darker + 0.05);
    }

    /// <summary>Human-readable warnings for every pair below the threshold.</summary>
    public static IReadOnlyList<string> FindIssues(UamTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);

        var issues = new List<string>();

        void Check(string name, string foreground, Color background)
        {
            if (!Color.TryParse(foreground, out var fg))
            {
                return;
            }

            var ratio = ContrastRatio(fg, background);

            if (ratio < MinimumRatio)
            {
                issues.Add(
                    $"{name}: {ratio:0.0}:1 (needs {MinimumRatio:0.0}:1)");
            }
        }

        // Glass surfaces are translucent, so measure text against the card
        // colour as it appears after compositing over the page background.
        if (!Color.TryParse(theme.Background, out var background) ||
            !Color.TryParse(theme.Card, out var opaqueCard))
        {
            return issues;
        }

        var card = theme.Material == ThemeMaterial.LiquidGlass
            ? GlassPalette.Composite(GlassPalette.CardColor(theme), background)
            : opaqueCard;
        var primary = theme.TextPrimary;
        var secondary = theme.TextSecondary;
        var muted = theme.TextMuted;
        var inputLabel = string.IsNullOrWhiteSpace(theme.InputLabel)
            ? muted
            : theme.InputLabel;

        Check("Primary text on background", primary, background);
        Check("Primary text on cards", primary, card);
        Check("Secondary text on cards", secondary, card);
        Check("Muted text on cards", muted, card);
        Check("Input labels on cards", inputLabel, card);
        Check("Input labels on background", inputLabel, background);
        if (Color.TryParse(theme.Accent, out var accent))
        {
            Check("Text on accent", theme.AccentText, accent);
        }
        Check("Success text on cards", theme.Success, card);
        Check("Warning text on cards", theme.Warning, card);
        Check("Danger text on cards", theme.Danger, card);

        return issues;
    }
}
