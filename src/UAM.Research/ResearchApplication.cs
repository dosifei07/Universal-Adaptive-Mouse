using System.Globalization;
using System.Text.Json;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;
using UAM.Research.Aimlabs;

namespace UAM.Research;

public sealed record BlockExportResult
{
    /// <summary>Absolute paths of the written canonical documents.</summary>
    public required IReadOnlyList<string> Files { get; init; }

    public int ObservationCount { get; init; }

    /// <summary>Absolute path of the per-block metrics CSV.</summary>
    public string? MetricsFile { get; init; }

    /// <summary>Absolute path of the excluded-attempt CSV.</summary>
    public required string ExclusionsFile { get; init; }
}

/// <summary>
/// Command line for offline v0.4 research. This executable is not part of the
/// shipped product: no production assembly references it, and it may only use
/// the domain, analytics and data layers (see ResearchArchitectureTests).
///
/// <c>export-blocks</c> writes one canonical document per stored block so the
/// analysis can run from raw storage without a UI or hand-edited files.
/// </summary>
public static class ResearchApplication
{
    public const string ExportBlocksCommand = "export-blocks";

    public const string ValidateCaptureCommand = "validate-capture";

    public const string AimlabsReplayCommand = "aimlabs-replay";

    /// <summary>
    /// Capture method recorded on exported blocks. The rows originate from
    /// stored data; this label keeps a re-import from claiming a live capture.
    /// </summary>
    public const string ExportCaptureMethod = "research-export";

    /// <summary>
    /// The same per-user default as the desktop app, with the legacy
    /// working-directory fallback. An explicit --db always wins.
    /// </summary>
    private static string DefaultDatabasePath =>
        UamDataPaths.ForCurrentUser().DatabasePath;

    private static readonly HashSet<string> ExportFlags = ["help"];

    private static readonly HashSet<string> ExportValues = ["db", "out"];

    private static readonly HashSet<string> FreezeFlags = ["help"];

    private static readonly HashSet<string> FreezeValues =
        ["kind", "db", "out", "marker"];

    private static readonly HashSet<string> ValidateFlags =
        ["help", "allow-unverified"];

    private static readonly HashSet<string> ValidateValues =
    [
        "nominal-hz",
        "document",
        "timestamps",
        "thresholds",
        "latency-ms",
        "latency-method",
        "marker",
        "out"
    ];

    private static readonly HashSet<string> AimlabsFlags =
        ["help", "no-track-fit"];

    private static readonly HashSet<string> AimlabsValues =
    [
        "metadata",
        "report",
        "document",
        "session",
        "scenario",
        "start-utc",
        "pixels-per-degree"
    ];

    public static async Task<int> RunAsync(
        string[] args,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        if (args[0] is "--help" or "-h" or "help")
        {
            PrintUsage();
            return 0;
        }

        if (args[0].Equals(FreezeGains.Command, StringComparison.OrdinalIgnoreCase))
        {
            return await RunFreezeAsync(
                args.Skip(1),
                cancellationToken);
        }

        if (args[0].Equals(
                ValidateCaptureCommand,
                StringComparison.OrdinalIgnoreCase))
        {
            Dictionary<string, string?> validateOptions;

            try
            {
                validateOptions = ParseOptions(
                    args.Skip(1),
                    ValidateFlags,
                    ValidateValues);
            }
            catch (ResearchUsageException exception)
            {
                Console.Error.WriteLine($"error: {exception.Message}");
                return 1;
            }

            if (validateOptions.ContainsKey("help"))
            {
                PrintUsage();
                return 0;
            }

            try
            {
                return await RunValidateAsync(
                    validateOptions,
                    cancellationToken);
            }
            catch (Exception exception) when (
                exception is IOException or JsonException or
                ArgumentException or InvalidOperationException or
                ResearchUsageException)
            {
                Console.Error.WriteLine($"error: {exception.Message}");
                return 1;
            }
        }

        if (args[0].Equals(
                AimlabsReplayCommand,
                StringComparison.OrdinalIgnoreCase))
        {
            return await RunAimlabsAsync(
                args.Skip(1).ToArray(),
                cancellationToken);
        }

        if (!args[0].Equals(ExportBlocksCommand, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"error: unknown command: {args[0]}");
            PrintUsage();
            return 1;
        }

        Dictionary<string, string?> options;

        try
        {
            options = ParseOptions(args.Skip(1), ExportFlags, ExportValues);
        }
        catch (ResearchUsageException exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        var databasePath = options.GetValueOrDefault("db")
            ?? DefaultDatabasePath;
        var outputDirectory = options.GetValueOrDefault("out");

        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            Console.Error.WriteLine(
                "error: export-blocks requires --out <directory>.");
            return 1;
        }

        if (!File.Exists(databasePath))
        {
            Console.Error.WriteLine(
                $"error: database not found: {databasePath}");
            return 1;
        }

        var result = await ExportBlocksAsync(
            databasePath,
            outputDirectory,
            cancellationToken);

        Console.WriteLine(
            $"Exported {result.Files.Count} block(s) " +
            $"({result.ObservationCount} observation(s)) to " +
            $"{Path.GetFullPath(outputDirectory)}.");

        return 0;
    }

