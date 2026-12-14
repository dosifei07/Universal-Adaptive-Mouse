using System;
using System.Text.Json;

namespace UAM.Desktop.Theming;

/// <summary>
/// Reads and writes the portable JSON form of a palette, so a theme can be
/// shared or kept as a backup. The envelope carries a format name and version
/// so a future import can reject files it does not understand.
/// </summary>
public static class ThemeTransfer
{
    public const string FormatName = "uam-theme";

    public const int CurrentVersion = 1;

    /// <summary>Largest theme file accepted on import.</summary>
    public const long MaxFileBytes = 64 * 1024;

    public static string Serialize(UamTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);

        var document = new Envelope
        {
            Format = FormatName,
            Version = CurrentVersion,
            Theme = theme with { IsCustom = true }
        };

        return JsonSerializer.Serialize(document, ThemeJson.Options);
    }

    /// <summary>
    /// Parses an exported palette. Throws <see cref="InvalidDataException"/>
    /// with a readable message when the text is not a valid UAM theme.
    /// </summary>
    public static UamTheme Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException("The theme file is empty.");
        }

        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxFileBytes)
        {
            throw new InvalidDataException(
                $"The theme file is larger than {MaxFileBytes:N0} bytes.");
        }

        Envelope? envelope;

        try
        {
            envelope = JsonSerializer.Deserialize<Envelope>(json, ThemeJson.Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The file is not a valid UAM theme: " + exception.Message,
                exception);
        }

        if (envelope is null ||
            !string.Equals(envelope.Format, FormatName, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The file is not a UAM theme export (missing format \"" +
                FormatName + "\").");
        }

        if (envelope.Version != CurrentVersion)
        {
            throw new InvalidDataException(
                $"Theme format version {envelope.Version} is not supported " +
                $"(this build reads version {CurrentVersion}).");
        }

        var theme = envelope.Theme
            ?? throw new InvalidDataException("The theme file has no palette.");

        if (string.IsNullOrWhiteSpace(theme.Name))
        {
            throw new InvalidDataException("The theme has no name.");
        }

        if (!theme.IsValid())
        {
            throw new InvalidDataException(
                "The theme contains a colour that is not a hex value.");
        }

        return theme with { IsCustom = true };
    }

    private sealed class Envelope
    {
        public string Format { get; set; } = string.Empty;

        public int Version { get; set; }

        public UamTheme? Theme { get; set; }
    }
}
