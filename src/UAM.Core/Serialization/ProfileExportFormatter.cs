using System.Globalization;
using System.Text;
using UAM.Core.Models;

namespace UAM.Core.Serialization;

/// <summary>The readable files a profile can be exported to.</summary>
public enum ProfileExportFormat
{
    Json,

    Toml,

    Ini
}

/// <summary>
/// Writes one approved profile as JSON, TOML or INI. JSON is the canonical
/// round-trip format; TOML and INI are for people and for a quick paste into
/// another tool. All three carry the same values, so a user can read the same
/// profile in the format their game's config file uses.
/// </summary>
public static class ProfileExportFormatter
{
    /// <summary>The direction names used by the TOML and INI output.</summary>
    public static IReadOnlyList<string> DirectionNames { get; } =
    [
        "right",
        "upperRight",
        "up",
        "upperLeft",
        "left",
        "lowerLeft",
        "down",
        "lowerRight"
    ];

    public static string FileExtension(ProfileExportFormat format) => format switch
    {
        ProfileExportFormat.Toml => ".toml",
        ProfileExportFormat.Ini => ".ini",
        _ => ".json"
    };

    /// <summary>Reads a format name from a flag or a picker.</summary>
    public static bool TryParse(string? text, out ProfileExportFormat format)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "json":
                format = ProfileExportFormat.Json;
                return true;
            case "toml":
                format = ProfileExportFormat.Toml;
                return true;
            case "ini":
                format = ProfileExportFormat.Ini;
                return true;
            default:
                format = ProfileExportFormat.Json;
                return false;
        }
    }

    public static string Serialize(GameProfile profile, ProfileExportFormat format)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return format switch
        {
            ProfileExportFormat.Toml => ToToml(profile),
            ProfileExportFormat.Ini => ToIni(profile),
            _ => ProfileJson.Serialize(profile)
        };
    }

    private static string ToToml(GameProfile profile)
    {
        var builder = new StringBuilder();

        builder.AppendLine($"# UAM profile for {profile.GameId}");
        builder.AppendLine(
            "# A gain of 1 means unchanged. Direction order: right, upper right, up,");
        builder.AppendLine(
            "# upper left, left, lower left, down, lower right.");
        builder.AppendLine($"gameId = \"{Escape(profile.GameId)}\"");
        builder.AppendLine($"baseSensitivity = {Number(profile.BaseSensitivity)}");
        builder.AppendLine($"dpi = {Number(profile.Dpi)}");
        builder.AppendLine(
            $"inGameSensitivity = {Number(profile.InGameSensitivity)}");
        builder.AppendLine(
            $"updatedAtUtc = \"{profile.UpdatedAtUtc:O}\"");
        builder.AppendLine();
        builder.AppendLine("[directionalGains]");

        foreach (var pair in DirectionalPairs(profile))
        {
            builder.AppendLine(
                $"{pair.Name} = {Number(pair.Gain)}");
        }

        builder.AppendLine();
        builder.AppendLine("[speedGains]");

        foreach (var pair in SpeedPairs(profile))
        {
            builder.AppendLine(
                $"{pair.Name} = {Number(pair.Gain)}");
        }

        return builder.ToString();
    }

    private static string ToIni(GameProfile profile)
    {
        var builder = new StringBuilder();

        builder.AppendLine($"; UAM profile for {profile.GameId}");
        builder.AppendLine(
            "; A gain of 1 means unchanged. Direction order: right, upper right, up,");
        builder.AppendLine(
            "; upper left, left, lower left, down, lower right.");
        builder.AppendLine("[profile]");
        builder.AppendLine($"gameId={profile.GameId}");
        builder.AppendLine($"baseSensitivity={Number(profile.BaseSensitivity)}");
        builder.AppendLine($"dpi={Number(profile.Dpi)}");
        builder.AppendLine(
            $"inGameSensitivity={Number(profile.InGameSensitivity)}");
        builder.AppendLine($"updatedAtUtc={profile.UpdatedAtUtc:O}");
        builder.AppendLine();
        builder.AppendLine("[directionalGains]");

        foreach (var pair in DirectionalPairs(profile))
        {
            builder.AppendLine($"{pair.Name}={Number(pair.Gain)}");
        }

        builder.AppendLine();
        builder.AppendLine("[speedGains]");

        foreach (var pair in SpeedPairs(profile))
        {
            builder.AppendLine($"{pair.Name}={Number(pair.Gain)}");
        }

        return builder.ToString();
    }

    private static IEnumerable<(string Name, double Gain)> DirectionalPairs(
        GameProfile profile)
    {
        foreach (var sector in Enumerable.Range(0, DirectionNames.Count))
        {
            profile.DirectionalGains.TryGetValue(sector, out var gain);

            yield return (
                DirectionNames[sector],
                gain == 0 ? 1.0 : gain);
        }
    }

    private static IEnumerable<(string Name, double Gain)> SpeedPairs(
        GameProfile profile)
    {
        foreach (var band in Enum.GetValues<SpeedBand>().OrderBy(x => (int)x))
        {
            profile.SpeedGains.TryGetValue(band, out var gain);

            yield return (
                band.ToString().ToLowerInvariant(),
                gain == 0 ? 1.0 : gain);
        }
    }

    private static string Number(double value)
    {
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static string Escape(string value)
    {
        return value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
    }
}
