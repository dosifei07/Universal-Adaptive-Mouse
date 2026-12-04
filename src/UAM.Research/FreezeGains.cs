using System.Security.Cryptography;
using System.Text;
using UAM.Application;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Research;

/// <summary>Which precondition refused a freeze. The name is the report.</summary>
public enum FreezeRefusal
{
    Usage,

    NoRegistrationMarker,

    ProtocolHashMismatch,

    /// <summary>A freeze is one-time: the output file already exists.</summary>
    OutputExists,

    /// <summary>A marker exists, so pilot rehearsal is unreachable.</summary>
    PilotNotAllowed,

    NoEligibleSessions
}

/// <summary>A refused freeze, naming the check that failed.</summary>
public sealed class FreezeGainsException(FreezeRefusal check, string message)
    : Exception(message)
{
    public FreezeRefusal Check { get; } = check;
}

public sealed record FreezeGainsOptions
{
    /// <summary><c>frozen</c> or <c>pilot</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>No default: a pilot must never read a study database by accident.</summary>
    public required string DatabasePath { get; init; }

    /// <summary>The marker to check, or null to discover the documented one.</summary>
    public string? MarkerPath { get; init; }

    /// <summary>Null writes the path the desktop app loads.</summary>
    public string? OutputPath { get; init; }
}

public sealed record FreezeGainsResult
{
    public required string Kind { get; init; }

    public required string OutputPath { get; init; }

    public required string GainsHash { get; init; }

    /// <summary>Lower-case SHA-256 of the marker file; frozen gains only.</summary>
    public string? RegistrationFileHash { get; init; }

    public required IReadOnlyList<string> SessionIds { get; init; }

    public int ObservationCount { get; init; }
}

/// <summary>
/// Protocol sections 13.1, 14.8 and 16.1: the freeze step that writes the
/// freezer's stored output to the paths the desktop app loads.
///
/// The command is a thin shell over the audited freezer and never fits gains
/// itself, so a CLI freeze and an in-app freeze are the same computation. It
/// refuses each missing precondition by name instead of failing inside the fit,
/// and it reads only the database it is given: <c>--db</c> has no default, so a
/// pilot freeze cannot silently pick up a study database.
/// </summary>
public static class FreezeGains
{
    public const string Command = "freeze-gains";

    public const string FrozenKind = "frozen";

    public const string PilotKind = "pilot";

    public static async Task<FreezeGainsResult> FreezeAsync(
        FreezeGainsOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var kind = options.Kind?.Trim().ToLowerInvariant();

        if (kind is not (FrozenKind or PilotKind))
        {
            throw new FreezeGainsException(
                FreezeRefusal.Usage,
                $"freeze-gains --kind must be '{FrozenKind}' or '{PilotKind}'.");
        }

        if (string.IsNullOrWhiteSpace(options.DatabasePath))
        {
            throw new FreezeGainsException(
                FreezeRefusal.Usage,
                "freeze-gains requires --db <path>; there is no default, so a " +
                "pilot can never read a study database by accident.");
        }

        if (!File.Exists(options.DatabasePath))
        {
            throw new FreezeGainsException(
                FreezeRefusal.Usage,
                $"database not found: {options.DatabasePath}");
        }

        var marker = LoadMarker(options.MarkerPath);
        var isFrozen = kind == FrozenKind;
        var relativePath = isFrozen
            ? LabGainFiles.FrozenRelativePath
            : LabGainFiles.PilotRelativePath;
        var outputPath = Path.GetFullPath(
            options.OutputPath ?? Path.Combine(RepositoryRoot(), relativePath));

        if (isFrozen)
        {
            RequireFrozenPreconditions(marker, options.MarkerPath, outputPath);
        }
        else
        {
            RequirePilotPreconditions(marker);
        }

        var observations = await LoadObservationsAsync(
            options.DatabasePath,
            cancellationToken);

        return isFrozen
            ? FreezeStudy(observations, marker!, outputPath)
            : FreezePilot(observations, outputPath);
    }

    /// <summary>
    /// The lines the command prints: gains hash, marker hash (frozen only), the
    /// session ids that entered the fit and the resolved output path.
    /// </summary>
    public static string Describe(FreezeGainsResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var text = new StringBuilder();

        text.AppendLine($"kind: {result.Kind}");
        text.AppendLine($"gains hash: {result.GainsHash}");

        if (result.RegistrationFileHash is not null)
        {
            text.AppendLine($"marker hash: {result.RegistrationFileHash}");
        }

        text.AppendLine(
            $"sessions ({result.SessionIds.Count}): " +
            string.Join(", ", result.SessionIds));
        text.AppendLine($"observations: {result.ObservationCount}");
        text.Append($"wrote: {result.OutputPath}");

        return text.ToString();
    }

