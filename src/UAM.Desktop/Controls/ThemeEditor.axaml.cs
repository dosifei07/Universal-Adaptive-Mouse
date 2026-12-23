using System.Linq;
using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using UAM.Desktop.Theming;

namespace UAM.Desktop.Controls;

/// <summary>
/// Creates and edits saved colour palettes. The draft is previewed locally so
/// typing a hex value cannot repaint the whole app until it is saved.
/// </summary>
public partial class ThemeEditor : UserControl
{
    private readonly ColorField[] _fields;
    private UamTheme _baseTheme = ThemeService.Instance.Current;
    private string _editingId = string.Empty;
    private string _loadedId = string.Empty;

    public ThemeEditor()
    {
        InitializeComponent();

        _fields =
        [
            FldAccent, FldAccentHover, FldAccentSoft, FldAccentText,
            FldBackground, FldSurface, FldCard, FldCardHover, FldBorder,
            FldDivider, FldTableHeader,
            FldTextPrimary, FldTextSecondary, FldTextMuted, FldInputLabel,
            FldSuccess, FldWarning, FldDanger,
            FldHeatmapNoData, FldHeatmapInsufficient, FldHeatmapCentered,
            FldHeatmapOvershoot, FldHeatmapUndershoot
        ];

        foreach (var field in _fields)
        {
            field.ValueChanged += OnColorChanged;
        }

        LoadFrom(_baseTheme);
    }

