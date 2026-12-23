using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using UAM.Application;

namespace UAM.Desktop.Theming;

/// <summary>
/// Applies a <see cref="UamTheme"/> to the running application. The palette is
/// written into the application resource dictionary, so every view that binds
/// through <c>DynamicResource</c> repaints immediately. The selection and the
/// user's saved palettes are stored in <c>uam.themes.json</c> beside the local
/// database; theming never affects stored analysis or profiles.
/// </summary>
public sealed class ThemeService
{
    private readonly ObservableCollection<UamTheme> _themes =
        new(ThemeCatalog.All);

    private ThemePreferences _preferences = ThemePreferences.CreateInMemory();

    private const string MotionStylesSource =
        "avares://UAM.Desktop/Theming/GlassMotion.axaml";

    private ThemeService()
    {
        Themes = new ReadOnlyObservableCollection<UamTheme>(_themes);
        Current = _themes[0];
    }

    public static ThemeService Instance { get; } = new();

    public ReadOnlyObservableCollection<UamTheme> Themes { get; }

    public UamTheme Current { get; private set; }

    /// <summary>Force flat surfaces even on a Liquid Glass theme.</summary>
    public bool SolidSurfaces { get; private set; }

    /// <summary>Disable glass transitions.</summary>
    public bool ReducedMotion { get; private set; }

    /// <summary>
    /// Raised after a theme is applied or the list of themes changes. Views
    /// that paint with pre-computed brushes (rather than dynamic resources)
    /// can rebuild on this event.
    /// </summary>
    public event EventHandler? ThemeChanged;

    /// <summary>
    /// Loads the saved selection and custom palettes. Call once at startup,
    /// before the first window is built; a missing or broken file leaves the
    /// built-in themes untouched.
    /// </summary>
    public void Initialize(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            return;
        }

        _preferences = ThemePreferences.ForDatabase(databasePath);
        SolidSurfaces = _preferences.SolidSurfaces;
        ReducedMotion = _preferences.ReducedMotion;

        foreach (var theme in _preferences.CustomThemes)
        {
            if (_themes.All(x => !string.Equals(
                    x.Id,
                    theme.Id,
                    StringComparison.OrdinalIgnoreCase)))
            {
                _themes.Add(theme with { IsCustom = true });
            }
        }

