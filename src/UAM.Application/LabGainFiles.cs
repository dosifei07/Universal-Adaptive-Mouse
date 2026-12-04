using System.Text.Json;
using UAM.Core.Models;
using UAM.Core.Serialization;

namespace UAM.Application;

/// <summary>
/// The freezer's stored output: the gains the v0.4 conditions use, plus the
/// registration marker they were computed under. A study freeze and a pilot
/// freeze never share a file slot: the kind recorded in the file must match the
/// loader, so pilot gains cannot be loaded as frozen study gains.
///
/// The files are the only input the desktop app reads for Lab gains; the app
/// loads them at composition and refuses an experimental session when the
/// recorded marker hash no longer matches the marker on disk.
/// </summary>
public static class LabGainFiles
{
    public const string FrozenRelativePath =
        "docs/research/v0.4-frozen-gains.json";

    public const string PilotRelativePath =
        "docs/research/v0.4-pilot-gains.json";

    public const string FrozenKind = "frozen";

    public const string PilotKind = "pilot";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    /// <summary>Writes the frozen study gains and returns the full path.</summary>
    public static string SaveFrozen(FrozenLabGains frozen, string path)
    {
        ArgumentNullException.ThrowIfNull(frozen);

        return Write(
            new GainsFileDto
            {
                Kind = FrozenKind,
                StudyId = frozen.Inputs.StudyId,
                Gains = ToElement(frozen.Gains),
                GainsHash = frozen.GainsHash,
                RegistrationFileHash = frozen.Inputs.RegistrationFileHash,
                SessionCount = frozen.Inputs.SessionCount,
                SessionIds = frozen.Inputs.SessionIds,
                ObservationCount = frozen.Inputs.ObservationCount
            },
            path);
    }

    /// <summary>Writes the unfrozen pilot gains and returns the full path.</summary>
    public static string SavePilot(PilotLabGains pilot, string path)
    {
        ArgumentNullException.ThrowIfNull(pilot);

        return Write(
            new GainsFileDto
            {
                Kind = PilotKind,
                StudyId = StudyIds.UamV04,
                Gains = ToElement(pilot.Gains),
                GainsHash = pilot.GainsHash,
                RegistrationFileHash = null,
                SessionCount = pilot.SessionIds.Count,
                SessionIds = pilot.SessionIds,
                ObservationCount = pilot.ObservationCount
            },
            path);
    }

    /// <summary>The frozen output, or null when no file exists at the path.</summary>
    public static FrozenLabGains? TryLoadFrozen(string? path)
    {
        var dto = Read(path);

        if (dto is null)
        {
            return null;
        }

        RequireKind(dto, FrozenKind, path!);
        var gains = ReadGains(dto, path!);

        return new FrozenLabGains
        {
            Gains = gains,
            GainsHash = RequireHash(dto, gains, path!),
            Inputs = new LabGainFreezeInputs
            {
                StudyId = dto.StudyId ?? StudyIds.UamV04,
                SessionCount = dto.SessionCount,
                SessionIds = dto.SessionIds ?? [],
                ObservationCount = dto.ObservationCount,
                RegistrationFileHash = dto.RegistrationFileHash,
                ProtocolHashVerified =
                    !string.IsNullOrWhiteSpace(dto.RegistrationFileHash)
            }
        };
    }

    /// <summary>The pilot output, or null when no file exists at the path.</summary>
    public static PilotLabGains? TryLoadPilot(string? path)
    {
        var dto = Read(path);

        if (dto is null)
        {
            return null;
        }

        RequireKind(dto, PilotKind, path!);
        var gains = ReadGains(dto, path!);

        RequireHash(dto, gains, path!);

        return new PilotLabGains
        {
            Gains = gains,
            SessionIds = dto.SessionIds ?? [],
            ObservationCount = dto.ObservationCount
        };
    }

    public static FrozenLabGains? TryLoadFrozenDefault()
    {
        return TryLoadFrozen(FindDefaultPath(FrozenRelativePath));
    }

    public static PilotLabGains? TryLoadPilotDefault()
    {
        return TryLoadPilot(FindDefaultPath(PilotRelativePath));
    }

    /// <summary>
    /// Walks up from the application and working directories looking for the
    /// documented file. Returns null when it does not exist.
    /// </summary>
    public static string? FindDefaultPath(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);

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
                    relativePath);

                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        return null;
    }

    private static string Write(GainsFileDto dto, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(
            fullPath,
            JsonSerializer.Serialize(dto, Options) + Environment.NewLine);

        return fullPath;
    }

    private static GainsFileDto? Read(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(path);

        if (!File.Exists(fullPath))
        {
            return null;
        }

        return JsonSerializer.Deserialize<GainsFileDto>(
                   File.ReadAllBytes(fullPath),
                   Options)
               ?? throw new InvalidOperationException(
                   $"The gain file '{fullPath}' was empty.");
    }

    private static void RequireKind(
        GainsFileDto dto,
        string expected,
        string path)
    {
        if (!string.Equals(dto.Kind, expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"'{path}' stores '{dto.Kind}' gains, not '{expected}' gains. " +
                "Pilot and study gains must never be interchanged.");
        }
    }

    private static LabGainSet ReadGains(GainsFileDto dto, string path)
    {
        if (dto.Gains.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException(
                $"The gain file '{path}' records no gain values.");
        }

        return LabGainSetJson.Deserialize(dto.Gains.GetRawText());
    }

    private static string RequireHash(
        GainsFileDto dto,
        LabGainSet gains,
        string path)
    {
        var actual = gains.ComputeHash();

        if (!string.Equals(actual, dto.GainsHash, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The gain file '{path}' does not match its recorded gains " +
                "hash, so it was edited or corrupted. Re-freeze the gains.");
        }

        return actual;
    }

    private static JsonElement ToElement(LabGainSet gains)
    {
        using var document = JsonDocument.Parse(
            LabGainSetJson.Serialize(gains));

        return document.RootElement.Clone();
    }

    private sealed record GainsFileDto
    {
        public string? Kind { get; init; }

        public string? StudyId { get; init; }

        public JsonElement Gains { get; init; }

        public string? GainsHash { get; init; }

        /// <summary>
        /// Lower-case SHA-256 of the registration marker the gains were frozen
        /// under. Absent for pilot gains, which is what keeps them out of the
        /// study check.
        /// </summary>
        public string? RegistrationFileHash { get; init; }

        public int SessionCount { get; init; }

        public IReadOnlyList<string>? SessionIds { get; init; }

        public int ObservationCount { get; init; }
    }
}
