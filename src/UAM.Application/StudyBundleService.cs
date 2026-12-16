using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.Application;

/// <summary>Result of writing a de-identified study bundle.</summary>
public sealed record StudyBundleResult
{
    public required string DirectoryPath { get; init; }

    public required string ManifestPath { get; init; }

    public required string ManifestSha256 { get; init; }

    public int ParticipantCount { get; init; }

    public int SessionCount { get; init; }

    public int ObservationCount { get; init; }

    public IReadOnlyList<string> Files { get; init; } = [];

    public string Message { get; init; } = "";
}

public sealed record StudyBundleOptions
{
    public string StudyId { get; init; } = StudyIds.UamV04;

    /// <summary>Human-readable protocol revision recorded in the manifest.</summary>
    public string ProtocolRevision { get; init; } = StudyBundleService.DefaultProtocolRevision;

    public string? ProtocolSha256 { get; init; }

    /// <summary>Salt for deterministic pseudonyms. Must be stable to re-link bundles.</summary>
    public string PseudonymSalt { get; init; } = StudyBundleService.DefaultPseudonymSalt;

    public string? GameId { get; init; }

    /// <summary>Fixed timestamp for reproducible bundles in tests; null uses UTC now.</summary>
    public DateTime? GeneratedAtUtc { get; init; }

    public string ToolVersion { get; init; } =
        typeof(StudyBundleService).Assembly.GetName().Version?.ToString() ?? "unknown";
}

/// <summary>
/// Exports a self-contained study bundle: de-identified canonical observations,
/// participant/session metadata, protocol revision and hashes, plus a
/// deterministic analysis command/result manifest. Raw participant and session
/// identifiers never enter the bundle; stable pseudonyms replace them.
/// </summary>
public sealed class StudyBundleService
{
    public const string DefaultProtocolRevision = "v0.4-revision-4";

    public const string DefaultPseudonymSalt = "uam-study-bundle-v1";

    public const string ManifestFileName = "manifest.json";

    public const string ObservationsFileName = "observations.json";

    public const string SessionsFileName = "sessions.json";

    public const string AnalysisFileName = "analysis.json";

    private readonly TrainingStoreFactory _storeFactory;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public StudyBundleService(TrainingStoreFactory storeFactory)
    {
        _storeFactory = storeFactory
            ?? throw new ArgumentNullException(nameof(storeFactory));
    }

    public async Task<StudyBundleResult> ExportAsync(
        string destinationDirectory,
        StudyBundleOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        options ??= new StudyBundleOptions();

        if (string.IsNullOrWhiteSpace(options.PseudonymSalt))
        {
            throw new ArgumentException(
                "A pseudonym salt is required for de-identification.",
                nameof(options));
        }

        var observations = await _storeFactory.GetObservationsAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(options.GameId))
        {
            observations = observations
                .Where(x => string.Equals(
                    x.GameId,
                    options.GameId,
                    StringComparison.Ordinal))
                .ToList();
        }

        var sessions = await _storeFactory.ReadAsync(
                $"study-sessions:{options.GameId ?? string.Empty}",
                (store, token) => string.IsNullOrWhiteSpace(options.GameId)
                    ? store.GetSessionsAsync(token)
                    : store.GetSessionsAsync(options.GameId, null, token),
                cancellationToken)
            .ConfigureAwait(false);

        var participantMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var sessionMap = new Dictionary<string, string>(StringComparer.Ordinal);

