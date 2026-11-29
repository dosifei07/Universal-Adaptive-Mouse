using System.Security.Cryptography;
using System.Text.Json;
using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// The registration marker for the v0.4 study. It records the instant after
/// which calibration data may enter the frozen gains, plus the registration
/// commit and the marker file's hash for audit.
/// </summary>
public sealed record StudyRegistration
{
    // Only StudyRegistrationFile can create a registration, so a caller
    // cannot bypass the marker file with a hand-built boundary.
    internal StudyRegistration()
    {
    }

    public required string StudyId { get; init; }

    public required DateTime RegisteredAtUtc { get; init; }

    public string? RegistrationCommit { get; init; }

    /// <summary>Lower-case SHA-256 of the marker file.</summary>
    public required string FileHash { get; init; }

    public required string SourcePath { get; init; }
}

/// <summary>
/// Reads <c>docs/research/v0.4-registration.json</c>. The marker is mandatory
/// for freezing gains: without it there is no defensible boundary between
/// pre-registration pilot data and study data (protocol section 13.1).
/// </summary>
public static class StudyRegistrationFile
{
    public const string DefaultRelativePath =
        "docs/research/v0.4-registration.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static StudyRegistration Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var fullPath = Path.GetFullPath(path);

        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException(
                $"The v0.4 registration marker was not found at " +
                $"'{fullPath}'.",
                fullPath);
        }

        var bytes = File.ReadAllBytes(fullPath);

        var marker = JsonSerializer.Deserialize<MarkerDto>(bytes, Options)
            ?? throw new JsonException(
                "The v0.4 registration marker was empty.");

        if (!string.Equals(
                marker.StudyId,
                StudyIds.UamV04,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The registration marker is for study '{marker.StudyId}', " +
                $"not '{StudyIds.UamV04}'.");
        }

        if (marker.RegisteredAtUtc.Kind != DateTimeKind.Utc)
        {
            throw new JsonException(
                "The registration marker needs an explicit UTC " +
                "registeredAtUtc (for example 2026-12-01T00:00:00Z).");
        }

        return new StudyRegistration
        {
            StudyId = marker.StudyId!,
            RegisteredAtUtc = marker.RegisteredAtUtc,
            RegistrationCommit = marker.RegistrationCommit,
            FileHash = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            SourcePath = fullPath
        };
    }

    /// <summary>
    /// Loads the marker from the repository's <c>docs/research</c> directory.
    /// The app throws rather than freezing gains without a registration.
    /// </summary>
    public static StudyRegistration LoadDefault()
    {
        var path = FindDefaultPath();

        if (path is null)
        {
            throw new FileNotFoundException(
                $"Freezing Lab gains requires the registration marker " +
                $"'{DefaultRelativePath}'. Create it when the protocol is " +
                "registered; see the example in docs/research.");
        }

        return Load(path);
    }

    /// <summary>
    /// Walks up from the application and working directories looking for the
    /// documented marker. Returns null when it does not exist.
    /// </summary>
    public static string? FindDefaultPath()
    {
        var starts = new[]
        {
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory()
        };

        foreach (var start in starts)
        {
            var directory = new DirectoryInfo(start);

            while (directory is not null)
            {
                var candidate = Path.Combine(
                    directory.FullName,
                    DefaultRelativePath);

                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        return null;
    }

    private sealed record MarkerDto
    {
        public string? StudyId { get; init; }

        public DateTime RegisteredAtUtc { get; init; }

        public string? RegistrationCommit { get; init; }
    }
}
