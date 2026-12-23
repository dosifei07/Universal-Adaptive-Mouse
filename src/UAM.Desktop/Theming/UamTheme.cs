using Avalonia.Media;

namespace UAM.Desktop.Theming;

/// <summary>
/// A complete colour palette for the application chrome. Every value is a
/// hex colour; <see cref="ThemeService"/> turns them into the brushes the
/// views bind through <c>DynamicResource</c>, so switching a theme repaints
/// the whole app without recreating pages.
///
/// A theme is presentation only: it never affects analysis, estimates or any
/// stored value.
/// </summary>
public sealed record UamTheme
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string Description { get; init; }

    /// <summary>True for dark palettes; selects the Fluent dark variant.</summary>
    public required bool IsDark { get; init; }

    /// <summary>
    /// Surface material. Older theme files without this field load as
    /// <see cref="ThemeMaterial.Flat"/>.
    /// </summary>
    public ThemeMaterial Material { get; init; } = ThemeMaterial.Flat;

    /// <summary>
    /// True for a palette the user saved. Built-in themes stay read-only; a
    /// custom theme can be overwritten or deleted from the editor.
    /// </summary>
    public bool IsCustom { get; init; }

    /// <summary>Primary call-to-action colour.</summary>
    public required string Accent { get; init; }

    public required string AccentHover { get; init; }

    /// <summary>Low-saturation accent used for selected rows and soft chips.</summary>
    public required string AccentSoft { get; init; }

    /// <summary>Text drawn on top of <see cref="Accent"/>.</summary>
    public required string AccentText { get; init; }

    public required string Background { get; init; }

    /// <summary>Sidebar and header surfaces.</summary>
    public required string Surface { get; init; }

    public required string Card { get; init; }

    public required string CardHover { get; init; }

    public required string Border { get; init; }

    public required string Divider { get; init; }

    public required string TableHeader { get; init; }

    public required string TextPrimary { get; init; }

    public required string TextSecondary { get; init; }

    public required string TextMuted { get; init; }

    /// <summary>
    /// Colour of the labels that sit next to inputs and colour fields. Kept
    /// separate from the general muted text so a user can make form labels
    /// stand out without changing every caption in the app. Older custom
    /// palettes that predate this token fall back to <see cref="TextMuted"/>.
    /// </summary>
    public string InputLabel { get; init; } = string.Empty;

    public required string Success { get; init; }

    public required string SuccessSoft { get; init; }

    public required string Warning { get; init; }

    public required string WarningSoft { get; init; }

    public required string Danger { get; init; }

    public required string DangerSoft { get; init; }

    public required string HeatmapNoData { get; init; }

    public required string HeatmapInsufficient { get; init; }

    public required string HeatmapCentered { get; init; }

    public required string HeatmapOvershoot { get; init; }

    public required string HeatmapUndershoot { get; init; }

    /// <summary>
    /// True when every token parses as a colour. A theme is applied and stored
    /// only when this holds, so a typo in the editor cannot paint the app with
    /// an unreadable palette.
    /// </summary>
    public bool IsValid()
    {
        foreach (var value in EnumerateColors())
        {
            if (string.IsNullOrWhiteSpace(value) || !Color.TryParse(value, out _))
            {
                return false;
            }
        }

        return true;
    }

    private IEnumerable<string> EnumerateColors()
    {
        yield return Accent;
        yield return AccentHover;
        yield return AccentSoft;
        yield return AccentText;
        yield return Background;
        yield return Surface;
        yield return Card;
        yield return CardHover;
        yield return Border;
        yield return Divider;
        yield return TableHeader;
        yield return TextPrimary;
        yield return TextSecondary;
        yield return TextMuted;
        if (!string.IsNullOrWhiteSpace(InputLabel))
        {
            yield return InputLabel;
        }

        yield return Success;
        yield return SuccessSoft;
        yield return Warning;
        yield return WarningSoft;
        yield return Danger;
        yield return DangerSoft;
        yield return HeatmapNoData;
        yield return HeatmapInsufficient;
        yield return HeatmapCentered;
        yield return HeatmapOvershoot;
        yield return HeatmapUndershoot;
    }
}
