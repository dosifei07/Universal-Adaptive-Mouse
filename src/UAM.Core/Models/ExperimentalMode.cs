namespace UAM.Core.Models;

/// <summary>
/// The user's explicit opt-in to UAM's experimental features. Experimental
/// mode is deliberately separate from provider terms, participant consent and
/// provider authorization: it does not change any of those records. It only
/// states that the local user has read the warning and chooses to use features
/// that are not part of the stable product surface.
/// </summary>
public sealed record ExperimentalModeSettings
{
    /// <summary>The current settings schema version.</summary>
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>True when the user has switched experimental mode on.</summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// True only when the user explicitly acknowledged the Aimlabs warning.
    /// This is intentionally a separate flag from <see cref="Enabled"/> so a
    /// future experimental feature cannot silently gain Aimlabs access.
    /// </summary>
    public bool AimlabsTermsAcknowledged { get; init; }

    /// <summary>When the acknowledgement was recorded; null before any opt-in.</summary>
    public DateTime? AcknowledgedAtUtc { get; init; }

    /// <summary>The exact warning text the user accepted, for the local record.</summary>
    public string? Acknowledgement { get; init; }

    public static ExperimentalModeSettings Disabled { get; } = new();

    /// <summary>
    /// True only when experimental mode is on and the user acknowledged the
    /// Aimlabs warning. This is never implied by another provider's state.
    /// </summary>
    public bool AllowsAimlabsImport =>
        Enabled && AimlabsTermsAcknowledged;

    /// <summary>
    /// Validates the settings record. A settings file that enables a flag
    /// without its acknowledgement is rejected rather than repaired, so a
    /// hand-edited file cannot silently grant access.
    /// </summary>
    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"Unsupported experimental settings schema version " +
                $"{SchemaVersion}; expected {CurrentSchemaVersion}.");
        }

        if (AimlabsTermsAcknowledged &&
            (AcknowledgedAtUtc is null ||
             string.IsNullOrWhiteSpace(Acknowledgement)))
        {
            throw new InvalidOperationException(
                "Aimlabs access can only be acknowledged with a timestamp and " +
                "the accepted warning text.");
        }

        if (AimlabsTermsAcknowledged && !Enabled)
        {
            throw new InvalidOperationException(
                "Aimlabs acknowledgement requires experimental mode to be " +
                "enabled.");
        }

        if (AcknowledgedAtUtc is { Kind: DateTimeKind.Unspecified })
        {
            throw new InvalidOperationException(
                "The experimental-mode acknowledgement timestamp must be " +
                "explicit UTC or local time.");
        }
    }
}
