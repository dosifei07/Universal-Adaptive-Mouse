using System.Text.Json;
using System.Text.Json.Serialization;
using UAM.Core.Models;
using UAM.Core.Validation;

namespace UAM.Core.Serialization;

/// <summary>Thrown when a summary declares a schema this build cannot read.</summary>
public sealed class TransformationRunSummaryVersionException : Exception
{
    public TransformationRunSummaryVersionException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Reads and writes the private, versioned aggregate summary stored beside the
/// local database. The format intentionally has no raw movement fields.
/// </summary>
public static class TransformationRunSummaryJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    public static string Serialize(TransformationRunSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        TransformationRunSummaryValidator.Validate(summary);
        return JsonSerializer.Serialize(summary, Options);
    }

    public static TransformationRunSummary Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        var summary = JsonSerializer.Deserialize<TransformationRunSummary>(
                json,
                Options)
            ?? throw new JsonException(
                "The transformation run summary produced a null value.");

        ValidateVersion(summary);
        TransformationRunSummaryValidator.Validate(summary);
        return summary;
    }

    public static bool TryDeserialize(
        string json,
        out TransformationRunSummary? summary,
        out string? error)
    {
        try
        {
            summary = Deserialize(json);
            error = null;
            return true;
        }
        catch (Exception exception) when (
            exception is JsonException or
            TransformationRunSummaryVersionException or
            ArgumentException)
        {
            summary = null;
            error = exception.Message;
            return false;
        }
    }

    private static void ValidateVersion(TransformationRunSummary summary)
    {
        if (string.IsNullOrWhiteSpace(summary.SchemaVersion))
        {
            throw new JsonException(
                "The transformation run summary has no schema version.");
        }

        var parts = summary.SchemaVersion.Split('.');

        if (parts.Length < 2 ||
            !int.TryParse(parts[0], out var major) ||
            !int.TryParse(parts[1], out _))
        {
            throw new TransformationRunSummaryVersionException(
                $"Schema version '{summary.SchemaVersion}' is not a valid version.");
        }

        if (major > TransformationRunFormat.SupportedMajorVersion)
        {
            throw new TransformationRunSummaryVersionException(
                $"Schema version '{summary.SchemaVersion}' is newer than this " +
                $"build supports (major {TransformationRunFormat.SupportedMajorVersion}).");
        }

        if (major < 1)
        {
            throw new TransformationRunSummaryVersionException(
                $"Schema version '{summary.SchemaVersion}' is not supported.");
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = false
        };

        options.Converters.Add(
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));

        return options;
    }
}
