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

    /// <summary>SHA-256 of the registered protocol file (section 16.1).</summary>
    public required string ProtocolSha256 { get; init; }

    public required string ThresholdsSha256 { get; init; }

    public required string AnalysisScriptSha256 { get; init; }

    public required string AnalysisConfigSha256 { get; init; }

    /// <summary>Fixture path as written in the marker to its SHA-256.</summary>
    public required IReadOnlyDictionary<string, string> FixturesSha256 { get; init; }

    /// <summary>The protocol file the marker binds, beside the marker itself.</summary>
    public string ProtocolPath => Path.Combine(
        Path.GetDirectoryName(SourcePath) ?? ".",
        StudyRegistrationFile.ProtocolFileName);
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

    public const string ProtocolFileName = "v0.4-protocol.md";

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

        if (marker.RegisteredAtUtc > DateTime.UtcNow)
        {
            throw new JsonException(
                $"The registration marker's registeredAtUtc " +
                $"({marker.RegisteredAtUtc:O}) is in the future. A future " +
                "boundary would silently exclude all calibration data as " +
                "pre-registration.");
        }

        var fixtures = marker.FixturesSha256
            ?? throw new JsonException(
                "The registration marker needs sha256 hashes for the " +
                "analysis fixtures.");

        if (fixtures.Count == 0)
        {
            throw new JsonException(
                "The registration marker must hash at least one fixture.");
        }

        var normalizedFixtures = new Dictionary<string, string>(
            StringComparer.Ordinal);

        foreach (var pair in fixtures)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
            {
                throw new JsonException(
                    "The registration marker has an unnamed fixture.");
            }

            normalizedFixtures[pair.Key] =
                RequireHash(pair.Value, $"fixture '{pair.Key}'");
        }

        return new StudyRegistration
        {
            StudyId = marker.StudyId!,
            RegisteredAtUtc = marker.RegisteredAtUtc,
            RegistrationCommit = marker.RegistrationCommit,
            FileHash = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            SourcePath = fullPath,
            ProtocolSha256 = RequireHash(
                marker.ProtocolSha256, "protocolSha256"),
            ThresholdsSha256 = RequireHash(
                marker.ThresholdsSha256, "thresholdsSha256"),
            AnalysisScriptSha256 = RequireHash(
                marker.AnalysisScriptSha256, "analysisScriptSha256"),
            AnalysisConfigSha256 = RequireHash(
                marker.AnalysisConfigSha256, "analysisConfigSha256"),
            FixturesSha256 = normalizedFixtures
        };
    }

    private static string RequireHash(string? value, string field)
    {
        if (value is null ||
            value.Length != 64 ||
            !value.All(Uri.IsHexDigit))
        {
            throw new JsonException(
                $"The registration marker needs a 64-character SHA-256 " +
                $"for {field}.");
        }

        return value.ToLowerInvariant();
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
    /// Loads the default marker, or returns null when none exists. The study
    /// panel needs the difference between "not registered yet" (which admits
    /// pilot rehearsal) and a marker that exists but cannot be read.
    /// </summary>
    public static StudyRegistration? TryLoadDefault()
    {
        var path = FindDefaultPath();
        return path is null ? null : Load(path);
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

        public string? ProtocolSha256 { get; init; }

        public string? ThresholdsSha256 { get; init; }

        public string? AnalysisScriptSha256 { get; init; }

        public string? AnalysisConfigSha256 { get; init; }

        public Dictionary<string, string>? FixturesSha256 { get; init; }
    }
}
