using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;

namespace UAM.Research;

public sealed record BlockExportResult
{
    /// <summary>Absolute paths of the written canonical documents.</summary>
    public required IReadOnlyList<string> Files { get; init; }

    public int ObservationCount { get; init; }

    /// <summary>Absolute path of the per-block metrics CSV.</summary>
    public string? MetricsFile { get; init; }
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

    /// <summary>
    /// Capture method recorded on exported blocks. The rows originate from
    /// stored data; this label keeps a re-import from claiming a live capture.
    /// </summary>
    public const string ExportCaptureMethod = "research-export";

    private const string DefaultDatabasePath = "uam.db";

    private static readonly HashSet<string> ExportFlags = ["help"];

    private static readonly HashSet<string> ExportValues = ["db", "out"];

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

        if (!args[0].Equals(ExportBlocksCommand, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"error: unknown command: {args[0]}");
            PrintUsage();
            return 1;
        }

        Dictionary<string, string?> options;

        try
        {
            options = ParseOptions(args.Skip(1));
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
    /// Writes one canonical document per stored block. Grouping is stable and
    /// file names are derived from the block key, so exporting twice produces
    /// the same files with the same content.
    /// </summary>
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

        Directory.CreateDirectory(outputDirectory);

        var blocks = observations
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

        return new BlockExportResult
        {
            Files = files,
            ObservationCount = observations.Count,
            MetricsFile = Path.GetFullPath(metricsFile)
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
        IEnumerable<string> args)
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

            if (ExportFlags.Contains(name))
            {
                if (inlineValue is not null)
                {
                    throw new ResearchUsageException(
                        $"--{name} does not accept a value.");
                }

                options.TryAdd(name, null);
                continue;
            }

            if (!ExportValues.Contains(name))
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
            """
            UAM Research v0.4

            Usage:
              UAM.Research export-blocks --db <path> --out <directory>
              UAM.Research --help

            export-blocks writes one canonical training document per stored
            block, ready for offline analysis.

            Options:
              --db <path>    SQLite database path (default: uam.db)
              --out <dir>    Directory for the exported documents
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
