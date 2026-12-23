using System;
using Avalonia;
using Avalonia.Media;

namespace UAM.Desktop.Theming;

/// <summary>
/// Computes the derived Liquid Glass colours from the active palette tokens.
/// Both <see cref="ThemeService"/> and <see cref="ThemeContrast"/> use this
/// class, so the applied brushes and the contrast check always agree.
/// </summary>
public static class GlassPalette
{
    public const double DarkCardAlpha = 0.82;

    public const double LightCardAlpha = 0.86;

    public const double DarkSurfaceAlpha = 0.87;

    public const double LightSurfaceAlpha = 0.88;

    public const string FlatCardShadow = "0 1 2 0 #12000000";

    public const string NoShadow = "0 0 0 0 #00000000";

    public static double CardAlpha(UamTheme theme) =>
        theme.IsDark ? DarkCardAlpha : LightCardAlpha;

    public static double SurfaceAlpha(UamTheme theme) =>
        theme.IsDark ? DarkSurfaceAlpha : LightSurfaceAlpha;

    public static Color WithAlpha(string hex, double alpha) =>
        WithAlpha(Color.Parse(hex), alpha);

    public static Color WithAlpha(Color color, double alpha)
    {
        var value = (byte)Math.Clamp(Math.Round(alpha * 255d), 0, 255);
        return Color.FromArgb(value, color.R, color.G, color.B);
    }

    /// <summary>Draws <paramref name="top"/> over <paramref name="bottom"/>.</summary>
    public static Color Composite(Color top, Color bottom)
    {
        var alpha = top.A / 255d;

        byte Mix(byte foreground, byte background) =>
            (byte)Math.Round(foreground * alpha + background * (1 - alpha));

        return Color.FromArgb(
            255,
            Mix(top.R, bottom.R),
            Mix(top.G, bottom.G),
            Mix(top.B, bottom.B));
    }

    /// <summary>Mixes two opaque colours; <paramref name="amount"/> is the share of <paramref name="top"/>.</summary>
    public static Color Blend(Color top, Color bottom, double amount) =>
        Composite(WithAlpha(top, amount), bottom);

    public static Color CardColor(UamTheme theme) =>
        WithAlpha(theme.Card, CardAlpha(theme));

    public static Color CardHoverColor(UamTheme theme) =>
        WithAlpha(theme.CardHover, Math.Min(1d, CardAlpha(theme) + 0.06));

    public static Color SurfaceColor(UamTheme theme) =>
        WithAlpha(theme.Surface, SurfaceAlpha(theme));

    public static string RimHex(UamTheme theme) =>
        theme.IsDark ? "#24FFFFFF" : "#1F000000";

    public static string HighlightHex(UamTheme theme) =>
        theme.IsDark ? "#1AFFFFFF" : "#80FFFFFF";

    public static string ActionBorderHex(UamTheme theme) =>
        theme.IsDark ? "#40FFFFFF" : "#66FFFFFF";

    public static string CardShadow(UamTheme theme) =>
        $"inset 0 1 0 0 {HighlightHex(theme)}, " +
        (theme.IsDark ? "0 10 28 0 #55000000" : "0 8 24 0 #14000000");

    public static string PillShadow(UamTheme theme) =>
        theme.IsDark ? "0 4 14 0 #40000000" : "0 3 10 0 #10000000";

    public static string ChromeShadow(UamTheme theme) =>
        theme.IsDark ? "0 2 12 0 #33000000" : "0 2 10 0 #0A000000";

    public static string ActionShadow(UamTheme theme) =>
        $"inset 0 1 0 0 {HighlightHex(theme)}, " +
        (theme.IsDark ? "0 6 18 0 #33000000" : "0 4 14 0 #14000000");

    /// <summary>
    /// The subtle two-stop content background for glass themes. Flat themes
    /// keep the solid app background.
    /// </summary>
    public static IBrush BackdropBrush(UamTheme theme, bool glass)
    {
        var background = Color.Parse(theme.Background);

        if (!glass)
        {
            return new SolidColorBrush(background);
        }

        var accentSoft = Color.Parse(theme.AccentSoft);
        var second = Blend(
            accentSoft,
            background,
            theme.IsDark ? 0.22 : 0.40);

        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(background, 0),
                new GradientStop(second, 1)
            }
        };
    }

    /// <summary>
    /// The card colour as it appears after compositing over the page
    /// background. Flat themes return the opaque card token unchanged.
    /// </summary>
    public static Color EffectiveCard(UamTheme theme)
    {
        var card = Color.Parse(theme.Card);

        if (theme.Material != ThemeMaterial.LiquidGlass)
        {
            return card;
        }

        return Composite(CardColor(theme), Color.Parse(theme.Background));
    }
}
