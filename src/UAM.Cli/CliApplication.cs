using System.Globalization;
using System.Text.Json;
using UAM.AdaptiveEngine;
using UAM.Analytics;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;
using UAM.Input;
using UAM.Input.Windows;

namespace UAM.Cli;

internal static class CliApplication
{
    private const string DefaultDatabasePath = "uam.db";
    private const string DefaultPlayerId = "player-001";

    private static readonly HashSet<string> AnalyzeFlags =
        ["save", "approve", "help"];

    private static readonly HashSet<string> AnalyzeValues =
        ["game", "db", "export", "player"];

    private static readonly HashSet<string> TransformFlags = ["help"];

    private static readonly HashSet<string> TransformValues =
        ["boundary", "x-gain", "y-gain", "experimental", "db", "seconds"];

    private static readonly HashSet<string> ExcludeFlags = ["help"];

    private static readonly HashSet<string> ExcludeValues =
        ["reason", "note", "db", "actor"];

    public static async Task<int> RunAsync(
        string[] args,
        CancellationToken cancellationToken = default)
    {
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

        var command = args[0];
        var rest = args.Skip(1).ToArray();

        // Backwards-compatible shorthand: `UAM.Cli session.json`.
        if (!command.Equals("analyze", StringComparison.OrdinalIgnoreCase) &&
            !command.Equals("sessions", StringComparison.OrdinalIgnoreCase) &&
            !command.Equals("import", StringComparison.OrdinalIgnoreCase) &&
            !command.Equals("transform", StringComparison.OrdinalIgnoreCase) &&
            !command.Equals(
                "exclude-session",
                StringComparison.OrdinalIgnoreCase))
        {
            command = "analyze";
            rest = args;
        }

        try
        {
            return command.ToLowerInvariant() switch
            {
                "analyze" => await RunAnalyzeAsync(rest, cancellationToken),
                "sessions" => await RunSessionsAsync(rest, cancellationToken),
                "import" => await RunImportAsync(rest, cancellationToken),
                "transform" => await RunTransformAsync(rest, cancellationToken),
                "exclude-session" => await RunExcludeSessionAsync(
                    rest,
                    cancellationToken),
                _ => 1
            };
        }
        catch (ProviderNotPermittedException exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
        catch (PilotDataImportException exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
        catch (InvalidOperationException exception)
        {
            // Unknown providers and other expected import/analysis refusals
            // reach the user as an error line, not an unhandled stack trace.
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
        catch (TrainingDocumentVersionException exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
        catch (CliUsageException exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            Console.Error.WriteLine("Run 'UAM.Cli --help' for usage.");
            return 1;
        }
        catch (JsonException exception)
        {
            Console.Error.WriteLine($"error: invalid training JSON: {exception.Message}");
            return 1;
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
    }

    private static async Task<int> RunAnalyzeAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            PrintUsage();
            return args.Length == 0 ? 1 : 0;
        }

        var filePath = args[0];

        if (filePath.StartsWith("--", StringComparison.Ordinal))
        {
            throw new CliUsageException("analyze requires a training JSON file.");
        }

        var options = ParseOptions(args.Skip(1), AnalyzeFlags, AnalyzeValues);

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        if (!File.Exists(filePath))
        {
            Console.Error.WriteLine($"error: training file not found: {filePath}");
            return 1;
        }

        var json = await File.ReadAllTextAsync(filePath, cancellationToken);
        var observations = ObservationJson.DeserializeMany(json);

        if (observations.Count == 0)
        {
            Console.Error.WriteLine("error: no training observations found.");
            return 1;
        }

        var playerId = options.GetValueOrDefault("player") ?? DefaultPlayerId;

        var analyzer = new PerformanceAnalyzer();
        var analysis = analyzer.AnalyzeWithDiagnostics(playerId, observations);

        Console.WriteLine();
        Console.WriteLine("=== UAM ANALYSIS ===");
        Console.WriteLine($"Player:              {playerId}");
        Console.WriteLine($"Observations loaded: {observations.Count}");
        Console.WriteLine($"Accepted:            {analysis.AcceptedCount}");
        Console.WriteLine($"Rejected:            {analysis.RejectedCount}");

        if (analysis.RejectedCount > 0)
        {
            Console.WriteLine();
            Console.WriteLine("Rejected observations:");

            foreach (var rejection in analysis.Rejections.Take(10))
            {
                Console.WriteLine(
                    $"  - {rejection.Observation.SessionId}/" +
                    $"{rejection.Observation.ScenarioId}: " +
                    $"{string.Join(", ", rejection.Validation.Codes)}");
            }

            if (analysis.RejectedCount > 10)
            {
                Console.WriteLine($"  ... and {analysis.RejectedCount - 10} more");
            }
        }

        if (analysis.AcceptedCount == 0)
        {
            Console.Error.WriteLine(
                "error: no valid observations remain after validation.");
            return 1;
        }

        var gameId = options.GetValueOrDefault("game")
            ?? observations[0].GameId;

        if (string.IsNullOrWhiteSpace(gameId))
        {
            throw new CliUsageException(
                "Could not determine a game id. Pass --game <id>.");
        }

        var gameObservations = observations
            .Where(x => x.GameId == gameId)
            .ToList();

        var gameModel = gameObservations.Count > 0
            ? analyzer.Analyze(playerId, gameObservations)
            : PlayerModel.Empty(playerId);

        Console.WriteLine($"Game:                {gameId}");
        Console.WriteLine(
            $"Game observations:   {gameModel.DirectionalEstimates.Sum(x => x.SampleCount)}");

        PrintDirectionalAnalysis(analysis.Model);
        PrintSpeedAnalysis(analysis.Model);

        var engine = new OptimizationEngine();

        var recommendation = engine.BuildRecommendation(
            gameId,
            analysis.Model,
            gameModel);

        PrintRecommendation(recommendation);

        if (options.ContainsKey("save"))
        {
            var databasePath = options.GetValueOrDefault("db")
                ?? DefaultDatabasePath;

            // Analyze's --save must use the same import gate as every other
            // write. A raw store write here would bypass provider terms,
            // provider authorization and import provenance.
            var importService = new ImportService(
                new TrainingStoreFactory(databasePath));
            var import = await importService.ImportContentAsync(
                json,
                cancellationToken);

            Console.WriteLine();
            Console.WriteLine(import.Outcome == ImportOutcome.Duplicate
                ? $"Already imported; no observations were written again " +
                  $"({databasePath})."
                : $"Stored {import.SavedCount} observation(s) in {databasePath}.");

            if (import.RejectedCount > 0)
            {
                Console.WriteLine(
                    $"Skipped {import.RejectedCount} invalid observation(s).");
            }
        }

        var exportPath = options.GetValueOrDefault("export");

        if (exportPath is null)
        {
            return 0;
        }

        if (!recommendation.IsActionable)
        {
            Console.Error.WriteLine(
                "error: recommendation is not actionable, so there is nothing to export.");
            return 2;
        }

        var approved = options.ContainsKey("approve");

        if (recommendation.RequiresApproval && !approved)
        {
            Console.Error.WriteLine(
                "error: this recommendation requires approval. " +
                "Review it, then re-run with --approve to export.");
            return 2;
        }

        var approver = new RecommendationApprover();
        var approvedProfile = approver.Approve(recommendation);

        var fullExportPath = Path.GetFullPath(exportPath);
        var exportDirectory = Path.GetDirectoryName(fullExportPath);

        if (!string.IsNullOrEmpty(exportDirectory))
        {
            Directory.CreateDirectory(exportDirectory);
        }

        await File.WriteAllTextAsync(
            fullExportPath,
            ProfileJson.Serialize(approvedProfile),
            cancellationToken);

        Console.WriteLine();
        Console.WriteLine($"Exported approved profile: {fullExportPath}");

        return 0;
    }

    private static async Task<int> RunImportAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        string? filePath;

        if (args[0].StartsWith("--", StringComparison.Ordinal))
        {
            filePath = null;
        }
        else
        {
            filePath = args[0];
            args = args.Skip(1).ToArray();
        }

        var options = ParseOptions(args, ["help"], ["db", "folder"]);

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        var databasePath = options.GetValueOrDefault("db")
            ?? DefaultDatabasePath;

        var applicationOptions = new UamApplicationOptions
        {
            DatabasePath = databasePath
        };

        var importService = new ImportService(
            new TrainingStoreFactory(applicationOptions.DatabasePath));

        var folder = options.GetValueOrDefault("folder");

        if (folder is not null)
        {
            if (filePath is not null)
            {
                throw new CliUsageException(
                    "import accepts either a file or --folder, not both.");
            }

            await using var watcher = new WatchedFolderImportService(
                importService,
                folder);

            var scan = await watcher.ScanOnceAsync(cancellationToken);

            Console.WriteLine();
            Console.WriteLine($"=== IMPORT SCAN ({Path.GetFullPath(folder)}) ===");
            Console.WriteLine($"Imported:   {scan.ImportedCount}");
            Console.WriteLine($"Duplicates: {scan.DuplicateCount}");
            Console.WriteLine($"Rejected:   {scan.RejectedCount}");
            Console.WriteLine($"Failed:     {scan.FailedCount}");

            foreach (var message in scan.Messages)
            {
                Console.Error.WriteLine($"  - {message}");
            }

            return scan.FailedCount > 0 ? 1 : 0;
        }

        if (filePath is null)
        {
            throw new CliUsageException(
                "import requires a training document file or --folder <path>.");
        }

        if (!File.Exists(filePath))
        {
            Console.Error.WriteLine($"error: training document not found: {filePath}");
            return 1;
        }

        var result = await importService.ImportFileAsync(
            filePath,
            cancellationToken);

        Console.WriteLine();
        Console.WriteLine("=== IMPORT ===");
        Console.WriteLine($"Provider:    {result.Document.Provider}");
        Console.WriteLine($"Session:     {result.Document.SourceSessionId}");
        Console.WriteLine($"Capture:     {result.Document.CaptureMethod}");
        Console.WriteLine($"Outcome:     {result.Outcome}");
        Console.WriteLine($"Stored:      {result.SavedCount}");
        Console.WriteLine($"Rejected:    {result.RejectedCount}");
        Console.WriteLine(result.Detail);

        return result.Outcome == ImportOutcome.Rejected ? 1 : 0;
    }

    private static async Task<int> RunSessionsAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        var options = ParseOptions(args, ["help"], ["db"]);

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        var databasePath = options.GetValueOrDefault("db")
            ?? DefaultDatabasePath;

        await using var store = new TrainingStore(databasePath);
        await store.InitializeAsync(cancellationToken);

        var sessions = await store.GetSessionsAsync(cancellationToken);

        Console.WriteLine();
        Console.WriteLine($"=== STORED SESSIONS ({databasePath}) ===");

        if (sessions.Count == 0)
        {
            Console.WriteLine("No sessions stored yet. Run analyze with --save.");
            return 0;
        }

        foreach (var session in sessions)
        {
            Console.WriteLine(
                $"{session.SessionId} | {session.GameId} | " +
                $"{session.ScenarioId} | {session.ObservationCount} obs | " +
                $"{session.LastObservationUtc:u}");
        }

        return 0;
    }

    private static void PrintDirectionalAnalysis(PlayerModel model)
    {
        Console.WriteLine();
        Console.WriteLine("Directional analysis (global model):");

        if (model.DirectionalEstimates.Count == 0)
        {
            Console.WriteLine("  (no data)");
            return;
        }

        foreach (var estimate in model.DirectionalEstimates)
        {
            Console.WriteLine(
                $"  Sector {estimate.Sector}: " +
                $"Error={estimate.MeanErrorRatio:+0.0000;-0.0000;0.0000}, " +
                $"Samples={estimate.SampleCount}, " +
                $"Confidence={estimate.Confidence:P0}");
        }
    }

    private static void PrintSpeedAnalysis(PlayerModel model)
    {
        Console.WriteLine();
        Console.WriteLine("Speed analysis (global model):");

        if (model.SpeedEstimates.Count == 0)
        {
            Console.WriteLine("  (no data)");
            return;
        }

        foreach (var estimate in model.SpeedEstimates)
        {
            Console.WriteLine(
                $"  {estimate.Band,-6}: " +
                $"Error={estimate.MeanErrorRatio:+0.0000;-0.0000;0.0000}, " +
                $"Samples={estimate.SampleCount}, " +
                $"Confidence={estimate.Confidence:P0}");
        }
    }

    private static void PrintRecommendation(
        OptimizationRecommendation recommendation)
    {
        Console.WriteLine();
        Console.WriteLine("=== RECOMMENDATION ===");

        foreach (var gain in recommendation.ProposedProfile.DirectionalGains
                     .OrderBy(x => x.Key))
        {
            Console.WriteLine($"  Sector {gain.Key}: {gain.Value:F4}x");
        }

        foreach (var gain in recommendation.ProposedProfile.SpeedGains
                     .OrderBy(x => x.Key))
        {
            Console.WriteLine($"  {gain.Key,-6}: {gain.Value:F4}x");
        }

        Console.WriteLine();
        Console.WriteLine($"Actionable:        {recommendation.IsActionable}");
        Console.WriteLine($"Approval required: {recommendation.RequiresApproval}");
        Console.WriteLine($"Confidence:        {recommendation.Confidence:P0}");
        Console.WriteLine($"Reason:            {recommendation.Reason}");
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
                throw new CliUsageException($"unexpected argument: {token}");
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
                    throw new CliUsageException(
                        $"--{name} does not accept a value.");
                }

                if (!options.TryAdd(name, null))
                {
                    throw new CliUsageException($"duplicate option: --{name}");
                }

                continue;
            }

