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
}