    /// <summary>
    /// Writes the freezer's stored output through the audited freezer. The
    /// command refuses a broken precondition by name and exits non-zero, so a
    /// freeze can never quietly write gains the study gate would reject.
    /// </summary>
    private static async Task<int> RunFreezeAsync(
        IEnumerable<string> args,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string?> options;

        try
        {
            options = ParseOptions(args, FreezeFlags, FreezeValues);
        }
        catch (ResearchUsageException exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        try
        {
            var result = await FreezeGains.FreezeAsync(
                new FreezeGainsOptions
                {
                    Kind = options.GetValueOrDefault("kind") ?? string.Empty,
                    DatabasePath = options.GetValueOrDefault("db")
                        ?? string.Empty,
                    MarkerPath = options.GetValueOrDefault("marker"),
                    OutputPath = options.GetValueOrDefault("out")
                },
                cancellationToken);

            Console.WriteLine(FreezeGains.Describe(result));

            return 0;
        }
        catch (Exception exception) when (
            exception is FreezeGainsException or IOException or JsonException
                or ArgumentException or InvalidOperationException)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
    }

    /// <summary>
    /// Writes one canonical document per stored block. Grouping is stable and
    /// file names are derived from the block key, so exporting twice produces
    /// the same files with the same content.
    private static async Task<int> RunValidateAsync(
        Dictionary<string, string?> options,
        CancellationToken cancellationToken)
    {
        if (!options.TryGetValue("nominal-hz", out var nominalValue) ||
            !double.TryParse(
                nominalValue,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var nominalHz) ||
            nominalHz <= 0)
        {
            throw new ResearchUsageException(
                "validate-capture requires --nominal-hz <rate>.");
        }

        var documentPath = options.GetValueOrDefault("document");
        var timestampsPath = options.GetValueOrDefault("timestamps");

        if ((documentPath is null) == (timestampsPath is null))
        {
            throw new ResearchUsageException(
                "validate-capture needs exactly one of --document or " +
                "--timestamps.");
        }

        CaptureLatencyMeasurement? latency = null;

        if (options.TryGetValue("latency-ms", out var latencyValue))
        {
            if (!double.TryParse(
                    latencyValue,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var latencyMs) ||
                latencyMs < 0)
            {
                throw new ResearchUsageException(
                    "--latency-ms must be a non-negative number.");
            }

            var method = options.GetValueOrDefault("latency-method");

            if (string.IsNullOrWhiteSpace(method))
            {
                throw new ResearchUsageException(
                    "--latency-ms requires --latency-method.");
            }

            latency = new CaptureLatencyMeasurement
            {
                Milliseconds = latencyMs,
                Method = method
            };
        }
        else if (options.ContainsKey("latency-method"))
        {
            throw new ResearchUsageException(
                "--latency-method requires --latency-ms.");
        }

        CaptureValidationSample sample;

        if (documentPath is not null)
        {
            var json = await File.ReadAllTextAsync(
                documentPath,
                cancellationToken);

            sample = CaptureValidation.FromLabDocument(
                json,
                nominalHz,
                latency);
        }
        else
        {
            var lines = await File.ReadAllLinesAsync(
                timestampsPath!,
                cancellationToken);

            var timestamps = lines
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => double.Parse(
                    x.Trim(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture))
                .ToList();

            sample = CaptureValidation.FromEventTimestamps(
                timestamps,
                nominalHz,
                latency: latency);
        }

        var thresholdsPath = options.GetValueOrDefault("thresholds");
        var thresholds = thresholdsPath is null
            ? null
            : CaptureValidation.LoadThresholds(thresholdsPath);

        var markerOption = options.GetValueOrDefault("marker");
        var registrationMarker = markerOption is null
            ? FindRegistrationMarker()
            : Path.GetFullPath(markerOption);

        // An explicit marker path that does not exist means "no marker", the
        // same as a failed automatic discovery.
        if (registrationMarker is not null &&
            !File.Exists(registrationMarker))
        {
            registrationMarker = null;
        }

        var verification = "UNVERIFIED";

        if (registrationMarker is null &&
            !options.ContainsKey("allow-unverified"))
        {
            throw new ResearchUsageException(
                "No registration marker found. Pass --allow-unverified to " +
                "validate unregistered or synthetic capture data.");
        }

        if (thresholds is not null && registrationMarker is not null)
        {
            var expected = ReadThresholdsHash(registrationMarker);

            if (!string.Equals(
                    expected,
                    thresholds.FileHash,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new ResearchUsageException(
                    $"Thresholds file '{thresholds.SourcePath}' does not " +
                    $"match the registration marker '{registrationMarker}' " +
                    $"(sha256 {thresholds.FileHash} != {expected}).");
            }

            verification = "verified";
        }

        var report = CaptureValidation.Evaluate(sample, thresholds) with
        {
            Verification = verification,
            VerificationMarkerPath = registrationMarker
        };

        PrintValidation(report);

        if (options.GetValueOrDefault("out") is { } outputPath)
        {
            var fullPath = Path.GetFullPath(outputPath);
            var directory = Path.GetDirectoryName(fullPath);

            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(
                fullPath,
                JsonSerializer.Serialize(
                    report,
                    new JsonSerializerOptions
                    {
                        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                        WriteIndented = true
                    }),
                cancellationToken);
        }

        return report.Passed ? 0 : 2;
    }

    /// <summary>
    /// Decodes an Aimlabs replay into a structural report and, optionally, a
    /// canonical training document. The command never imports the result: the
    /// provider registry still records Aimlabs as research/permission-requested,
    /// so the terms gate remains in charge of whether replay data may be stored.
    /// </summary>
    private static async Task<int> RunAimlabsAsync(
        IReadOnlyList<string> args,
        CancellationToken cancellationToken)
    {
        if (args.Count == 0 || args[0] is "--help" or "-h" or "help")
        {
            PrintUsage();
            return args.Count == 0 ? 1 : 0;
        }

        var replayPath = args[0];

        if (replayPath.StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine(
                $"error: {AimlabsReplayCommand} requires a replay file.");
            return 1;
        }

        Dictionary<string, string?> options;

        try
        {
            options = ParseOptions(
                args.Skip(1),
                AimlabsFlags,
                AimlabsValues);
        }
        catch (ResearchUsageException exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        try
        {
            if (!File.Exists(replayPath))
            {
                throw new ResearchUsageException(
                    $"replay file not found: {replayPath}");
            }

            var metadata = options.GetValueOrDefault("metadata") is { } metadataPath
                ? AimlabsSessionMetadata.FromJson(
                    await File.ReadAllTextAsync(metadataPath, cancellationToken))
                : null;

            var report = AimlabsReplayDecoder.ReadFile(
                replayPath,
                metadata,
                new AimlabsReplayDecodeOptions
                {
                    RunTrackFit = !options.ContainsKey("no-track-fit")
                });

            PrintAimlabsSummary(report);

            if (options.GetValueOrDefault("report") is { } reportPath)
            {
                await WriteJsonAsync(
                    reportPath,
                    JsonSerializer.Serialize(
                        report,
                        AimlabsJsonOptions),
                    cancellationToken);

                Console.WriteLine(
                    $"Structural report: {Path.GetFullPath(reportPath)}");
            }

            if (options.GetValueOrDefault("document") is { } documentPath)
            {
                var startUtc = ParseStartUtc(options.GetValueOrDefault("start-utc"));
                var pixelsPerDegree = ParsePositiveDouble(
                    options.GetValueOrDefault("pixels-per-degree"),
                    1.0,
                    "--pixels-per-degree");

                var document = AimlabsReplayConverter.ToResearchDocument(
                    report,
                    new AimlabsReplayConversionOptions
                    {
                        SessionId = options.GetValueOrDefault("session"),
                        ScenarioId = options.GetValueOrDefault("scenario"),
                        StartUtc = startUtc,
                        PixelsPerDegree = pixelsPerDegree
                    });

                await WriteJsonAsync(
                    documentPath,
                    JsonSerializer.Serialize(document, AimlabsJsonOptions),
                    cancellationToken);

                Console.WriteLine(
                    $"Research document: {Path.GetFullPath(documentPath)} " +
                    $"({document.Observations.Count} observation(s))");
                Console.WriteLine(
                    "Not imported: Aimlabs terms remain PermissionRequested.");
            }

            return 0;
        }
        catch (Exception exception) when (
            exception is IOException or JsonException or ArgumentException or
            InvalidOperationException or ResearchUsageException)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
    }

    private static readonly JsonSerializerOptions AimlabsJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters =
        {
            new System.Text.Json.Serialization.JsonStringEnumConverter(
                JsonNamingPolicy.CamelCase)
        }
    };

    private static void PrintAimlabsSummary(AimlabsReplayReport report)
    {
        Console.WriteLine();
        Console.WriteLine("=== AIMLABS REPLAY ===");
        Console.WriteLine(
            $"File:            {report.FilePath} ({report.FileSize} bytes)");
        Console.WriteLine($"Packed arrays:   {report.ArrayCount}");
        Console.WriteLine($"Time/value pairs:{report.Series.Count}");

        if (report.Camera is { } camera)
        {
            Console.WriteLine(
                $"Camera:          offset {camera.TimeOffset}, " +
                $"{camera.Count} samples, " +
                $"{camera.StartSeconds:F2}-{camera.EndSeconds:F2} s");
        }
        else
        {
            Console.WriteLine("Camera:          not found");
        }

        if (report.CameraSelection is { } selection)
        {
            Console.WriteLine($"Camera basis:    {selection.Reason}");

            foreach (var candidate in selection.Candidates
                         .Where(x => !x.Selected)
                         .Take(3))
            {
                Console.WriteLine(
                    $"  competing:     offset {candidate.TimeOffset}, " +
                    $"{candidate.Count} samples");
            }
        }

        Console.WriteLine($"Target tracks:   {report.TargetTracks.Count}");
        Console.WriteLine($"Scalar series:   {report.ScalarSeries.Count}");
        Console.WriteLine(
            $"Unmapped bytes:  {report.UnknownRanges.Sum(x => x.Length)} " +
            $"in {report.UnknownRanges.Count} range(s)");
        Console.WriteLine($"Movement samples:{report.Movement.Count}");

        if (report.Gameplay is { } gameplay)
        {
            Console.WriteLine(
                $"Gameplay schema: {gameplay.SchemaVersion} " +
                $"({gameplay.Targets.Count} target(s), " +
                $"{gameplay.Events.Count} event(s))");
            Console.WriteLine(
                $"Outcome events:  " +
                $"{gameplay.Events.Count(x => x.Type == AimlabsEventType.TargetHit)} hit, " +
                $"{gameplay.Events.Count(x => x.Type == AimlabsEventType.TargetMiss)} miss, " +
                $"{gameplay.Events.Count(x => x.Type == AimlabsEventType.TargetKill)} kill");
        }

        if (report.TrainingTrials.Count > 0)
        {
            Console.WriteLine(
                $"Derived trials:  {report.TrainingTrials.Count} " +
                $"({report.TrainingTrials.Count(x => x.IsHit)} hit, " +
                $"{report.TrainingTrials.Count(x => !x.IsHit)} miss)");

            foreach (var source in report.TrainingTrials
                         .GroupBy(x => x.TrialSource, StringComparer.Ordinal))
            {
                Console.WriteLine($"  source:        {source.Key} ({source.Count()})");
            }
        }

        if (report.TrackFit is { } fit)
        {
            Console.WriteLine();
            Console.WriteLine("Track fit (target endpoints vs camera):");
            Console.WriteLine(
                $"  yaw column {fit.YawColumn}, pitch column {fit.PitchColumn}, " +
                $"pitch sign {fit.PitchSign:+0;-0}");
            Console.WriteLine(
                $"  camera position " +
                $"({fit.CameraX:F2}, {fit.CameraY:F2}, {fit.CameraZ:F2})");
            Console.WriteLine(
                $"  median error {fit.MedianAngularErrorDegrees:F2} deg; " +
                $"within 3 deg {fit.FractionWithin3Degrees:P0}, " +
                $"within 6 deg {fit.FractionWithin6Degrees:P0}");
            Console.WriteLine($"  {fit.Interpretation}");
        }

        if (report.Metadata is { } metadata)
        {
            Console.WriteLine();
            Console.WriteLine("Companion metadata:");

            foreach (var line in FormatAimlabsMetadata(metadata))
            {
                Console.WriteLine(line);
            }
        }

        if (report.ScalarSeries.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("Scalar series candidates:");

            foreach (var scalar in report.ScalarSeries.Take(12))
            {
                var range = scalar.Components[0];
                Console.WriteLine(
                    $"  offset {scalar.TimeOffset}, {scalar.Count} samples, " +
                    $"range {range.Minimum:F4}-{range.Maximum:F4}" +
                    $"{(range.IsIntegerValued ? ", integer-valued" : string.Empty)}");
                Console.WriteLine(
                    $"    interpretation: {scalar.Interpretation}");
            }

            if (report.ScalarSeries.Count > 12)
            {
                Console.WriteLine(
                    $"  ... and {report.ScalarSeries.Count - 12} more");
            }
        }

        foreach (var warning in report.Warnings)
        {
            Console.WriteLine($"warning: {warning}");
        }
    }

    public static IReadOnlyList<string> FormatAimlabsMetadata(
        AimlabsSessionMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        var lines = new List<string>
        {
            $"  task:     {metadata.TaskName ?? "(not found)"}",
            $"  duration: {FormatNullable(metadata.DurationSeconds)} s",
            $"  shots:    {FormatNullable(metadata.Shots)}",
            $"  hits:     {FormatNullable(metadata.Hits)}",
            $"  misses:   {FormatNullable(metadata.Misses)}",
            $"  accuracy: {FormatNullable(metadata.Accuracy)}",
            $"  kills:    {FormatNullable(metadata.Kills)}",
            $"  targets:  {FormatNullable(metadata.Targets)}",
            $"  damage:   {FormatNullable(metadata.Damage)}",
            $"  time/kill:{FormatNullable(metadata.TimePerKill)}",
            $"  bodyshots:{FormatNullable(metadata.Bodyshots)}",
            $"  headshots:{FormatNullable(metadata.Headshots)}"
        };

        lines.AddRange(metadata.ConsistencyWarnings
            .Select(warning => $"warning: {warning}"));

        return lines;
    }

    private static string FormatNullable(double? value)
    {
        return value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "?";
    }

    private static DateTime? ParseStartUtc(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!DateTime.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal |
                DateTimeStyles.AssumeUniversal,
                out var parsed))
        {
            throw new ResearchUsageException(
                $"--start-utc is not a valid timestamp: {value}");
        }

        return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
    }