    protected override void OnAttachedToVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ThemeService.Instance.ThemeChanged += OnThemeChanged;
    }

    protected override void OnDetachedFromVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ThemeService.Instance.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        // The picker can re-apply the palette this editor just saved. The fields
        // already show it, and reloading would clear the "Saved …" message, so
        // leave the editor as it is until the current palette really changes.
        if (string.Equals(
                ThemeService.Instance.Current.Id,
                _loadedId,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        LoadFrom(ThemeService.Instance.Current);
    }

    private void OnColorChanged(object? sender, EventArgs e)
    {
        UpdatePreview();
    }

    private void OnFieldChanged(object? sender, TextChangedEventArgs e)
    {
        UpdatePreview();
    }

    private void OnDarkChanged(object? sender, RoutedEventArgs e)
    {
        UpdatePreview();
    }

    private void OnGlassChanged(object? sender, RoutedEventArgs e)
    {
        UpdatePreview();
    }

    private void LoadFrom(UamTheme theme, bool asCopy = false)
    {
        _baseTheme = theme;
        _editingId = asCopy || !theme.IsCustom ? string.Empty : theme.Id;

        NameBox.Text = asCopy
            ? theme.Name
            : theme.IsCustom ? theme.Name : theme.Name + " copy";
        DarkBox.IsChecked = theme.IsDark;
        GlassBox.IsChecked = theme.Material == ThemeMaterial.LiquidGlass;
        DeleteButton.IsVisible = !asCopy && theme.IsCustom;

        FldAccent.Value = theme.Accent;
        FldAccentHover.Value = theme.AccentHover;
        FldAccentSoft.Value = theme.AccentSoft;
        FldAccentText.Value = theme.AccentText;
        FldBackground.Value = theme.Background;
        FldSurface.Value = theme.Surface;
        FldCard.Value = theme.Card;
        FldCardHover.Value = theme.CardHover;
        FldBorder.Value = theme.Border;
        FldDivider.Value = theme.Divider;
        FldTableHeader.Value = theme.TableHeader;
        FldTextPrimary.Value = theme.TextPrimary;
        FldTextSecondary.Value = theme.TextSecondary;
        FldTextMuted.Value = theme.TextMuted;
        FldInputLabel.Value = string.IsNullOrWhiteSpace(theme.InputLabel)
            ? theme.TextMuted
            : theme.InputLabel;
        FldSuccess.Value = theme.Success;
        FldWarning.Value = theme.Warning;
        FldDanger.Value = theme.Danger;
        FldHeatmapNoData.Value = theme.HeatmapNoData;
        FldHeatmapInsufficient.Value = theme.HeatmapInsufficient;
        FldHeatmapCentered.Value = theme.HeatmapCentered;
        FldHeatmapOvershoot.Value = theme.HeatmapOvershoot;
        FldHeatmapUndershoot.Value = theme.HeatmapUndershoot;

        _loadedId = theme.Id;
        SetStatus(null, false);
        UpdatePreview();
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (!TryBuildTheme(out var theme, out var error))
        {
            SetStatus(error, isError: true);
            return;
        }

        if (!ThemeService.Instance.SaveCustomTheme(theme))
        {
            SetStatus("The palette could not be saved.", isError: true);
            return;
        }

        LoadFrom(ThemeService.Instance.Current);
        SetStatus(
            $"Saved \"{ThemeService.Instance.Current.Name}\" and applied it.",
            isError: false);
    }

    private void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_editingId))
        {
            return;
        }

        var name = ThemeService.Instance.Current.Name;

        if (!ThemeService.Instance.DeleteCustomTheme(_editingId))
        {
            SetStatus("Only a saved palette can be deleted.", isError: true);
            return;
        }

        LoadFrom(ThemeService.Instance.Current);
        SetStatus($"Deleted \"{name}\".", isError: false);
    }

    private void OnReset(object? sender, RoutedEventArgs e)
    {
        LoadFrom(ThemeService.Instance.Current);
    }

    /// <summary>Writes the current draft to a file the user chooses.</summary>
    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (!TryBuildTheme(out var theme, out var error))
        {
            SetStatus(error, isError: true);
            return;
        }

        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            {
                SetStatus(
                    "File dialogs are not available on this platform.",
                    isError: true);
                return;
            }

            var safeName = new string(theme.Name
                .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')
                .ToArray());

            var file = await storage.SaveFilePickerAsync(
                new FilePickerSaveOptions
                {
                    Title = "Export UAM theme",
                    SuggestedFileName = $"uam-theme-{safeName}.json",
                    DefaultExtension = "json",
                    FileTypeChoices =
                    [
                        new FilePickerFileType("UAM theme")
                        {
                            Patterns = ["*.json"]
                        }
                    ]
                });

            if (file?.TryGetLocalPath() is not { } path)
            {
                return;
            }

            await File.WriteAllTextAsync(path, ThemeTransfer.Serialize(theme));
            SetStatus($"Exported the palette to {path}.", isError: false);
        }
        catch (Exception exception)
        {
            SetStatus($"Could not export the theme: {exception.Message}", isError: true);
        }
    }

    /// <summary>
    /// Loads an exported palette into the editor as a copy. The user still has
    /// to save it, so an import can be inspected before it changes the app.
    /// </summary>
    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            {
                SetStatus(
                    "File dialogs are not available on this platform.",
                    isError: true);
                return;
            }

            var files = await storage.OpenFilePickerAsync(
                new FilePickerOpenOptions
                {
                    Title = "Import a UAM theme",
                    AllowMultiple = false,
                    FileTypeFilter =
                    [
                        new FilePickerFileType("UAM theme")
                        {
                            Patterns = ["*.json"]
                        }
                    ]
                });

            if (files.Count == 0 ||
                files[0].TryGetLocalPath() is not { } path)
            {
                return;
            }

            var json = await File.ReadAllTextAsync(path);
            var theme = ThemeTransfer.Deserialize(json);

            LoadFrom(theme, asCopy: true);
            SetStatus(
                $"Imported \"{theme.Name}\" from {path}. Review the colours, " +
                "then save it as a new palette.",
                isError: false);
        }
        catch (Exception exception)
        {
            SetStatus($"Could not import the theme: {exception.Message}", isError: true);
        }
    }

    private bool TryBuildTheme(out UamTheme theme, out string error)
    {
        theme = _baseTheme;
        error = string.Empty;

        var name = NameBox.Text?.Trim() ?? string.Empty;

        if (name.Length == 0)
        {
            error = "Give the palette a name before saving it.";
            return false;
        }

        var draft = _baseTheme with
        {
            Id = _editingId,
            Name = name,
            Description = DarkBox.IsChecked == true
                ? "Custom dark palette"
                : "Custom light palette",
            IsDark = DarkBox.IsChecked == true,
            Material = GlassBox.IsChecked == true
                ? ThemeMaterial.LiquidGlass
                : ThemeMaterial.Flat,
            IsCustom = true,
            Accent = FldAccent.Value.Trim(),
            AccentHover = FldAccentHover.Value.Trim(),
            AccentSoft = FldAccentSoft.Value.Trim(),
            AccentText = FldAccentText.Value.Trim(),
            Background = FldBackground.Value.Trim(),
            Surface = FldSurface.Value.Trim(),
            Card = FldCard.Value.Trim(),
            CardHover = FldCardHover.Value.Trim(),
            Border = FldBorder.Value.Trim(),
            Divider = FldDivider.Value.Trim(),
            TableHeader = FldTableHeader.Value.Trim(),
            TextPrimary = FldTextPrimary.Value.Trim(),
            TextSecondary = FldTextSecondary.Value.Trim(),
            TextMuted = FldTextMuted.Value.Trim(),
            InputLabel = FldInputLabel.Value.Trim(),
            Success = FldSuccess.Value.Trim(),
            Warning = FldWarning.Value.Trim(),
            Danger = FldDanger.Value.Trim(),
            HeatmapNoData = FldHeatmapNoData.Value.Trim(),
            HeatmapInsufficient = FldHeatmapInsufficient.Value.Trim(),
            HeatmapCentered = FldHeatmapCentered.Value.Trim(),
            HeatmapOvershoot = FldHeatmapOvershoot.Value.Trim(),
            HeatmapUndershoot = FldHeatmapUndershoot.Value.Trim()
        };

        if (!draft.IsValid())
        {
            error = "Every field needs a hex colour such as #4F46E5.";
            return false;
        }

        theme = draft;
        return true;
    }

    private void UpdatePreview()
    {
        PreviewBackground.Background = Brush(FldBackground.Value);
        PreviewBackground.BorderBrush = Brush(FldBorder.Value);
        PreviewTitle.Foreground = Brush(FldTextPrimary.Value);
        PreviewBody.Foreground = Brush(FldTextPrimary.Value);
        PreviewMuted.Foreground = Brush(FldTextSecondary.Value);
        PreviewSuccessChip.Background = Brush(FldSuccess.Value);
        PreviewSuccess.Foreground = Brush(FldBackground.Value);

        UamTheme? draftTheme = null;

        if (TryBuildTheme(out var draft, out _))
        {
            draftTheme = draft;
            var issues = ThemeContrast.FindIssues(draft);
            ContrastText.Text = issues.Count == 0
                ? string.Empty
                : "Low contrast (still allowed): " + string.Join("; ", issues);
            ContrastText.IsVisible = issues.Count > 0;
        }
        else
        {
            ContrastText.Text = string.Empty;
            ContrastText.IsVisible = false;
        }

        // Preview the glass card only when the draft is a valid, readable
        // Liquid Glass palette. A low-contrast draft keeps the flat preview
        // so the editor never hides a readability problem behind a
        // translucent surface.
        var glassPreview = draftTheme is { Material: ThemeMaterial.LiquidGlass } &&
            !ContrastText.IsVisible;

        if (glassPreview)
        {
            PreviewCard.Background = new SolidColorBrush(
                GlassPalette.CardColor(draftTheme!));
            PreviewCard.BorderBrush = new SolidColorBrush(
                Color.Parse(GlassPalette.RimHex(draftTheme!)));
            PreviewAccent.Background = new SolidColorBrush(
                GlassPalette.WithAlpha(Color.Parse(FldAccent.Value), 0.92));
            PreviewAccent.BorderBrush = new SolidColorBrush(
                Color.Parse(GlassPalette.ActionBorderHex(draftTheme!)));
            PreviewAccent.BorderThickness = new Thickness(1);
        }
        else
        {
            PreviewCard.Background = Brush(FldCard.Value);
            PreviewCard.BorderBrush = Brush(FldBorder.Value);
            PreviewAccent.Background = Brush(FldAccent.Value);
            PreviewAccent.BorderBrush = null;
            PreviewAccent.BorderThickness = new Thickness(0);
        }

        PreviewAccentText.Foreground = Brush(FldAccentText.Value);
    }

    private void SetStatus(string? message, bool isError)
    {
        StatusText.Text = message ?? string.Empty;
        StatusText.IsVisible = !string.IsNullOrWhiteSpace(message);
        StatusText.Classes.Set("error", isError);
        StatusText.Classes.Set("success", !isError && message is not null);
    }

    private static IBrush? Brush(string value)
    {
        return Color.TryParse(value, out var color)
            ? new SolidColorBrush(color)
            : null;
    }
}
