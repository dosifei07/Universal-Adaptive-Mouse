using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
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

    private ThemeService()
    {
        Themes = new ReadOnlyObservableCollection<UamTheme>(_themes);
        Current = _themes[0];
    }

    public static ThemeService Instance { get; } = new();

    public ReadOnlyObservableCollection<UamTheme> Themes { get; }

    public UamTheme Current { get; private set; }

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
    }

    private void Persist()
    {
        _preferences.Save(
            Current.Id,
            _themes.Where(x => x.IsCustom));
    }

    private static void Set(Avalonia.Application application, string key, string hex)
    {
        application.Resources[key] = new SolidColorBrush(Color.Parse(hex));
    }
}
