using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop;

/// <summary>
/// Maps an estimate's tone and bias magnitude to a display brush. Colours come
/// from the active theme's heatmap tokens, so switching themes recolours the
/// heatmap; this is a presentation concern only and never changes analysis
/// values.
/// </summary>
public sealed class EstimateBrushConverter : IValueConverter
{
    public object Convert(
        object? value,
        Type targetType,
        object? parameter,
        CultureInfo culture)
    {
        HeatmapTone tone;
        double intensity;

        switch (value)
        {
            case HeatmapCellViewModel cell:
                tone = cell.Tone;
                intensity = cell.Intensity;
                break;
            case SpeedEstimateViewModel speed:
                tone = speed.Tone;
                intensity = speed.Intensity;
                break;
            default:
                return ThemeBrush("HeatmapNoDataBrush", "#ECEEF3");
        }

        return tone switch
        {
            HeatmapTone.NoData => ThemeBrush("HeatmapNoDataBrush", "#ECEEF3"),
            HeatmapTone.Insufficient => ThemeBrush("HeatmapInsufficientBrush", "#F6E7C0"),
            HeatmapTone.Centered => ThemeBrush("HeatmapCenteredBrush", "#D6EEDD"),
            HeatmapTone.Overshoot => Tint("HeatmapOvershootBrush", "#C0392B", intensity),
            HeatmapTone.Undershoot => Tint("HeatmapUndershootBrush", "#2563AE", intensity),
            _ => ThemeBrush("HeatmapNoDataBrush", "#ECEEF3")
        };
    }

    public object ConvertBack(
        object? value,
        Type targetType,
        object? parameter,
        CultureInfo culture)
    {
        throw new NotSupportedException();
    }

    private static IBrush Tint(string key, string fallback, double intensity)
    {
        var strength = Math.Clamp(intensity, 0.08, 1.0);
        var alpha = (byte)Math.Round(45 + (strength * 150));
        var color = ThemeColor(key, fallback);

        return new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
    }

    private static IBrush ThemeBrush(string key, string fallback)
    {
        return new SolidColorBrush(ThemeColor(key, fallback));
    }

    private static Color ThemeColor(string key, string fallback)
    {
        // Qualified: 'Application' alone resolves to the UAM.Application project.
        var application = Avalonia.Application.Current;

        if (application is not null &&
            application.Resources.TryGetResource(key, null, out var value) &&
            value is ISolidColorBrush brush)
        {
            return brush.Color;
        }

        return Color.Parse(fallback);
    }
}
