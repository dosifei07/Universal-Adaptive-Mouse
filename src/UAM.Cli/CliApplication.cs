using System.Globalization;
using System.Text.Json;
using UAM.AdaptiveEngine;
using UAM.Analytics;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;
using UAM.Input;
using UAM.Input.Linux;
using UAM.Input.Windows;

namespace UAM.Cli;

internal static class CliApplication
{
    /// <summary>
    /// The same per-user default as the desktop app, with the legacy
    /// working-directory fallback. An explicit --db always wins.
    /// </summary>
    private static string DefaultDatabasePath =>
        UamDataPaths.ForCurrentUser().DatabasePath;
    private const string DefaultPlayerId = "player-001";

    private static readonly HashSet<string> AnalyzeFlags =
        ["save", "approve", "help"];

    private static readonly HashSet<string> AnalyzeValues =
        ["game", "db", "export", "player"];

    private static readonly HashSet<string> TransformFlags =
        ["help", "allow-extreme-gains"];

    private static readonly HashSet<string> TransformValues =
        ["boundary", "x-gain", "y-gain", "experimental", "db", "seconds",
         "sector-gains"];

    private static readonly HashSet<string> DiagnosticsFlags = ["help", "redact"];

    private static readonly HashSet<string> DiagnosticsValues = ["out", "db"];

    private static readonly HashSet<string> ProfileFlags = ["help"];

    private static readonly HashSet<string> ProfileValues =
        ["game", "as", "out", "format", "db", "revision"];

    private static readonly HashSet<string> ProgressFlags = ["help", "json"];

    private static readonly HashSet<string> ProgressValues =
        ["game", "scenario", "db"];

    private static readonly HashSet<string> SyntheticFlags = ["help"];

    private static readonly HashSet<string> SyntheticValues =
        ["out", "observations", "sessions", "seed", "game", "scenario",
         "participant", "start"];

    private static readonly HashSet<string> StudyBundleFlags = ["help"];

    private static readonly HashSet<string> StudyBundleValues =
        ["out", "db", "game", "study", "salt", "protocol-revision"];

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

