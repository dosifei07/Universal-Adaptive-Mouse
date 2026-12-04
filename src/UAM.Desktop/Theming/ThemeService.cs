using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace UAM.Desktop.Theming;

/// <summary>
/// Applies a <see cref="UamTheme"/> to the running application. The palette is
/// written into the application resource dictionary, so every view that binds
/// through <c>DynamicResource</c> repaints immediately. The selection lasts for
/// the lifetime of the process; nothing is written to the database.
/// </summary>
public sealed class ThemeService
{
    private ThemeService()
    {
        Themes = ThemeCatalog.All;
        Current = Themes[0];
    }

    public static ThemeService Instance { get; } = new();

    public IReadOnlyList<UamTheme> Themes { get; }

    public UamTheme Current { get; private set; }

    /// <summary>
    /// Raised after a theme is applied. Views that paint with pre-computed
    /// brushes (rather than dynamic resources) can rebuild on this event.
    /// </summary>
    public event EventHandler? ThemeChanged;

    /// <summary>
    /// Applies the theme with the given id. An unknown id is ignored so a
    /// stale preference can never leave the app with no palette.
    /// </summary>
    public bool Apply(string id)
    {
        var theme = Themes.FirstOrDefault(
            x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));

        return theme is not null && Apply(theme);
    }

    public bool Apply(UamTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);

        if (!Themes.Contains(theme))
        {
            theme = Themes[0];
        }

        Current = theme;

        // UAM.Desktop sits inside the UAM.* namespace, so the type must be
        // qualified or 'Application' resolves to the UAM.Application project.
        var application = Avalonia.Application.Current;

        if (application is null)
        {
            return false;
        }

        Set(application, "AccentBrush", theme.Accent);
        Set(application, "AccentHoverBrush", theme.AccentHover);
        Set(application, "AccentSoftBrush", theme.AccentSoft);
        Set(application, "AccentTextBrush", theme.AccentText);

        Set(application, "AppBackgroundBrush", theme.Background);
        Set(application, "SurfaceBrush", theme.Surface);
        Set(application, "CardBrush", theme.Card);
        Set(application, "CardHoverBrush", theme.CardHover);
        Set(application, "BorderBrush", theme.Border);
        Set(application, "DividerBrush", theme.Divider);
        Set(application, "TableHeaderBrush", theme.TableHeader);

        Set(application, "TextPrimaryBrush", theme.TextPrimary);
        Set(application, "TextSecondaryBrush", theme.TextSecondary);
        Set(application, "TextMutedBrush", theme.TextMuted);

        Set(application, "SuccessBrush", theme.Success);
        Set(application, "SuccessSoftBrush", theme.SuccessSoft);
        Set(application, "WarningBrush", theme.Warning);
        Set(application, "WarningSoftBrush", theme.WarningSoft);
        Set(application, "DangerBrush", theme.Danger);
        Set(application, "DangerSoftBrush", theme.DangerSoft);

        Set(application, "HeatmapNoDataBrush", theme.HeatmapNoData);
        Set(application, "HeatmapInsufficientBrush", theme.HeatmapInsufficient);
        Set(application, "HeatmapCenteredBrush", theme.HeatmapCentered);
        Set(application, "HeatmapOvershootBrush", theme.HeatmapOvershoot);
        Set(application, "HeatmapUndershootBrush", theme.HeatmapUndershoot);

        application.RequestedThemeVariant = theme.IsDark
            ? ThemeVariant.Dark
            : ThemeVariant.Light;

        ThemeChanged?.Invoke(this, EventArgs.Empty);

        return true;
    }

    private static void Set(Avalonia.Application application, string key, string hex)
    {
        application.Resources[key] = new SolidColorBrush(Color.Parse(hex));
    }
}