        string Pseudonymize(string kind, string value)
        {
            using var hmac = new HMACSHA256(
                Encoding.UTF8.GetBytes(options.PseudonymSalt));
            var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes($"{kind}:{value}"));
            return $"{kind}-{Convert.ToHexStringLower(hash)[..12]}";
        }

        string Participant(string? id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return "participant-unrecorded";
            }

            if (!participantMap.TryGetValue(id, out var pseudonym))
            {
                pseudonym = Pseudonymize("participant", id);
                participantMap[id] = pseudonym;
            }

            return pseudonym;
        }

        string Session(string id)
        {
            if (!sessionMap.TryGetValue(id, out var pseudonym))
            {
                pseudonym = Pseudonymize("session", id);
                sessionMap[id] = pseudonym;
            }

            return pseudonym;
        }

        // Canonical de-identified rows, deterministically ordered and stripped
        // of raw identifiers and free-form provenance.
        var deidentified = observations
            .Select(o => new DeidentifiedObservation
            {
                SessionId = Session(o.SessionId),
                GameId = o.GameId,
                ScenarioId = o.ScenarioId,
                ParticipantId = Participant(o.ParticipantId),
                TimestampUtc = o.TimestampUtc,
                DirectionDegrees = o.DirectionDegrees,
                SpeedPixelsPerSecond = o.SpeedPixelsPerSecond,
                SignedErrorRatio = o.SignedErrorRatio,
                AcquisitionTimeMs = o.AcquisitionTimeMs,
                Hit = o.Hit,
                MovementKind = o.MovementKind,
                Condition = o.Condition,
                StudyPhase = o.StudyPhase,
                IsReturnToBaseline = o.IsReturnToBaseline,
                IsWarmUp = o.IsWarmUp,
                BlockIndex = o.BlockIndex,
                TrialIndex = o.TrialIndex,
                StudyId = o.StudyId,
                GainWindowMilliseconds = o.GainWindowMilliseconds,
                ExclusionReason = o.ExclusionReason,
                TargetDistancePixels = o.TargetDistancePixels,
                TargetDiameterPixels = o.TargetDiameterPixels
            })
            .OrderBy(x => x.SessionId, StringComparer.Ordinal)
            .ThenBy(x => x.TimestampUtc)
            .ThenBy(x => x.TrialIndex)
            .ThenBy(x => x.BlockIndex)
            .ThenBy(x => x.DirectionDegrees)
            .ThenBy(x => x.SpeedPixelsPerSecond)
            .ToList();

        var sessionMetadata = sessions
            .Select(s => new DeidentifiedSessionMetadata
            {
                SessionId = Session(s.SessionId),
                GameId = s.GameId,
                ScenarioId = s.ScenarioId,
                ParticipantId = Participant(s.ParticipantId),
                StudyId = s.StudyId,
                GainWindowMilliseconds = s.GainWindowMilliseconds,
                FirstObservationUtc = s.FirstObservationUtc,
                LastObservationUtc = s.LastObservationUtc,
                ObservationCount = s.ObservationCount,
                ExcludedObservationCount = s.ExcludedObservationCount
            })
            .OrderBy(x => x.SessionId, StringComparer.Ordinal)
            .ToList();

        var participants = sessionMetadata
            .Select(x => x.ParticipantId)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        // Deterministic analysis summary over the exported rows. Uses the same
        // analyzer as the app so the result can be reproduced from the bundle.
        var analyzer = new PerformanceAnalyzer();
        var report = analyzer.AnalyzeWithDiagnostics(
            "study-bundle",
            observations.Select(o => o with
            {
                SessionId = Session(o.SessionId),
                ParticipantId = Participant(o.ParticipantId)
            }));

        var analysis = new StudyBundleAnalysis
        {
            Command = $"UAM.Cli analyze {ObservationsFileName}",
            AcceptedCount = report.AcceptedCount,
            RejectedCount = report.RejectedCount,
            DirectionalEstimates = report.Model.DirectionalEstimates,
            SpeedEstimates = report.Model.SpeedEstimates
        };

        var directory = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(directory);

        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ObservationsFileName] = Serialize(deidentified),
            [SessionsFileName] = Serialize(new StudyBundleSessions
            {
                Participants = participants,
                Sessions = sessionMetadata
            }),
            [AnalysisFileName] = Serialize(analysis)
        };

        var generatedAt = options.GeneratedAtUtc?.ToUniversalTime()
            ?? DateTime.UtcNow;
        var manifest = new StudyBundleManifest
        {
            SchemaVersion = "1.0",
            StudyId = options.StudyId,
            ProtocolRevision = options.ProtocolRevision,
            ProtocolSha256 = options.ProtocolSha256,
            GeneratedAtUtc = generatedAt,
            ToolVersion = options.ToolVersion,
            ParticipantCount = participants.Count,
            SessionCount = sessionMetadata.Count,
            ObservationCount = deidentified.Count,
            AnalysisCommand = analysis.Command,
            AnalysisResultSha256 = Sha256(files[AnalysisFileName]),
            Files = files.ToDictionary(
                x => x.Key,
                x => new StudyBundleFile
                {
                    Sha256 = Sha256(x.Value),
                    Bytes = Encoding.UTF8.GetByteCount(x.Value)
                },
                StringComparer.Ordinal)
        };

        foreach (var (name, content) in files)
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory, name),
                content,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken);
        }

        var manifestJson = Serialize(manifest);
        var manifestPath = Path.Combine(directory, ManifestFileName);
        await File.WriteAllTextAsync(
            manifestPath,
            manifestJson,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            cancellationToken);

        var checksumLines = files
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => $"{manifest.Files[x.Key].Sha256}  {x.Key}")
            .Append($"{Sha256(manifestJson)}  {ManifestFileName}");
        await File.WriteAllTextAsync(
            Path.Combine(directory, "SHA256SUMS.txt"),
            string.Join('\n', checksumLines) + "\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            cancellationToken);

        return new StudyBundleResult
        {
            DirectoryPath = directory,
            ManifestPath = manifestPath,
            ManifestSha256 = Sha256(manifestJson),
            ParticipantCount = participants.Count,
            SessionCount = sessionMetadata.Count,
            ObservationCount = deidentified.Count,
            Files = [.. files.Keys.OrderBy(x => x, StringComparer.Ordinal), ManifestFileName, "SHA256SUMS.txt"],
            Message =
                $"Exported a study bundle with {deidentified.Count} de-identified " +
                $"observation(s), {sessionMetadata.Count} session(s) and " +
                $"{participants.Count} participant(s) to {directory}."
        };
    }

    private static string Serialize<T>(T value)
    {
        return JsonSerializer.Serialize(value, JsonOptions);
    }

    private static string Sha256(string text)
    {
        return Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}