            if (!valued.Contains(name))
            {
                throw new CliUsageException($"unknown option: --{name}");
            }

            var value = inlineValue;

            if (value is null)
            {
                if (index + 1 >= tokens.Length ||
                    tokens[index + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new CliUsageException(
                        $"--{name} requires a value.");
                }

                value = tokens[++index];
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                throw new CliUsageException($"--{name} requires a value.");
            }

            if (!options.TryAdd(name, value))
            {
                throw new CliUsageException($"duplicate option: --{name}");
            }
        }

        return options;
    }

    /// <summary>
    /// Runs the Windows input transformation under the Experimental Mode gate.
    /// On any other platform the adapter reports why it is unavailable and the
    /// command refuses before touching input.
    /// </summary>
    private static async Task<int> RunTransformAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        var options = ParseOptions(args, TransformFlags, TransformValues);

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        var boundary = options.GetValueOrDefault("boundary");

        if (string.IsNullOrWhiteSpace(boundary))
        {
            throw new CliUsageException(
                "transform requires --boundary <process name>.");
        }

        if (TransformationBoundaryPolicy.NamesUamItself(boundary))
        {
            Console.Error.WriteLine(
                "error: the transformation boundary may not name UAM's own " +
                "process.");
            return 1;
        }

        var request = new InputTransformationRequest
        {
            ApplicationBoundary = boundary,
            HorizontalGain = ParseGain(options, "x-gain"),
            VerticalGain = ParseGain(options, "y-gain"),
            UserActivated = true
        };

        if (request.HorizontalGain == 1.0 && request.VerticalGain == 1.0)
        {
            throw new CliUsageException(
                "transform needs --x-gain and/or --y-gain other than 1.0.");
        }

        var databasePath = options.GetValueOrDefault("db") ?? DefaultDatabasePath;
        var experimentalPath = options.GetValueOrDefault("experimental")
            ?? ExperimentalModePaths.ForDatabase(databasePath);

        var experimentalMode = new FileExperimentalModeService(experimentalPath);
        experimentalMode.Load();

        var adapter = new WindowsInputTransformationAdapter();
        var service = new ExperimentalInputTransformationService(
            experimentalMode,
            adapter);
        var evaluation = service.Evaluate(request);
        var seconds = ParseSeconds(options);

        Console.WriteLine();
        Console.WriteLine("=== INPUT TRANSFORMATION ===");
        Console.WriteLine(
            $"Adapter:  {adapter.Status.Platform} " +
            $"({(adapter.Status.IsAvailable ? "available" : "unavailable")})");
        Console.WriteLine($"Detail:   {adapter.Status.Detail}");
        Console.WriteLine($"Settings: {experimentalPath} (experimental mode " +
            $"{(service.IsExperimentalModeEnabled ? "on" : "off")})");
        Console.WriteLine($"Boundary: {request.ApplicationBoundary}");
        Console.WriteLine(
            $"Gains:    x {request.HorizontalGain:0.00} / " +
            $"y {request.VerticalGain:0.00}");
        Console.WriteLine($"Decision: {evaluation.Decision}");
        Console.WriteLine($"Reason:   {evaluation.Detail}");

        if (!evaluation.IsAllowed)
        {
            Console.Error.WriteLine($"error: {evaluation.Detail}");
            return 2;
        }

        // The same lease the desktop app uses: a transformation may not start
        // while a study session or Lab block is running.
        var activityGuard = new FileHostActivityGuard(
            FileHostActivityGuard.ForDatabase(databasePath));
        var reservation = activityGuard.Acquire(
            HostInputActivity.InputTransformation,
            boundary);

        if (!reservation.Acquired)
        {
            Console.Error.WriteLine($"error: {reservation.Message}");
            return 2;
        }

        await using var session = await service.StartAsync(
            request,
            cancellationToken);

        Console.WriteLine();
        Console.WriteLine(
            $"Transforming '{session.ApplicationBoundary}' only while it is " +
            "the foreground application.");

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        Console.CancelKeyPress += OnCancel;

        try
        {
            if (seconds is { } duration)
            {
                await Task.Delay(duration, stop.Token);
                Console.WriteLine($"Stopping after {duration.TotalSeconds:0.#} s.");
            }
            else
            {
                Console.WriteLine("Press Ctrl+C to stop.");
                await Task.Delay(Timeout.InfiniteTimeSpan, stop.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C is the documented stop.
        }
        finally
        {
            Console.CancelKeyPress -= OnCancel;
        }

        Console.WriteLine(
            $"Transformed {session.TransformedEvents} movements, passed " +
            $"through {session.PassedThroughEvents} unchanged.");

        activityGuard.Release(HostInputActivity.InputTransformation, boundary);

        return 0;

        void OnCancel(object? sender, ConsoleCancelEventArgs eventArgs)
        {
            eventArgs.Cancel = true;
            stop.Cancel();
        }
    }

    private static double ParseGain(
        Dictionary<string, string?> options,
        string name)
    {
        var text = options.GetValueOrDefault(name);

        if (text is null)
        {
            return 1.0;
        }

        if (!double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var gain) ||
            !double.IsFinite(gain) ||
            gain <= 0 ||
            gain > 10)
        {
            throw new CliUsageException(
                $"--{name} must be a number greater than 0 and at most 10.");
        }

        return gain;
    }

    private static TimeSpan? ParseSeconds(
        Dictionary<string, string?> options)
    {
        var text = options.GetValueOrDefault("seconds");

        if (text is null)
        {
            return null;
        }

        if (!double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var seconds) ||
            !double.IsFinite(seconds) ||
            seconds <= 0 ||
            seconds > 86_400)
        {
            throw new CliUsageException(
                "--seconds must be a number greater than 0 and at most 86400.");
        }

        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>
    /// Audited exclusion: tags every stored observation of a session and
    /// appends who/why to an audit log next to the database. No schema change.
    /// </summary>
    private static async Task<int> RunExcludeSessionAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            PrintUsage();
            return args.Length == 0 ? 1 : 0;
        }

        var sessionId = args[0];

        if (sessionId.StartsWith("--", StringComparison.Ordinal))
        {
            throw new CliUsageException(
                "exclude-session requires a session id.");
        }

        var options = ParseOptions(
            args.Skip(1),
            ExcludeFlags,
            ExcludeValues);

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        if (!options.TryGetValue("reason", out var reason) ||
            string.IsNullOrWhiteSpace(reason))
        {
            throw new CliUsageException(
                "exclude-session requires --reason <reason>. Allowed: " +
                string.Join(", ", StudyExclusionReasons.All) + ".");
        }

        reason = reason.Trim();

        if (!StudyExclusionReasons.IsDefined(reason))
        {
            throw new CliUsageException(
                $"unknown --reason '{reason}'. Allowed: " +
                string.Join(", ", StudyExclusionReasons.All) +
                ". Use --note <text> for free-text detail.");
        }

        var databasePath = options.GetValueOrDefault("db")
            ?? DefaultDatabasePath;
        var actor = options.GetValueOrDefault("actor");
        var note = options.GetValueOrDefault("note");

        if (string.IsNullOrWhiteSpace(actor))
        {
            actor = Environment.UserName;
        }

        actor = actor.Trim();
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

        await using var store = new TrainingStore(databasePath);
        await store.InitializeAsync(cancellationToken);

        var rowCount = await store.ExcludeSessionAsync(
            sessionId,
            reason,
            cancellationToken);

        if (rowCount == 0)
        {
            Console.Error.WriteLine(
                $"error: no stored observations found for session '{sessionId}'.");
            return 1;
        }

        var databaseFullPath = Path.GetFullPath(databasePath);
        var databaseDirectory = Path.GetDirectoryName(databaseFullPath)!;
        var auditPath = Path.Combine(databaseDirectory, "uam-exclusions.log");

        // An analysis written before this exclusion still contains the rows.
        // Warn clearly and record it; never block the correction.
        var existingReports = Directory
            .GetFiles(
                databaseDirectory,
                "*-report.json",
                SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        if (existingReports.Count > 0)
        {
            Console.Error.WriteLine(
                "WARNING: an analysis report already exists beside the " +
                "database: " + string.Join(", ", existingReports) + ".");
            Console.Error.WriteLine(
                $"WARNING: excluding session '{sessionId}' now makes those " +
                "reports stale; regenerate them before using their results.");
        }

        var audit = JsonSerializer.Serialize(new
        {
            timestampUtc = DateTime.UtcNow,
            sessionId,
            reason,
            note,
            actor,
            rowCount,
            lateExclusion = existingReports.Count > 0,
            existingReports,
            databasePath = databaseFullPath
        });

        await File.AppendAllTextAsync(
            auditPath,
            audit + Environment.NewLine,
            cancellationToken);

        Console.WriteLine(
            $"Excluded {rowCount} observation(s) in session '{sessionId}'. " +
            $"Audit: {auditPath}");

        return 0;
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            UAM v1.0

            Usage:
              UAM.Cli analyze <training-session.json> [options]
              UAM.Cli import <training-document.json> [--db <path>]
              UAM.Cli import --folder <path> [--db <path>]
              UAM.Cli sessions [--db <path>]
              UAM.Cli transform --boundary <process> [options]
              UAM.Cli exclude-session <sessionId> --reason <reason>
                  [--note <text>] [--actor <name>] [--db <path>]

            Analyze options:
              --game <id>       Game to profile (default: first observation's game)
              --player <id>     Player id (default: player-001)
              --db <path>       SQLite database path (default: uam.db)
              --save            Store accepted observations locally
              --export <path>   Export the approved profile as JSON
              --approve         Explicitly approve the recommendation for export
              --help            Show this help

            Session options:
              --db <path>       SQLite database path (default: uam.db)

            Import options:
              --db <path>       SQLite database path (default: uam.db)
              --folder <path>   Import every *.json document in a folder

            Transform options (Windows, Experimental Mode only):
              --boundary <name>  Only transform while this process is in front
              --x-gain <factor>  Horizontal gain, greater than 0 (default 1.0)
              --y-gain <factor>  Vertical gain, greater than 0 (default 1.0)
              --seconds <n>      Stop automatically after n seconds
              --experimental <path>  Experimental settings file
                                 (default: beside --db, uam-experimental.json)
              --db <path>        SQLite database path (default: uam.db)
            Exclude-session options:
              --reason <reason> Required: one of
                                pointer-confinement-unavailable,
                                operator-interrupted, hardware-fault,
                                participant-withdrew,
                                input-transformation-active
              --note <text>     Optional free-text detail, written to the log
              --actor <name>    Who excluded it (default: OS user name)
              --db <path>       SQLite database path (default: uam.db)

            Examples:
              UAM.Cli analyze samples/training-session.json
              UAM.Cli analyze samples/training-session.json --save
              UAM.Cli analyze data.json --export out/profile.json --approve
              UAM.Cli import samples/training-document.json
              UAM.Cli import --folder imports
              UAM.Cli sessions
              UAM.Cli transform --boundary notepad.exe --x-gain 1.2 --seconds 10
              UAM.Cli exclude-session 1-calibration-1 \
                --reason participant-withdrew --note "asked to stop after block 2"

            If a *-report.json already exists beside the database, the command
            warns that the report is now stale and records it in the audit log.
            """);
    }
}

internal sealed class CliUsageException(string message) : Exception(message);