    private static FreezeGainsResult FreezeStudy(
        IReadOnlyList<TrainingObservation> observations,
        StudyRegistration marker,
        string outputPath)
    {
        FrozenLabGains frozen;

        try
        {
            frozen = LabGainFreezer.Freeze(observations, marker);
        }
        catch (InvalidOperationException exception)
        {
            // The marker's study id and protocol hash are checked above, so the
            // freezer's remaining refusal is the eligible-session count.
            throw new FreezeGainsException(
                FreezeRefusal.NoEligibleSessions,
                exception.Message);
        }

        var path = LabGainFiles.SaveFrozen(frozen, outputPath);

        return new FreezeGainsResult
        {
            Kind = FrozenKind,
            OutputPath = path,
            GainsHash = frozen.GainsHash,
            RegistrationFileHash = frozen.Inputs.RegistrationFileHash,
            SessionIds = frozen.Inputs.SessionIds,
            ObservationCount = frozen.Inputs.ObservationCount
        };
    }

    private static FreezeGainsResult FreezePilot(
        IReadOnlyList<TrainingObservation> observations,
        string outputPath)
    {
        PilotLabGains pilot;

        try
        {
            pilot = LabGainFreezer.FreezePilot(observations);
        }
        catch (InvalidOperationException exception)
        {
            throw new FreezeGainsException(
                FreezeRefusal.NoEligibleSessions,
                exception.Message);
        }

        var path = LabGainFiles.SavePilot(pilot, outputPath);

        return new FreezeGainsResult
        {
            Kind = PilotKind,
            OutputPath = path,
            GainsHash = pilot.GainsHash,
            SessionIds = pilot.SessionIds,
            ObservationCount = pilot.ObservationCount
        };
    }

    private static void RequireFrozenPreconditions(
        StudyRegistration? marker,
        string? markerPath,
        string outputPath)
    {
        if (marker is null)
        {
            var expected = markerPath is null
                ? StudyRegistrationFile.DefaultRelativePath
                : Path.GetFullPath(markerPath);

            throw new FreezeGainsException(
                FreezeRefusal.NoRegistrationMarker,
                $"no registration marker: '{expected}' was not found, so " +
                "frozen gains cannot be computed. Register the protocol first; " +
                "pilot gains rehearse without a marker.");
        }

        var protocolPath = marker.ProtocolPath;

        if (!File.Exists(protocolPath))
        {
            throw new FreezeGainsException(
                FreezeRefusal.ProtocolHashMismatch,
                $"protocol hash mismatch: the registered protocol file is " +
                $"missing at '{protocolPath}'.");
        }

        var actual = Convert.ToHexStringLower(
            SHA256.HashData(File.ReadAllBytes(protocolPath)));

        if (!string.Equals(
                actual,
                marker.ProtocolSha256,
                StringComparison.Ordinal))
        {
            throw new FreezeGainsException(
                FreezeRefusal.ProtocolHashMismatch,
                $"protocol hash mismatch: '{protocolPath}' is sha256 {actual} " +
                $"but the marker records {marker.ProtocolSha256}. " +
                "Post-registration changes go through the amendment log.");
        }

        if (File.Exists(outputPath))
        {
            throw new FreezeGainsException(
                FreezeRefusal.OutputExists,
                $"output file already exists: '{outputPath}'. A freeze is " +
                "one-time: delete it only if it was never used, and record " +
                "why; re-freezing over study gains would hide the change.");
        }
    }

    private static void RequirePilotPreconditions(StudyRegistration? marker)
    {
        // Mirrors StudyGainGate.ForPilot: once a marker exists, experimental
        // sessions take the frozen hash check only, so pilot gains are moot.
        var decision = StudyGainGate.ForPilot(pilot: null, marker);

        if (decision.Check == StudyGainCheck.PilotNotAllowed)
        {
            throw new FreezeGainsException(
                FreezeRefusal.PilotNotAllowed,
                decision.Message);
        }
    }

    private static StudyRegistration? LoadMarker(string? markerPath)
    {
        var path = markerPath is null
            ? StudyRegistrationFile.FindDefaultPath()
            : Path.GetFullPath(markerPath);

        return path is null || !File.Exists(path)
            ? null
            : StudyRegistrationFile.Load(path);
    }

    private static async Task<IReadOnlyList<TrainingObservation>>
        LoadObservationsAsync(
            string databasePath,
            CancellationToken cancellationToken)
    {
        await using var store = new TrainingStore(databasePath);
        await store.InitializeAsync(cancellationToken);

        return await store.LoadObservationsAsync(
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// The repository root, so the default output is the path the desktop app
    /// discovers when it walks up from its own directory.
    /// </summary>
    private static string RepositoryRoot()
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
                if (File.Exists(
                        Path.Combine(directory.FullName, "UAM.slnx")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        return Directory.GetCurrentDirectory();
    }
}