public sealed class StudyBundleManifest
{
    public string SchemaVersion { get; init; } = "1.0";

    public required string StudyId { get; init; }

    public required string ProtocolRevision { get; init; }

    public string? ProtocolSha256 { get; init; }

    public DateTime GeneratedAtUtc { get; init; }

    public required string ToolVersion { get; init; }

    public int ParticipantCount { get; init; }

    public int SessionCount { get; init; }

    public int ObservationCount { get; init; }

    public required string AnalysisCommand { get; init; }

    public required string AnalysisResultSha256 { get; init; }

    public required IReadOnlyDictionary<string, StudyBundleFile> Files { get; init; }
}

public sealed record StudyBundleFile
{
    public required string Sha256 { get; init; }

    public long Bytes { get; init; }
}

public sealed class StudyBundleSessions
{
    public required IReadOnlyList<string> Participants { get; init; }

    public required IReadOnlyList<DeidentifiedSessionMetadata> Sessions { get; init; }
}

public sealed class DeidentifiedSessionMetadata
{
    public required string SessionId { get; init; }

    public required string GameId { get; init; }

    public required string ScenarioId { get; init; }

    public required string ParticipantId { get; init; }

    public string? StudyId { get; init; }

    public double? GainWindowMilliseconds { get; init; }

    public DateTime FirstObservationUtc { get; init; }

    public DateTime LastObservationUtc { get; init; }

    public int ObservationCount { get; init; }

    public int ExcludedObservationCount { get; init; }
}

public sealed class DeidentifiedObservation
{
    public required string SessionId { get; init; }
    public required string GameId { get; init; }
    public required string ScenarioId { get; init; }
    public required string ParticipantId { get; init; }
    public DateTime TimestampUtc { get; init; }
    public double DirectionDegrees { get; init; }
    public double SpeedPixelsPerSecond { get; init; }
    public double SignedErrorRatio { get; init; }
    public double AcquisitionTimeMs { get; init; }
    public bool Hit { get; init; }
    public MovementKind MovementKind { get; init; }
    public StudyCondition Condition { get; init; }
    public StudyPhase StudyPhase { get; init; }
    public bool IsReturnToBaseline { get; init; }
    public bool IsWarmUp { get; init; }
    public int BlockIndex { get; init; }
    public int TrialIndex { get; init; }
    public string? StudyId { get; init; }
    public double? GainWindowMilliseconds { get; init; }
    public string? ExclusionReason { get; init; }
    public double? TargetDistancePixels { get; init; }
    public double? TargetDiameterPixels { get; init; }
}

public sealed class StudyBundleAnalysis
{
    public required string Command { get; init; }
    public int AcceptedCount { get; init; }
    public int RejectedCount { get; init; }
    public required IReadOnlyList<DirectionalEstimate> DirectionalEstimates { get; init; }
    public required IReadOnlyList<SpeedEstimate> SpeedEstimates { get; init; }
}