        if (!string.IsNullOrWhiteSpace(_preferences.CurrentId))
        {
            var stored = _themes.FirstOrDefault(x => string.Equals(
                x.Id,
                _preferences.CurrentId,
                StringComparison.OrdinalIgnoreCase));

            if (stored is not null)
            {
                Current = stored;
            }
        }
    }

    /// <summary>
    /// Applies the theme with the given id. An unknown id is ignored so a
    /// stale preference can never leave the app with no palette.
    /// </summary>
    public bool Apply(string id)
    {
        var theme = _themes.FirstOrDefault(
            x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));

        return theme is not null && Apply(theme);
    }

    public bool Apply(UamTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);

        if (!theme.IsValid())
        {
            return false;
        }

        Current = theme;
        ApplyPalette(theme);
        Persist();

        ThemeChanged?.Invoke(this, EventArgs.Empty);

        return true;
    }

    /// <summary>
    /// Adds a user palette, or replaces the saved palette with the same id.
    /// The saved theme is applied immediately. Returns false when the palette
    /// or its name is unusable.
    /// </summary>
    public bool SaveCustomTheme(UamTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);

        if (string.IsNullOrWhiteSpace(theme.Name) || !theme.IsValid())
        {
            return false;
        }

        var stored = theme with
        {
            IsCustom = true,
            Id = string.IsNullOrWhiteSpace(theme.Id)
                ? "custom-" + Guid.NewGuid().ToString("N")[..8]
                : theme.Id
        };

        var index = _themes
            .Select((item, position) => (item, position))
            .Where(x => string.Equals(
                x.item.Id,
                stored.Id,
                StringComparison.OrdinalIgnoreCase))
            .Select(x => x.position)
            .DefaultIfEmpty(-1)
            .First();

        if (index >= 0)
        {
            _themes[index] = stored;
        }
        else
        {
            _themes.Add(stored);
        }

        return Apply(stored);
    }

    /// <summary>Switches the solid-surfaces preference and repaints at once.</summary>
    public void SetSolidSurfaces(bool value)
    {
        if (SolidSurfaces == value)
        {
            return;
        }

        SolidSurfaces = value;
        ApplyPalette(Current);
        Persist();
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Switches the reduced-motion preference and repaints at once.</summary>
    public void SetReducedMotion(bool value)
    {
        if (ReducedMotion == value)
        {
            return;
        }

        ReducedMotion = value;
        ApplyPalette(Current);
        Persist();
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Deletes a saved palette. Built-in themes cannot be deleted.</summary>
    public bool DeleteCustomTheme(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var theme = _themes.FirstOrDefault(x => string.Equals(
            x.Id,
            id,
            StringComparison.OrdinalIgnoreCase));

        if (theme is not { IsCustom: true })
        {
            return false;
        }

        _themes.Remove(theme);

        if (string.Equals(Current.Id, id, StringComparison.OrdinalIgnoreCase))
        {
            Apply(_themes[0]);
        }
        else
        {
            Persist();
            ThemeChanged?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    private void ApplyPalette(UamTheme theme)
    {
        // UAM.Desktop sits inside the UAM.* namespace, so the type must be
        // qualified or 'Application' resolves to the UAM.Application project.
        var application = Avalonia.Application.Current;

        if (application is null)
        {
            return;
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
        Set(
            application,
            "InputLabelBrush",
            string.IsNullOrWhiteSpace(theme.InputLabel)
                ? theme.TextMuted
                : theme.InputLabel);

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

        ApplyGlassResources(application, theme);
        ApplyMotion(application);
    }

    private void ApplyGlassResources(
        Avalonia.Application application,
        UamTheme theme)
    {
        var glass = theme.Material == ThemeMaterial.LiquidGlass && !SolidSurfaces;

        if (!glass)
        {
            // Flat and solid modes keep the original card look exactly: the
            // glass style classes resolve to the same values as .card,
            // .chip and .primary.
            SetColor(application, "GlassCardBrush", theme.Card);
            SetColor(application, "GlassCardHoverBrush", theme.CardHover);
            SetColor(application, "GlassSurfaceBrush", theme.Surface);
            SetColor(application, "GlassBorderBrush", theme.Border);
            SetColor(application, "GlassPillBrush", theme.AccentSoft);
            SetColor(application, "GlassPillBorderBrush", "#00000000");
            SetColor(application, "GlassActionBrush", theme.Accent);
            SetColor(application, "GlassActionHoverBrush", theme.AccentHover);
            SetColor(application, "GlassActionBorderBrush", "#00000000");
            application.Resources["GlassBackdropBrush"] =
                GlassPalette.BackdropBrush(theme, glass: false);
            SetShadow(application, "GlassCardShadow", GlassPalette.FlatCardShadow);
            SetShadow(application, "GlassPillShadow", GlassPalette.NoShadow);
            SetShadow(application, "GlassChromeShadow", GlassPalette.NoShadow);
            SetShadow(application, "GlassActionShadow", GlassPalette.NoShadow);
            SetShadow(application, "GlassDisabledShadow", GlassPalette.NoShadow);
            SetRadius(application, "GlassCardRadius", 14);
            SetRadius(application, "GlassPillRadius", 999);
            SetRadius(application, "GlassNavRadius", 10);
            SetRadius(application, "GlassInputRadius", 8);
            SetRadius(application, "GlassActionRadius", 8);
            SetThickness(application, "GlassPillBorderThickness", 0);
            SetThickness(application, "GlassActionBorderThickness", 0);
            SetDouble(application, "GlassActionPressedOpacity", 1d);
            return;
        }

        var rim = Color.Parse(GlassPalette.RimHex(theme));

        application.Resources["GlassCardBrush"] =
            new SolidColorBrush(GlassPalette.CardColor(theme));
        application.Resources["GlassCardHoverBrush"] =
            new SolidColorBrush(GlassPalette.CardHoverColor(theme));
        application.Resources["GlassSurfaceBrush"] =
            new SolidColorBrush(GlassPalette.SurfaceColor(theme));
        application.Resources["GlassBorderBrush"] = new SolidColorBrush(rim);
        application.Resources["GlassPillBrush"] = new SolidColorBrush(
            GlassPalette.WithAlpha(theme.AccentSoft, 0.90));
        application.Resources["GlassPillBorderBrush"] = new SolidColorBrush(rim);
        application.Resources["GlassActionBrush"] = new SolidColorBrush(
            GlassPalette.WithAlpha(theme.Accent, 0.92));
        application.Resources["GlassActionHoverBrush"] = new SolidColorBrush(
            GlassPalette.WithAlpha(theme.AccentHover, 0.96));
        application.Resources["GlassActionBorderBrush"] =
            new SolidColorBrush(Color.Parse(GlassPalette.ActionBorderHex(theme)));
        application.Resources["GlassBackdropBrush"] =
            GlassPalette.BackdropBrush(theme, glass: true);
        SetShadow(application, "GlassCardShadow", GlassPalette.CardShadow(theme));
        SetShadow(application, "GlassPillShadow", GlassPalette.PillShadow(theme));
        SetShadow(application, "GlassChromeShadow", GlassPalette.ChromeShadow(theme));
        SetShadow(application, "GlassActionShadow", GlassPalette.ActionShadow(theme));
        SetShadow(application, "GlassDisabledShadow", GlassPalette.NoShadow);
        SetRadius(application, "GlassCardRadius", 17);
        SetRadius(application, "GlassPillRadius", 999);
        // The navigation row is wide and short; a full pill makes the
        // selected background look like a lens. Keep a rounded rectangle
        // instead, slightly softer than the flat 10 px corner.
        SetRadius(application, "GlassNavRadius", 14);
        SetRadius(application, "GlassInputRadius", 11);
        SetRadius(application, "GlassActionRadius", 11);
        SetThickness(application, "GlassPillBorderThickness", 1);
        SetThickness(application, "GlassActionBorderThickness", 1);
        SetDouble(application, "GlassActionPressedOpacity", 0.9d);
    }

    private void ApplyMotion(Avalonia.Application application)
    {
        var existing = application.Styles
            .OfType<StyleInclude>()
            .FirstOrDefault(x => string.Equals(
                x.Source?.ToString(),
                MotionStylesSource,
                StringComparison.OrdinalIgnoreCase));

        if (ReducedMotion)
        {
            if (existing is not null)
            {
                application.Styles.Remove(existing);
            }

            return;
        }

        if (existing is null)
        {
            application.Styles.Add(new StyleInclude(new Uri("avares://UAM.Desktop/"))
            {
                Source = new Uri(MotionStylesSource)
            });
        }
    }

    private void Persist()
    {
        _preferences.Save(
            Current.Id,
            _themes.Where(x => x.IsCustom),
            SolidSurfaces,
            ReducedMotion);
    }

    private static void Set(Avalonia.Application application, string key, string hex)
    {
        application.Resources[key] = new SolidColorBrush(Color.Parse(hex));
    }

    private static void SetColor(
        Avalonia.Application application,
        string key,
        string hex)
    {
        application.Resources[key] = new SolidColorBrush(Color.Parse(hex));
    }

    private static void SetRadius(
        Avalonia.Application application,
        string key,
        double radius)
    {
        application.Resources[key] = new CornerRadius(radius);
    }

    private static void SetShadow(
        Avalonia.Application application,
        string key,
        string value)
    {
        application.Resources[key] = BoxShadows.Parse(value);
    }

    private static void SetThickness(
        Avalonia.Application application,
        string key,
        double thickness)
    {
        application.Resources[key] = new Thickness(thickness);
    }

    private static void SetDouble(
        Avalonia.Application application,
        string key,
        double value)
    {
        application.Resources[key] = value;
    }
}