        if (args.Length == 1 && args[0] is ("--version" or "-V"))
        {
            Console.WriteLine(Banner);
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
                StringComparison.OrdinalIgnoreCase) &&
            !command.Equals("diagnostics", StringComparison.OrdinalIgnoreCase) &&
            !command.Equals("progress", StringComparison.OrdinalIgnoreCase) &&
            !command.Equals("profile", StringComparison.OrdinalIgnoreCase) &&
            !command.Equals("synthetic", StringComparison.OrdinalIgnoreCase) &&
            !command.Equals("study-bundle", StringComparison.OrdinalIgnoreCase))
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
                "diagnostics" => await RunDiagnosticsAsync(
                    rest,
                    cancellationToken),
                "progress" => await RunProgressAsync(rest, cancellationToken),
                "profile" => await RunProfileAsync(rest, cancellationToken),
                "synthetic" => await RunSyntheticAsync(rest, cancellationToken),
                "study-bundle" => await RunStudyBundleAsync(rest, cancellationToken),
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

        var speedBands = SpeedBandCalibration.Fit(observations);
        var analyzer = new PerformanceAnalyzer(speedBands.Apply());
        var analysis = analyzer.AnalyzeWithDiagnostics(playerId, observations);

        Console.WriteLine();
        Console.WriteLine("=== UAM ANALYSIS ===");
        Console.WriteLine($"Player:              {playerId}");
        Console.WriteLine($"Observations loaded: {observations.Count}");
        Console.WriteLine($"Accepted:            {analysis.AcceptedCount}");
        Console.WriteLine($"Rejected:            {analysis.RejectedCount}");
        Console.WriteLine($"Speed bands:         {speedBands.Note}");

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

        // Leave-one-game prior: the selected game's rows are not allowed to
        // inform its own baseline, or they would count twice in the blend.
        var priorObservations = observations
            .Where(x => x.GameId != gameId)
            .ToList();

        var priorModel = priorObservations.Count > 0
            ? analyzer.Analyze(playerId, priorObservations)
            : PlayerModel.Empty(playerId);

        Console.WriteLine($"Game:                {gameId}");
        Console.WriteLine(
            $"Game observations:   {gameModel.DirectionalEstimates.Sum(x => x.SampleCount)}");
        Console.WriteLine(
            $"Prior games:         " +
            $"{priorObservations.Select(x => x.GameId).Distinct().Count()}");

        PrintDirectionalAnalysis(analysis.Model);
        PrintSpeedAnalysis(analysis.Model);

        var engine = new OptimizationEngine();

        var recommendation = engine.BuildRecommendation(
            gameId,
            priorModel,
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

        var sectorGains = ParseSectorGains(options);

        var request = new InputTransformationRequest
        {
            ApplicationBoundary = boundary,
            HorizontalGain = ParseGain(options, "x-gain"),
            VerticalGain = ParseGain(options, "y-gain"),
            GainMode = sectorGains is null
                ? InputGainMode.Simple
                : InputGainMode.EightSector,
            SectorGains = sectorGains,
            UserActivated = true
        };

        if (request.IsIdentity)
        {
            throw new CliUsageException(sectorGains is null
                ? "transform needs --x-gain and/or --y-gain other than 1.0."
                : "every --sector-gains value is 1.0, so there is nothing to " +
                  "transform.");
        }

        // The same guardrail the Settings page applies: a value far from 1.0 is
        // more often a typo (11.0 for 1.10) than a deliberate gain.
        var allowExtreme = options.ContainsKey("allow-extreme-gains");
        var extreme = sectorGains is null &&
            (IsExtremeGain(request.HorizontalGain) ||
             IsExtremeGain(request.VerticalGain));

        if (extreme && !allowExtreme)
        {
            throw new CliUsageException(
                "a gain above 2.0 or below 0.5 needs --allow-extreme-gains. " +
                "Check for a typo such as 11.0 for 1.10.");
        }

        var databasePath = options.GetValueOrDefault("db") ?? DefaultDatabasePath;
        var experimentalPath = options.GetValueOrDefault("experimental")
            ?? ExperimentalModePaths.ForDatabase(databasePath);

        var experimentalMode = new FileExperimentalModeService(experimentalPath);
        experimentalMode.Load();

        var adapter = CreateInputTransformationAdapter();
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
            $"Gains:    x {request.HorizontalGain:0.###} / " +
            $"y {request.VerticalGain:0.###}");
        Console.WriteLine($"Mode:     {request.GainModeDescription}");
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
        Console.WriteLine(
            session.Diagnostics.PanicHotkey is { } hotkey
                ? $"Restore:  press {hotkey} for 1.0x (instant restore), " +
                  "Ctrl+C to stop."
                : "Restore:  no panic hotkey is registered on this host; " +
                  "Ctrl+C to stop.");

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

    private static bool IsExtremeGain(double gain) =>
        TransformationGainLimits.IsExtreme(gain);

    /// <summary>
    /// The adapter for this host, the same choice the desktop app makes.
    /// Linux uses evdev and uinput; Windows uses a low-level hook.
    /// </summary>
    private static IInputTransformationAdapter CreateInputTransformationAdapter()
    {
        if (OperatingSystem.IsLinux())
        {
            return new LinuxInputTransformationAdapter();
        }

        if (OperatingSystem.IsWindows())
        {
            return new WindowsInputTransformationAdapter();
        }

        return new UnavailableInputTransformationAdapter(
            "other",
            "Input transformation is implemented for Windows and Linux only " +
            "in this build.");
    }

    /// <summary>
    /// Reads the eight sector gains, index 0 right and rising counter-clockwise.
    /// A missing option returns null, which keeps the two-axis model.
    /// </summary>
    private static IReadOnlyList<double>? ParseSectorGains(
        Dictionary<string, string?> options)
    {
        var text = options.GetValueOrDefault("sector-gains");

        if (text is null)
        {
            return null;
        }

        var parts = text.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (parts.Length != SectorGainProfile.SectorCount)
        {
            throw new CliUsageException(
                $"--sector-gains needs {SectorGainProfile.SectorCount} " +
                "comma-separated values: right, upper right, up, upper left, " +
                "left, lower left, down, lower right.");
        }

        var gains = new double[parts.Length];

        for (var index = 0; index < parts.Length; index++)
        {
            if (!TransformationGainLimits.TryParse(parts[index], out var gain) ||
                !TransformationGainLimits.IsAccepted(gain))
            {
                throw new CliUsageException(
                    $"--sector-gains value {index} ('{parts[index]}') must be " +
                    "greater than 0 and at most " +
                    $"{TransformationGainLimits.Maximum:0.##}.");
            }

            gains[index] = gain;
        }

        return gains;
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

        if (!TransformationGainLimits.TryParse(text, out var gain) ||
            !TransformationGainLimits.IsAccepted(gain))
        {
            throw new CliUsageException(
                $"--{name} must be a number greater than 0 and at most " +
                $"{TransformationGainLimits.Maximum:0.##}.");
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

    /// <summary>
    /// Session-by-session trend for one game or scenario. This is the same
    /// trend the History page shows, computed by the same service.
    /// </summary>
    private static async Task<int> RunProgressAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        var options = ParseOptions(args, ProgressFlags, ProgressValues);

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        var databasePath = options.GetValueOrDefault("db") ?? DefaultDatabasePath;
        var gameId = options.GetValueOrDefault("game");
        var scenarioId = options.GetValueOrDefault("scenario");

        var progress = new ProgressService(new TrainingStoreFactory(databasePath));
        var report = await progress.GetProgressAsync(
            gameId,
            scenarioId,
            cancellationToken);

        if (options.ContainsKey("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(
                report,
                new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                }));

            return 0;
        }

        Console.WriteLine();
        Console.WriteLine($"=== SESSION PROGRESS ({databasePath}) ===");
        Console.WriteLine($"Game:     {gameId ?? "all"}");
        Console.WriteLine($"Scenario: {scenarioId ?? "all"}");

        if (!report.HasData)
        {
            Console.WriteLine("No sessions with scored trials are stored.");
            return 0;
        }

        var trend = report.Trend;

        Console.WriteLine(
            $"Sessions: {trend.SessionCount} ({report.ScoredTrialCount} scored trials)");
        Console.WriteLine();

        foreach (var session in trend.Sessions)
        {
            Console.WriteLine(
                $"  {session.StartedUtc:yyyy-MM-dd} {session.SessionId} | " +
                $"{session.TrialCount} trials | hits " +
                $"{(session.HitRate * 100).ToString("0", CultureInfo.InvariantCulture)}% | " +
                $"error {session.MeanAbsoluteErrorRatio:0.0000} | " +
                $"{session.MeanAcquisitionTimeMs:0} ms");
        }

        Console.WriteLine();

        if (!trend.HasTrend)
        {
            Console.WriteLine(
                "Trend: not enough sessions (three are needed). Store more " +
                "sessions of this game or scenario.");
            return 0;
        }

        Console.WriteLine(
            $"Trend: {trend.Direction switch
            {
                TrendDirection.Improving => "improving",
                TrendDirection.GettingWorse => "getting worse",
                _ => "flat"
            }}");
        // A flat trend reports the move against the spread. Keep the same
        // first-to-last error pair the History page shows, so the CLI and the
        // desktop cannot disagree on the numbers.
        if (trend.IsFlat)
        {
            Console.WriteLine(
                $"  Change: {trend.FirstError:0.0000} -> " +
                $"{trend.LastError:0.0000} across " +
                $"{trend.SessionCount} sessions, smaller than the spread, " +
                "so it is noise.");
        }
        else
        {
            Console.WriteLine(
                $"  Error: {trend.FirstError:0.0000} -> {trend.LastError:0.0000} " +
                $"({trend.ChangeRatio.ToString("+0.0%;-0.0%;0.0%", CultureInfo.InvariantCulture)}).");
        }

        Console.WriteLine(
            $"  Average change: {trend.SlopePerSession:+0.0000;-0.0000;0.0000} error per session.");

        if (trend.BestSession is { } best)
        {
            Console.WriteLine(
                $"  Best: {best.SessionId} ({best.MeanAbsoluteErrorRatio:0.0000} mean error).");
        }

        Console.WriteLine(
            $"  Spread: {trend.Consistency:0.0000} standard deviation.");

        if (trend.IsPlateau)
        {
            Console.WriteLine(
                "  Plateau: the last three sessions are within 0.0100 of each other.");
        }

        return 0;
    }

    /// <summary>
    /// The profile commands the Game Profiles page also offers: export in a
    /// readable format, clone to a second game id, list saved copies, and
    /// restore one. Only approved profiles are reachable here.
    /// </summary>
    private static async Task<int> RunProfileAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        var subcommand = args[0].ToLowerInvariant();
        var options = ParseOptions(args.Skip(1), ProfileFlags, ProfileValues);

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        var databasePath = options.GetValueOrDefault("db") ?? DefaultDatabasePath;
        var profiles = new ProfileService(
            new TrainingStoreFactory(databasePath),
            new UamApplicationOptions { DatabasePath = databasePath });
        var game = options.GetValueOrDefault("game");

        switch (subcommand)
        {
            case "export":
            {
                if (string.IsNullOrWhiteSpace(game))
                {
                    throw new CliUsageException(
                        "profile export requires --game <id>.");
                }

                var formatText = options.GetValueOrDefault("format") ?? "json";

                if (!ProfileExportFormatter.TryParse(formatText, out var format))
                {
                    throw new CliUsageException(
                        "--format must be json, toml or ini.");
                }

                var path = options.GetValueOrDefault("out")
                    ?? Path.Combine(
                        "exports",
                        $"uam-profile-{game}" +
                        ProfileExportFormatter.FileExtension(format));

                var written = await profiles.ExportAsync(
                    game,
                    path,
                    cancellationToken,
                    format);

                Console.WriteLine(
                    $"Exported the {game} profile to {written} ({formatText}).");

                return 0;
            }

            case "clone":
            {
                var target = options.GetValueOrDefault("as");

                if (string.IsNullOrWhiteSpace(game) ||
                    string.IsNullOrWhiteSpace(target))
                {
                    throw new CliUsageException(
                        "profile clone requires --game <id> and --as <new id>.");
                }

                var cloned = await profiles.CloneProfileAsync(
                    game,
                    target,
                    cancellationToken);

                Console.WriteLine(
                    $"Cloned the {game} profile to {cloned.GameId}.");

                return 0;
            }

            case "revisions":
            {
                if (string.IsNullOrWhiteSpace(game))
                {
                    throw new CliUsageException(
                        "profile revisions requires --game <id>.");
                }

                var revisions = await profiles.GetRevisionsAsync(
                    game,
                    cancellationToken);

                if (revisions.Count == 0)
                {
                    Console.WriteLine($"No saved copies exist for {game}.");
                    return 0;
                }

                Console.WriteLine($"Saved copies of the {game} profile, newest first:");

                foreach (var revision in revisions)
                {
                    Console.WriteLine(
                        $"  {revision.CreatedAtUtc:yyyy-MM-dd HH:mm:ss}Z " +
                        $"{revision.Id} " +
                        $"({(revision.GainBasis == ApprovedGainBasis.Custom ? "custom" : "recommended")})");
                }

                return 0;
            }

            case "revert":
            {
                var revisionId = options.GetValueOrDefault("revision");

                if (string.IsNullOrWhiteSpace(game) ||
                    string.IsNullOrWhiteSpace(revisionId))
                {
                    throw new CliUsageException(
                        "profile revert requires --game <id> and --revision <id>.");
                }

                await profiles.RestoreRevisionAsync(game, revisionId, cancellationToken);

                Console.WriteLine(
                    $"Restored {revisionId} as the newest {game} profile. " +
                    "The profile it replaced was saved first.");

                return 0;
            }

            default:
                throw new CliUsageException(
                    $"unknown profile command '{subcommand}'. Use export, clone, " +
                    "revisions or revert.");
        }
    }

    /// <summary>
    /// Writes the same diagnostic bundle the Settings page offers, so a
    /// terminal user can attach it to a report without opening the app.
    /// </summary>
    private static async Task<int> RunDiagnosticsAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        var options = ParseOptions(args, DiagnosticsFlags, DiagnosticsValues);

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        var databasePath = options.GetValueOrDefault("db") ?? DefaultDatabasePath;
        var fullDatabasePath = Path.GetFullPath(databasePath);
        var directory = options.GetValueOrDefault("out")
            ?? Path.GetDirectoryName(fullDatabasePath)
            ?? ".";

        var experimental = new FileExperimentalModeService(
            ExperimentalModePaths.ForDatabase(databasePath));

        try
        {
            experimental.Load();
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or
            UnauthorizedAccessException)
        {
            Console.Error.WriteLine(
                $"warning: the experimental settings file could not be read: " +
                exception.Message);
        }

        var databaseExists = File.Exists(fullDatabasePath);
        var bytes = databaseExists
            ? new FileInfo(fullDatabasePath).Length
            : 0;

        var facts = new List<KeyValuePair<string, string>>
        {
            new("Version", typeof(CliApplication).Assembly
                .GetName().Version?.ToString() ?? "unknown"),
            new("Source", "UAM.Cli diagnostics"),
            new("Database path", fullDatabasePath),
            new("Database present", databaseExists ? "yes" : "no"),
            new("Database bytes", bytes.ToString(CultureInfo.InvariantCulture)),
            new("Experimental mode",
                experimental.Current.Enabled ? "on" : "off"),
            new("Input transformation",
                "not running (a diagnostics command never starts a hook)")
        };

        var path = await new DiagnosticBundleService().ExportAsync(
            directory,
            facts,
            redact: options.ContainsKey("redact"),
            cancellationToken: cancellationToken);

        Console.WriteLine($"Wrote a diagnostic bundle to {path}.");

        return 0;
    }

    /// <summary>
    /// Writes a de-identified study bundle with canonical rows, metadata,
    /// checksums and a deterministic analysis manifest.
    /// </summary>
    private static async Task<int> RunStudyBundleAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        var options = ParseOptions(args, StudyBundleFlags, StudyBundleValues);

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        var databasePath = options.GetValueOrDefault("db") ?? DefaultDatabasePath;
        var output = options.GetValueOrDefault("out")
            ?? Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(databasePath)) ?? ".",
                $"uam-study-bundle-{DateTime.UtcNow:yyyyMMdd-HHmmss}");

        var service = new StudyBundleService(new TrainingStoreFactory(databasePath));
        var result = await service.ExportAsync(
            output,
            new StudyBundleOptions
            {
                StudyId = options.GetValueOrDefault("study") ?? Core.Models.StudyIds.UamV04,
                ProtocolRevision = options.GetValueOrDefault("protocol-revision")
                    ?? StudyBundleService.DefaultProtocolRevision,
                PseudonymSalt = options.GetValueOrDefault("salt")
                    ?? StudyBundleService.DefaultPseudonymSalt,
                GameId = options.GetValueOrDefault("game")
            },
            cancellationToken);

        Console.WriteLine(result.Message);
        Console.WriteLine($"Manifest: {result.ManifestPath}");
        Console.WriteLine($"Manifest SHA-256: {result.ManifestSha256}");
        return 0;
    }

    /// <summary>
    /// Writes the deterministic synthetic dataset as one training document per
    /// session, so each document imports through the normal provenance path
    /// and can be deleted or excluded independently.
    /// </summary>
    private static async Task<int> RunSyntheticAsync(
        string[] args,
        CancellationToken cancellationToken)
    {
        var options = ParseOptions(args, SyntheticFlags, SyntheticValues);

        if (options.ContainsKey("help"))
        {
            PrintUsage();
            return 0;
        }

        var output = options.GetValueOrDefault("out") ?? "synthetic-data";
        var observations = ParsePositiveInt(options, "observations", 150_000);
        var sessions = ParsePositiveInt(options, "sessions", 150);
        var seed = ParseSeed(options.GetValueOrDefault("seed"));
        var start = DateTime.TryParse(
            options.GetValueOrDefault("start"),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsedStart)
            ? parsedStart.ToUniversalTime()
            : new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var dataset = SyntheticDatasetGenerator.Generate(new SyntheticDatasetOptions
        {
            ObservationCount = observations,
            SessionCount = sessions,
            Seed = seed,
            GameId = options.GetValueOrDefault("game") ?? "valorant",
            ScenarioId = options.GetValueOrDefault("scenario") ?? "synthetic-gridshot",
            ParticipantId = options.GetValueOrDefault("participant")
                ?? "synthetic-participant",
            StartUtc = start
        });

        var directory = Path.GetFullPath(output);
        Directory.CreateDirectory(directory);
        var sessionIds = dataset.Observations
            .Select(x => x.SessionId)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        foreach (var sessionId in sessionIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = dataset.Observations
                .Where(x => x.SessionId == sessionId)
                .ToList();
            var document = new TrainingDocument
            {
                Provider = ProviderRegistry.CanonicalJson,
                CaptureMethod = "synthetic-generator",
                SourceSessionId = sessionId,
                ParticipantId = rows[0].ParticipantId,
                Observations = rows
            };
            var path = Path.Combine(directory, sessionId + ".json");
            await File.WriteAllTextAsync(
                path,
                TrainingDocumentJson.Serialize(document),
                cancellationToken);
        }

        Console.WriteLine(
            $"Wrote {dataset.ObservationCount:N0} observations in " +
            $"{dataset.SessionCount:N0} session document(s) to {directory} " +
            $"(seed {seed}).");
        Console.WriteLine(
            $"Import with: UAM.Cli import --folder \"{directory}\" --db <path>");

        return 0;
    }

    private static int ParsePositiveInt(
        Dictionary<string, string?> options,
        string name,
        int fallback)
    {
        if (!options.TryGetValue(name, out var text) || string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ||
            value <= 0)
        {
            throw new CliUsageException($"--{name} must be a positive integer.");
        }

        return value;
    }

    private static ulong ParseSeed(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new SyntheticDatasetOptions().Seed;
        }

        if (ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            ulong.TryParse(
                text[2..],
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out value))
        {
            return value;
        }

        throw new CliUsageException("--seed must be an unsigned integer.");
    }

    /// <summary>
    /// The banner is read from the assembly, which gets its version from
    /// <c>Directory.Build.props</c>, so no release has to edit this text.
    /// </summary>
    internal static string Banner =>
        UAM.Core.AppVersion.Banner(typeof(CliApplication).Assembly, "UAM");

    private static void PrintUsage()
    {
        Console.WriteLine(Banner);
        Console.WriteLine();
        Console.WriteLine(
            """
            Usage:
              UAM.Cli --version
              UAM.Cli analyze <training-session.json> [options]
              UAM.Cli import <training-document.json> [--db <path>]
              UAM.Cli import --folder <path> [--db <path>]
              UAM.Cli sessions [--db <path>]
              UAM.Cli transform --boundary <process> [options]
              UAM.Cli exclude-session <sessionId> --reason <reason>
                  [--note <text>] [--actor <name>] [--db <path>]
              UAM.Cli diagnostics [--out <dir>] [--db <path>] [--redact]
              UAM.Cli progress [--game <id>] [--scenario <id>] [--db <path>]
                  [--json]
              UAM.Cli profile export --game <id> [--format json|toml|ini]
                  [--out <path>] [--db <path>]
              UAM.Cli profile clone --game <id> --as <newId> [--db <path>]
              UAM.Cli profile revisions --game <id> [--db <path>]
              UAM.Cli profile revert --game <id> --revision <id> [--db <path>]
              UAM.Cli synthetic [--out <dir>] [--observations <n>]
                  [--sessions <n>] [--seed <n>] [--game <id>]
                  [--scenario <id>] [--participant <id>] [--start <iso>]
              UAM.Cli study-bundle [--out <dir>] [--db <path>] [--game <id>]
                  [--study <id>] [--protocol-revision <rev>] [--salt <s>]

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
              --sector-gains <g0,g1,...,g7>
                                 Eight direction gains instead of the two axes:
                                 right, upper right, up, upper left, left,
                                 lower left, down, lower right
              --seconds <n>      Stop automatically after n seconds
              --experimental <path>  Experimental settings file
                                 (default: beside --db, uam-experimental.json)
              --allow-extreme-gains  Accept a gain above 2.0 or below 0.5
                                 (a typo such as 11.0 for 1.10 is refused)
              --db <path>        SQLite database path (default: uam.db)

            Progress options:
              --game <id>       Only sessions of this game
              --scenario <id>   Only sessions of this scenario
              --json            Print the trend as JSON instead of a table
              --db <path>       SQLite database path (default: uam.db)

            Profile options:
              --game <id>       Approved profile to read
              --format <name>   json, toml or ini (default: json)
              --out <path>      Export file (default: exports/uam-profile-<id>)
              --as <newId>      Game id for the clone
              --revision <id>   Saved copy to restore
              --db <path>       SQLite database path (default: uam.db)

            Synthetic options:
              --out <dir>       Output folder for one document per session
                                (default: synthetic-data)
              --observations <n> Total observations (default: 150000)
              --sessions <n>    Number of sessions (default: 150)
              --seed <n>        Unsigned seed, decimal or 0x hex
              --game <id>       Game id (default: valorant)
              --scenario <id>   Scenario id (default: synthetic-gridshot)
              --participant <id> Participant id
              --start <iso>     First observation timestamp (UTC)

            Study bundle options:
              --out <dir>       Bundle folder (default: beside --db)
              --game <id>       Only export this game
              --study <id>      Study id recorded in the manifest
              --protocol-revision <rev>  Protocol revision label
              --salt <s>        Pseudonym salt (stable across bundles)
              --db <path>       SQLite database path (default: uam.db)

            Diagnostics options:
              --out <dir>       Folder for the bundle (default: beside --db)
              --redact          Reduce the home folder and full paths to names
              --db <path>       SQLite database path (default: uam.db)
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
              UAM.Cli transform --boundary notepad.exe \
                --sector-gains 1,1.02,1,1.03,1,0.98,1,0.99 --seconds 10
              UAM.Cli exclude-session 1-calibration-1 \
                --reason participant-withdrew --note "asked to stop after block 2"
              UAM.Cli diagnostics --out out --redact
              UAM.Cli progress --game valorant
              UAM.Cli progress --json
              UAM.Cli profile export --game valorant --format toml
              UAM.Cli profile clone --game valorant --as valorant-ranked

            If a *-report.json already exists beside the database, the command
            warns that the report is now stale and records it in the audit log.
            """);
    }
}

internal sealed class CliUsageException(string message) : Exception(message);