    private static double ParsePositiveDouble(
        string? value,
        double fallback,
        string option)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (!double.TryParse(
                value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var parsed) ||
            !double.IsFinite(parsed) ||
            parsed <= 0)
        {
            throw new ResearchUsageException(
                $"{option} must be a positive number.");
        }

        return parsed;
    }

    private static async Task WriteJsonAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(fullPath, content, cancellationToken);
    }

    private static void PrintValidation(CaptureValidationReport report)
    {
        Console.WriteLine(
            $"Capture validation: " +
            $"{(report.IsGated ? "gated" : "ungated (no thresholds file)")}");
        Console.WriteLine(
            $"Median interval: {report.MedianInterEventIntervalMilliseconds:F3} ms " +
            $"(nominal {report.NominalInterEventIntervalMilliseconds:F3} ms, " +
            $"deviation {report.MedianDeviationPercent:F2}%)");
        Console.WriteLine(
            $"Dropped events: {report.DroppedEventPercent:F2}%");
        Console.WriteLine(
            $"Jitter p95: {report.JitterP95Milliseconds:F3} ms");
        Console.WriteLine(
            report.LatencyMilliseconds is { } latency
                ? $"Latency: {latency:F3} ms ({report.LatencyMethod})"
                : "Latency: not measured");

        foreach (var gate in report.Gates)
        {
            Console.WriteLine(
                $"  {gate.Name}: {gate.Measured:F3} " +
                $"(limit {gate.Threshold:F3}) " +
                $"{(gate.Passed ? "PASS" : "FAIL")}");
        }

        Console.WriteLine(
            report.Verification == "verified"
                ? $"Thresholds hash: verified ({report.VerificationMarkerPath})"
                : "Thresholds hash: UNVERIFIED (no registration marker)");
        Console.WriteLine($"Limitation: {report.Limitation}");
    }

    /// <summary>
    /// Protocol 16.1: the capture-gate thresholds file named in the marker
    /// must still hash to the recorded value.
    /// </summary>
    private static string ReadThresholdsHash(string markerPath)
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(markerPath));

        if (!document.RootElement.TryGetProperty(
                "thresholdsSha256",
                out var element) ||
            element.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(element.GetString()))
        {
            throw new ResearchUsageException(
                $"The registration marker '{markerPath}' has no " +
                "thresholdsSha256.");
        }

        return element.GetString()!;
    }

    private static string? FindRegistrationMarker()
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
                    "docs",
                    "research",
                    "v0.4-registration.json");

                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        return null;
    }

    /// <summary>
    public static async Task<BlockExportResult> ExportBlocksAsync(
        string databasePath,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        await using var store = new TrainingStore(databasePath);
        await store.InitializeAsync(cancellationToken);

        var observations = await store.LoadObservationsAsync(
            cancellationToken: cancellationToken);

        // Tagged sessions are kept in the store but never exported for
        // analysis. Their rows would otherwise enter the metrics and the
        // offline report despite carrying an exclusion tag.
        var included = observations
            .Where(x => string.IsNullOrWhiteSpace(x.ExclusionReason))
            .ToList();

        var exclusions = observations
            .Where(x => !string.IsNullOrWhiteSpace(x.ExclusionReason))
            .GroupBy(x => new
            {
                x.ParticipantId,
                x.SessionId,
                x.StudyPhase,
                x.ExclusionReason
            })
            .OrderBy(x => x.Key.SessionId, StringComparer.Ordinal)
            .ThenBy(x => x.Key.StudyPhase)
            .ThenBy(x => x.Key.ExclusionReason, StringComparer.Ordinal)
            .Select(group => new SessionExclusionRow
            {
                ParticipantId = group.Key.ParticipantId ?? string.Empty,
                SessionId = group.Key.SessionId,
                Plan = group.Key.StudyPhase,
                Reason = group.Key.ExclusionReason!,
                RowCount = group.Count()
            })
            .ToList();

        Directory.CreateDirectory(outputDirectory);

        var blocks = included
            .GroupBy(x => new BlockKey(
                x.SessionId,
                x.BlockIndex,
                x.Condition,
                x.StudyPhase,
                x.IsReturnToBaseline))
            .OrderBy(x => x.Key.SessionId, StringComparer.Ordinal)
            .ThenBy(x => x.Key.BlockIndex)
            .ThenBy(x => x.Key.Condition)
            .ThenBy(x => x.Key.IsReturnToBaseline)
            .ToList();

        var files = new List<string>(blocks.Count);
        var metrics = new List<BlockMetricsRow>(blocks.Count);

        foreach (var block in blocks)
        {
            var rows = block
                .OrderBy(x => x.TrialIndex)
                .ThenBy(x => x.TimestampUtc)
                .Select(WithUtcTimestamp)
                .ToList();

            var first = rows[0];
            var gains = first.AppliedGains;
            var document = new TrainingDocument
            {
                SchemaVersion = TrainingDocumentFormat.CurrentSchemaVersion,
                Provider = ProviderRegistry.CanonicalJson,
                CaptureMethod = ExportCaptureMethod,
                SourceSessionId = block.Key.SessionId,
                ParticipantId = first.ParticipantId,
                Condition = block.Key.Condition,
                StudyPhase = block.Key.StudyPhase,
                IsReturnToBaseline = block.Key.IsReturnToBaseline,
                BlockIndex = block.Key.BlockIndex,
                AppliedGains = gains,
                GainsHash = first.GainsHash ?? gains?.ComputeHash(),
                RandomSeed = first.RandomSeed,
                LatinSquareRow = first.LatinSquareRow,
                StudyId = first.StudyId,
                GainWindowMilliseconds = first.GainWindowMilliseconds,
                ExclusionReason = first.ExclusionReason,
                Observations = rows
            };

            var path = Path.Combine(
                outputDirectory,
                FileNameFor(block.Key));

            await File.WriteAllTextAsync(
                path,
                TrainingDocumentJson.Serialize(document),
                cancellationToken);

            files.Add(Path.GetFullPath(path));
            metrics.Add(BlockMetrics.Compute(rows));
        }

        var metricsFile = Path.Combine(
            outputDirectory,
            BlockMetricsCsv.FileName);

        await File.WriteAllTextAsync(
            metricsFile,
            BlockMetricsCsv.Serialize(metrics),
            cancellationToken);

        var exclusionsFile = Path.Combine(
            outputDirectory,
            SessionExclusionsCsv.FileName);

        await File.WriteAllTextAsync(
            exclusionsFile,
            SessionExclusionsCsv.Serialize(exclusions),
            cancellationToken);

        return new BlockExportResult
        {
            Files = files,
            ObservationCount = included.Count,
            MetricsFile = Path.GetFullPath(metricsFile),
            ExclusionsFile = Path.GetFullPath(exclusionsFile)
        };
    }

    /// <summary>
    /// SQLite stores a DateTime without its kind, so rows read back are
    /// unspecified. UAM writes UTC, so an unspecified timestamp is
    /// reinterpreted as UTC rather than silently shifting it; a local value is
    /// converted. The canonical JSON then writes an explicit trailing Z.
    /// </summary>
    private static TrainingObservation WithUtcTimestamp(
        TrainingObservation observation)
    {
        var timestamp = observation.TimestampUtc;

        var utc = timestamp.Kind switch
        {
            DateTimeKind.Utc => timestamp,
            DateTimeKind.Local => timestamp.ToUniversalTime(),
            _ => DateTime.SpecifyKind(timestamp, DateTimeKind.Utc)
        };

        return observation with { TimestampUtc = utc };
    }

    private static string FileNameFor(BlockKey key)
    {
        var safeSession = new string(key.SessionId
            .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')
            .ToArray());

        var condition = key.Condition.ToString();
        var phase = key.StudyPhase.ToString();
        var baseline = key.IsReturnToBaseline ? "-return" : string.Empty;

        return $"{safeSession}-block-{key.BlockIndex}-{phase}-" +
               $"{condition}{baseline}.json";
    }

    private static Dictionary<string, string?> ParseOptions(
        IEnumerable<string> args,
        HashSet<string> flags,
        HashSet<string> valued)
    {
        var options = new Dictionary<string, string?>(
            StringComparer.OrdinalIgnoreCase);

        var tokens = args.ToArray();

        for (var index = 0; index < tokens.Length; index++)
        {
            var token = tokens[index];

            if (!token.StartsWith("--", StringComparison.Ordinal) ||
                token.Length <= 2)
            {
                throw new ResearchUsageException(
                    $"unexpected argument: {token}");
            }

            var name = token[2..];
            var equalsIndex = name.IndexOf('=');
            string? inlineValue = null;

            if (equalsIndex >= 0)
            {
                inlineValue = name[(equalsIndex + 1)..];
                name = name[..equalsIndex];
            }

            if (flags.Contains(name))
            {
                if (inlineValue is not null)
                {
                    throw new ResearchUsageException(
                        $"--{name} does not accept a value.");
                }

                options.TryAdd(name, null);
                continue;
            }

            if (!valued.Contains(name))
            {
                throw new ResearchUsageException($"unknown option: --{name}");
            }

            var value = inlineValue;

            if (value is null)
            {
                if (index + 1 >= tokens.Length ||
                    tokens[index + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new ResearchUsageException(
                        $"--{name} requires a value.");
                }

                value = tokens[++index];
            }

            if (string.IsNullOrWhiteSpace(value) ||
                !options.TryAdd(name, value))
            {
                throw new ResearchUsageException(
                    $"--{name} requires one value.");
            }
        }

        return options;
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            UAM.Core.AppVersion.Banner(
                typeof(ResearchApplication).Assembly,
                "UAM Research"));
        Console.WriteLine();
        Console.WriteLine(
            """
            Usage:
              UAM.Research export-blocks --db <path> --out <directory>
              UAM.Research freeze-gains --kind (frozen|pilot) --db <path>
                  [--marker <json>] [--out <json>]
              UAM.Research validate-capture (--document <json> |
                  --timestamps <txt>) --nominal-hz <rate>
                  [--thresholds <json>] [--marker <json>]
                  [--allow-unverified]
                  [--latency-ms <ms> --latency-method <name>]
                  [--out <json>]
              UAM.Research aimlabs-replay <replay.avro>
                  [--metadata <session.json>]
                  [--report <report.json>]
                  [--document <research-document.json>]
                  [--session <id>] [--scenario <name>]
                  [--start-utc <iso8601>] [--pixels-per-degree <n>]
                  [--no-track-fit]
              UAM.Research --help

            export-blocks writes one canonical training document and the
            block-metrics CSV per stored block, ready for offline analysis.

            freeze-gains writes the gains file the desktop app loads, from the
            calibration rows in --db. --kind frozen needs a registration
            marker and refuses to overwrite an existing freeze; --kind pilot
            is refused once a marker exists. --db has no default. Without
            --out it writes docs/research/v0.4-frozen-gains.json or
            docs/research/v0.4-pilot-gains.json.

            Export options:
              --db <path>    SQLite database path (default: uam.db)
              --out <dir>    Directory for the exported documents

            validate-capture reads real Lab trajectory timestamps from a
            canonical document (or a plain timestamp list) and applies gates
            only from --thresholds. Without it the report is ungated.
            Exit codes: 0 passed or ungated, 2 a gate failed, 1 usage error.

            aimlabs-replay decodes the raw Avro gameplay record when it matches
            the published 2.0/2.1 schema, otherwise it scans packed float32
            arrays and classifies camera and target-track (time[], vec3[]) pairs.
            --report writes the structural report; --document writes one row
            per movement sample with replay-relative times and explicitly
            unknown per-sample hit, signed-error and trial values. Decoded
            hit/miss outcomes, target geometry and derived trials appear in
            the report. The research document is never imported; the desktop
            Experimental Mode builds its own training document from the decoded
            replay.
            """);
    }

    private readonly record struct BlockKey(
        string SessionId,
        int BlockIndex,
        StudyCondition Condition,
        StudyPhase StudyPhase,
        bool IsReturnToBaseline);
}

internal sealed class ResearchUsageException(string message) : Exception(message);
